// Disposable experiment. Observes only its own target window.
// No keystroke text, external window title, URL, screenshot or clipboard is read/saved.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

class ManualWindowProbe
{
    [StructLayout(LayoutKind.Sequential)]
    struct Point
    {
        public int x,
            y;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Rect
    {
        public int left,
            top,
            right,
            bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Placement
    {
        public int length,
            flags,
            show;
        public Point min,
            max;
        public Rect rect;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MouseData
    {
        public Point point;
        public uint data,
            flags,
            time;
        public UIntPtr extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct KeyData
    {
        public uint key,
            scan,
            flags,
            time;
        public UIntPtr extra;
    }

    delegate void WinEvent(IntPtr h, uint e, IntPtr w, int obj, int child, uint thread, uint time);
    delegate IntPtr InputHook(int code, IntPtr w, IntPtr l);

    [DllImport("user32.dll")]
    static extern bool GetWindowPlacement(IntPtr w, ref Placement p);

    [DllImport("user32.dll")]
    static extern IntPtr MonitorFromWindow(IntPtr w, uint flags);

    [DllImport("user32.dll")]
    static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    static extern IntPtr WindowFromPoint(Point p);

    [DllImport("user32.dll")]
    static extern IntPtr GetAncestor(IntPtr w, uint flag);

    [DllImport("user32.dll")]
    static extern short GetAsyncKeyState(int key);

    [DllImport("user32.dll")]
    static extern IntPtr SendMessageW(IntPtr w, uint msg, IntPtr wp, IntPtr lp);

    [DllImport("user32.dll", SetLastError = true)]
    static extern IntPtr SetWinEventHook(
        uint min,
        uint max,
        IntPtr module,
        WinEvent cb,
        uint pid,
        uint tid,
        uint flags
    );

    [DllImport("user32.dll")]
    static extern bool UnhookWinEvent(IntPtr h);

    [DllImport("user32.dll", SetLastError = true)]
    static extern IntPtr SetWindowsHookExW(int type, InputHook cb, IntPtr module, uint tid);

    [DllImport("user32.dll")]
    static extern bool UnhookWindowsHookEx(IntPtr h);

    [DllImport("user32.dll")]
    static extern IntPtr CallNextHookEx(IntPtr h, int c, IntPtr w, IntPtr l);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr GetModuleHandleW(string name);

    static Form panel,
        target;
    static TextBox trace;
    static ComboBox label;
    static IntPtr eventHook,
        moveHook,
        mouseHook,
        keyHook;
    static WinEvent eventCallback = (hook, kind, window, objectId, childId, thread, time) =>
    {
        if (objectId == 0 && childId == 0)
            ObserveTargetEvent(new WindowNotification { Window = window, Kind = kind });
    };
    static InputHook mouseCallback = OnMouse,
        keyCallback = OnKey;
    static Stopwatch clock = Stopwatch.StartNew();
    static Dictionary<IntPtr, int> monitors = new Dictionary<IntPtr, int>();
    static List<string> evidence = new List<string>();
    static long inputAt = -10000;
    static string inputAction = "none";
    static bool injected;
    static bool closing;
    static WindowStateSequence sequence = new WindowStateSequence();
    static InputOriginCandidate origin = new InputOriginCandidate();
    static string sessionId = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff");
    static string SavePath
    {
        get
        {
            return Path.Combine(
                AppDomain.CurrentDomain.BaseDirectory,
                "manual-window-observations.jsonl"
            );
        }
    }

    static void Log(string text)
    {
        trace.AppendText(text + Environment.NewLine);
    }

    static int MonitorIndex(IntPtr handle)
    {
        if (handle == IntPtr.Zero)
            return -1;
        if (!monitors.ContainsKey(handle))
            monitors.Add(handle, monitors.Count);
        return monitors[handle];
    }

    enum ObservationPhase
    {
        StateChange,
        MoveSizeEnd,
    }

    struct WindowNotification
    {
        public IntPtr Window;
        public uint Kind;
    }

    static void ObserveTargetEvent(WindowNotification notification)
    {
        if (closing || !HasTarget())
            return;
        if (notification.Window != target.Handle)
            return;
        if (notification.Kind == 0x000A)
        {
            sequence.BeginMoveSize();
            origin.BeginMoveSize(clock.ElapsedMilliseconds);
            return;
        }
        if (notification.Kind == 0x000B)
        {
            sequence.EndMoveSize();
            Observe(ObservationPhase.MoveSizeEnd);
            origin.EndMoveSize();
            return;
        }
        Observe();
    }

    static void Observe(ObservationPhase phase = ObservationPhase.StateChange)
    {
        if (closing || !HasTarget())
            return;
        // Do not count intermediate monitor crossings of one drag as operations.
        if (sequence.IsMoving)
            return;
        Placement p = new Placement();
        p.length = Marshal.SizeOf(typeof(Placement));
        if (!GetWindowPlacement(target.Handle, ref p))
            return;
        int currentMonitor = MonitorIndex(MonitorFromWindow(target.Handle, 2));
        WindowTransition transition = sequence.Observe(p.show, currentMonitor, PhaseLabel(phase));
        if (transition == null)
            return;
        RecordTransition(transition, phase);
    }

    static string PhaseLabel(ObservationPhase phase)
    {
        return phase == ObservationPhase.MoveSizeEnd ? "move-size-end" : "state-change";
    }

    static void RecordTransition(WindowTransition transition, ObservationPhase phase)
    {
        string operation = transition.Operation;
        long now = clock.ElapsedMilliseconds;
        bool recent = now - inputAt >= 0 && now - inputAt <= 1000;
        string candidate = origin.Resolve(now);
        string expected = Convert.ToString(label.SelectedItem);
        // Time proximity is deliberately named 'candidate'; never claimed causal proof.
        string record =
            "{\"probeVersion\":2,\"observationPhase\":\""
            + PhaseLabel(phase)
            + "\",\"expectedLabel\":\""
            + expected
            + "\",\"operation\":\""
            + operation
            + "\",\"beforeState\":"
            + transition.BeforeState
            + ",\"afterState\":"
            + transition.AfterState
            + ",\"beforeMonitor\":"
            + transition.BeforeMonitor
            + ",\"afterMonitor\":"
            + transition.AfterMonitor
            + ",\"originCandidate\":\""
            + candidate
            + "\",\"shortcutCandidate\":\""
            + (recent ? inputAction : "none")
            + "\",\"injected\":"
            + (injected ? "true" : "false")
            + ",\"inputAgeMs\":"
            + (now - inputAt >= 0 ? now - inputAt : -1)
            + ",\"causalityConfirmed\":false}";
        evidence.Add(record);
        Log(record);
    }

    static IntPtr OnMouse(int c, IntPtr w, IntPtr l)
    {
        if (c >= 0 && w.ToInt64() == 0x201)
        {
            if (HasTarget())
                ObserveMouse((MouseData)Marshal.PtrToStructure(l, typeof(MouseData)));
        }
        return CallNextHookEx(IntPtr.Zero, c, w, l);
    }

    static bool IsWindowControl(int hit)
    {
        return hit == 2 || hit == 8 || hit == 9 || (hit >= 10 && hit <= 17);
    }

    static void ObserveMouse(MouseData d)
    {
        if (GetAncestor(WindowFromPoint(d.point), 2) != target.Handle)
            return;
        long packed = (uint)((d.point.y & 0xffff) << 16) | (uint)(d.point.x & 0xffff);
        int hit = SendMessageW(target.Handle, 0x84, IntPtr.Zero, new IntPtr(packed)).ToInt32();
        // Only target's caption, maximize/minimize, and resizing borders.
        if (IsWindowControl(hit))
        {
            inputAt = clock.ElapsedMilliseconds;
            inputAction = "none";
            injected = (d.flags & 1) != 0;
            origin.MouseDown(inputAt, injected, hit == 2);
        }
    }

    static bool HasTarget()
    {
        return target != null && target.IsHandleCreated;
    }

    static bool IsKeyDown(IntPtr message)
    {
        return message.ToInt64() == 0x100 || message.ToInt64() == 0x104;
    }

    static IntPtr OnKey(int c, IntPtr w, IntPtr l)
    {
        if (c >= 0 && HasTarget())
        {
            if (GetForegroundWindow() == target.Handle && IsKeyDown(w))
                ObserveKey((KeyData)Marshal.PtrToStructure(l, typeof(KeyData)));
        }
        return CallNextHookEx(IntPtr.Zero, c, w, l);
    }

    static void ObserveKey(KeyData d)
    {
        string action = ClassifyWinArrow(d, ReadModifiers());
        if (action == "none")
            return;
        inputAt = clock.ElapsedMilliseconds;
        inputAction = action;
        injected = (d.flags & 0x10) != 0;
        origin.KeyDown(inputAt, injected);
    }

    struct Modifiers
    {
        public bool Win,
            Shift;
    }

    static Modifiers ReadModifiers()
    {
        return new Modifiers
        {
            Win = GetAsyncKeyState(0x5B) < 0 || GetAsyncKeyState(0x5C) < 0,
            Shift = GetAsyncKeyState(0x10) < 0,
        };
    }

    static string ClassifyWinArrow(KeyData data, Modifiers modifiers)
    {
        if (!modifiers.Win)
            return "none";
        return ClassifyArrow(data, modifiers);
    }

    static string ClassifyArrow(KeyData data, Modifiers modifiers)
    {
        if (data.key == 0x26)
            return "Win+Up";
        if (data.key == 0x28)
            return modifiers.Shift ? "Win+Shift+Down" : "Win+Down";
        if (!modifiers.Shift)
            return "none";
        if (data.key == 0x25)
            return "Win+Shift+Left";
        return data.key == 0x27 ? "Win+Shift+Right" : "none";
    }

    static Button Button(string text, int top, EventHandler action)
    {
        Button b = new Button();
        b.Text = text;
        b.Left = 12;
        b.Top = top;
        b.Width = 520;
        b.Height = 30;
        b.Click += action;
        panel.Controls.Add(b);
        return b;
    }

    [STAThread]
    static void Main()
    {
        Application.EnableVisualStyles();
        BuildPanel();
        BuildTarget();
        panel.Shown += delegate
        {
            StartTargetObservation();
        };
        System.Windows.Forms.Timer poll = new System.Windows.Forms.Timer();
        poll.Interval = 100;
        poll.Tick += delegate
        {
            Observe();
        };
        poll.Start();
        panel.FormClosed += delegate
        {
            CloseProbe(poll);
        };
        Application.Run(panel);
        GC.KeepAlive(eventCallback);
        GC.KeepAlive(mouseCallback);
        GC.KeepAlive(keyCallback);
    }

    private static void BuildPanel()
    {
        panel = new Form();
        panel.Text = "OSS technical probe - controller";
        panel.Width = 850;
        panel.Height = 620;
        Label instructions = new Label();
        instructions.Left = 12;
        instructions.Top = 12;
        instructions.Width = 810;
        instructions.Height = 55;
        instructions.Text =
            "検証用ウィンドウだけを観測します。操作前に正解ラベルを選んでください。\n近接入力は推定であり、causalityConfirmedは常にfalseです。閉じると集計証拠だけ保存し、監視を解除します。";
        panel.Controls.Add(instructions);
        label = new ComboBox();
        label.Left = 12;
        label.Top = 75;
        label.Width = 520;
        label.DropDownStyle = ComboBoxStyle.DropDownList;
        label.Items.AddRange(
            new object[]
            {
                "mouse-maximize",
                "key-maximize",
                "mouse-monitor-move",
                "key-monitor-move",
                "program-maximize",
                "program-monitor-move",
                "unrelated-input-plus-program",
                "reset",
                "unspecified",
            }
        );
        label.SelectedIndex = 0;
        panel.Controls.Add(label);
        trace = new TextBox();
        trace.Left = 12;
        trace.Top = 225;
        trace.Width = 810;
        trace.Height = 340;
        trace.Multiline = true;
        trace.ScrollBars = ScrollBars.Both;
        trace.ReadOnly = true;
        panel.Controls.Add(trace);
    }

    private static void BuildTarget()
    {
        target = new Form();
        target.Text = "OSS probe target - no user data";
        target.Width = 620;
        target.Height = 400;
        Label targetHelp = new Label();
        targetHelp.Text =
            "このウィンドウの最大化・復元・画面間移動を試します。\n実際のアプリ対応やタスクバーの順位対応は別途未検証です。";
        targetHelp.Dock = DockStyle.Fill;
        target.Controls.Add(targetHelp);
        Button(
            "対象ウィンドウを表示／手前へ",
            110,
            delegate
            {
                target.Show();
                target.Activate();
            }
        );
        Button(
            "プログラムで最大化（負例）",
            145,
            delegate
            {
                target.WindowState = FormWindowState.Maximized;
            }
        );
        Button(
            "対象ウィンドウを通常サイズへ戻す（resetラベルを選ぶ）",
            180,
            delegate
            {
                target.WindowState = FormWindowState.Normal;
            }
        );
    }

    private static void StartTargetObservation()
    {
        target.Show();
        Observe();
        uint pid = (uint)Process.GetCurrentProcess().Id;
        eventHook = SetWinEventHook(0x8000, 0x800B, IntPtr.Zero, eventCallback, pid, 0, 0);
        moveHook = SetWinEventHook(0x000A, 0x000B, IntPtr.Zero, eventCallback, pid, 0, 0);
        mouseHook = SetWindowsHookExW(14, mouseCallback, GetModuleHandleW(null), 0);
        keyHook = SetWindowsHookExW(13, keyCallback, GetModuleHandleW(null), 0);
        string metadata =
            "{\"kind\":\"session\",\"probeVersion\":2,\"monitors\":"
            + Screen.AllScreens.Length
            + ",\"winEvent\":"
            + (eventHook != IntPtr.Zero ? "true" : "false")
            + ",\"moveHook\":"
            + (moveHook != IntPtr.Zero ? "true" : "false")
            + ",\"mouseHook\":"
            + (mouseHook != IntPtr.Zero ? "true" : "false")
            + ",\"keyHook\":"
            + (keyHook != IntPtr.Zero ? "true" : "false")
            + "}";
        evidence.Add(metadata);
        Log(metadata);
        if (!EventHooksReady() || !InputHooksReady())
            Log("初期化失敗あり。合格試験として使わないでください。");
    }

    static bool EventHooksReady()
    {
        return eventHook != IntPtr.Zero && moveHook != IntPtr.Zero;
    }

    static bool InputHooksReady()
    {
        return mouseHook != IntPtr.Zero && keyHook != IntPtr.Zero;
    }

    private static void CloseProbe(Timer poll)
    {
        closing = true;
        poll.Stop();
        if (eventHook != IntPtr.Zero)
            UnhookWinEvent(eventHook);
        if (moveHook != IntPtr.Zero)
            UnhookWinEvent(moveHook);
        if (mouseHook != IntPtr.Zero)
            UnhookWindowsHookEx(mouseHook);
        if (keyHook != IntPtr.Zero)
            UnhookWindowsHookEx(keyHook);
        if (target != null && !target.IsDisposed)
            target.Close();
        string archive = Path.Combine(
            AppDomain.CurrentDomain.BaseDirectory,
            "manual-window-observations-" + sessionId + ".jsonl"
        );
        File.WriteAllLines(archive, evidence.ToArray(), new System.Text.UTF8Encoding(false));
        File.WriteAllLines(SavePath, evidence.ToArray(), new System.Text.UTF8Encoding(false));
    }
}
