// Issue #152: consented, bounded event-order research. No product IPC or storage.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Web.Script.Serialization;
using System.Windows.Forms;

class InactiveCaptionProbe
{
    [StructLayout(LayoutKind.Sequential)]
    struct Point
    {
        public int X,
            Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MouseData
    {
        public Point Point;
        public uint Data,
            Flags,
            Time;
        public UIntPtr Extra;
    }

    delegate IntPtr Hook(int code, IntPtr message, IntPtr data);
    delegate void EventHook(
        IntPtr hook,
        uint type,
        IntPtr window,
        int obj,
        int child,
        uint thread,
        uint time
    );

    [DllImport("user32.dll")]
    static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    static extern IntPtr WindowFromPhysicalPoint(Point p);

    [DllImport("user32.dll")]
    static extern IntPtr GetAncestor(IntPtr w, uint flags);

    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr w, out uint process);

    [DllImport("user32.dll")]
    static extern bool IsIconic(IntPtr w);

    [DllImport("user32.dll")]
    static extern bool IsZoomed(IntPtr w);

    [DllImport("user32.dll")]
    static extern bool IsWindow(IntPtr w);

    [DllImport("user32.dll")]
    static extern int GetWindowLongW(IntPtr w, int index);

    [DllImport("user32.dll")]
    static extern bool UnhookWindowsHookEx(IntPtr hook);

    [DllImport("user32.dll")]
    static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr SetWindowsHookExW(int id, Hook callback, IntPtr module, uint thread);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr GetModuleHandleW(string name);

    [DllImport("user32.dll")]
    static extern IntPtr SetWinEventHook(
        uint first,
        uint last,
        IntPtr module,
        EventHook callback,
        uint process,
        uint thread,
        uint flags
    );

    [DllImport("user32.dll")]
    static extern bool UnhookWinEvent(IntPtr hook);

    [DllImport("user32.dll")]
    static extern bool SetProcessDpiAwarenessContext(IntPtr context);

    enum MouseButtonMessage : long
    {
        Down = 0x201,
        Up = 0x202,
    }

    enum WindowEventKind : uint
    {
        Foreground = 3,
        MinimizeStart = 0x16,
        MinimizeEnd = 0x17,
    }

    struct WindowEvent
    {
        internal WindowEventKind Kind;
        internal IntPtr Window;
        internal int Object;
        internal int Child;

        internal bool IsRootObject
        {
            get { return Object == 0 && Child == 0; }
        }
    }

    enum TrialStop
    {
        Injected,
        CompetingInput,
        InvalidTarget,
        Manual,
        Closed,
        Settled,
        Timeout,
    }

    static readonly string[] StopLabels =
    {
        "injected",
        "competing-input",
        "invalid-target",
        "manual",
        "closed",
        "settled",
        "timeout",
    };

    static readonly List<string> order = new List<string>();
    static readonly Stopwatch clock = Stopwatch.StartNew();
    static readonly Hook mouseCallback = (code, message, data) =>
    {
        if (code >= 0 && observing)
        {
            var kind = (MouseButtonMessage)message.ToInt64();
            if (kind == MouseButtonMessage.Down || kind == MouseButtonMessage.Up)
                ObserveMouse(kind, (MouseData)Marshal.PtrToStructure(data, typeof(MouseData)));
        }
        return CallNextHookEx(mouseHook, code, message, data);
    };
    static readonly EventHook eventCallback = (hook, type, window, obj, child, thread, time) =>
        RecordEvent(
            new WindowEvent
            {
                Kind = (WindowEventKind)type,
                Window = window,
                Object = obj,
                Child = child,
            }
        );
    static readonly List<IntPtr> eventHooks = new List<IntPtr>();
    static Form panel;
    static Label status;
    static Button arm,
        finish;
    static ComboBox scenario;
    static IntPtr mouseHook,
        target,
        sampledForeground,
        armedForeground;
    static uint process;
    static string file,
        before,
        lastState,
        caseName;
    static long armAt,
        startAt,
        releaseAt;
    static bool pending,
        observing,
        clicked,
        released,
        inactive,
        caption,
        overflow,
        sampledInactive,
        armedInactive;
    static int trials;

    static string State(IntPtr w)
    {
        return !IsWindow(w) ? "unavailable"
            : IsIconic(w) ? "minimized"
            : IsZoomed(w) ? "maximized"
            : "normal";
    }

    static void Add(string value)
    {
        if (order.Count < 64)
            order.Add(value);
        else
            overflow = true;
    }

    static string Delay(long ms)
    {
        return ms < 0 ? "unavailable"
            : ms <= 50 ? "0-50ms"
            : ms <= 100 ? "51-100ms"
            : ms <= 250 ? "101-250ms"
            : ms <= 500 ? "251-500ms"
            : ms <= 1000 ? "501-1000ms"
            : "over-1000ms";
    }

    static void Stop()
    {
        observing = pending = false;
        if (mouseHook != IntPtr.Zero)
            UnhookWindowsHookEx(mouseHook);
        mouseHook = IntPtr.Zero;
        foreach (IntPtr h in eventHooks)
            UnhookWinEvent(h);
        eventHooks.Clear();
    }

    static void Start()
    {
        pending = false;
        order.Clear();
        target = IntPtr.Zero;
        clicked = released = overflow = false;
        releaseAt = -1;
        mouseHook = SetWindowsHookExW(14, mouseCallback, GetModuleHandleW(null), 0);
        foreach (uint type in new uint[] { 3, 0x16, 0x17, 0x800b })
        {
            IntPtr h = SetWinEventHook(type, type, IntPtr.Zero, eventCallback, 0, 0, 0);
            if (h == IntPtr.Zero)
            {
                Stop();
                status.Text = "Hook failed. No trial recorded.";
                arm.Enabled = scenario.Enabled = true;
                return;
            }
            eventHooks.Add(h);
        }
        if (mouseHook == IntPtr.Zero)
        {
            Stop();
            status.Text = "Mouse hook failed.";
            arm.Enabled = scenario.Enabled = true;
            return;
        }
        observing = true;
        startAt = clock.ElapsedMilliseconds;
        sampledForeground = armedForeground = GetForegroundWindow();
        status.Text = "ARMED: click one background window button. Auto stop in 20 seconds.";
    }

    static void ObserveMouse(MouseButtonMessage message, MouseData mouse)
    {
        if ((mouse.Flags & 3) != 0)
        {
            Add("injected-click-rejected");
            Finish(TrialStop.Injected);
            return;
        }
        if (message == MouseButtonMessage.Down)
            RecordPress(mouse.Point);
        else if (clicked)
            RecordRelease();
    }

    static void RecordPress(Point point)
    {
        if (clicked)
        {
            Add("extra-click");
            Finish(TrialStop.CompetingInput);
            return;
        }
        target = GetAncestor(WindowFromPhysicalPoint(point), 2);
        if (target == IntPtr.Zero || target == panel.Handle)
        {
            Finish(TrialStop.InvalidTarget);
            return;
        }
        clicked = true;
        startAt = clock.ElapsedMilliseconds;
        GetWindowThreadProcessId(target, out process);
        inactive = GetForegroundWindow() != target;
        sampledInactive = sampledForeground != target;
        armedInactive = armedForeground != target;
        caption = (GetWindowLongW(target, -16) & 0x00c00000) == 0x00c00000;
        before = lastState = State(target);
        Add("mouse-down");
    }

    static void RecordRelease()
    {
        released = true;
        releaseAt = clock.ElapsedMilliseconds;
        Add("mouse-up");
    }

    static void RecordEvent(WindowEvent observed)
    {
        if (!observing || !clicked)
            return;
        if (observed.Kind == WindowEventKind.Foreground)
            Add(observed.Window == target ? "foreground-target" : "foreground-other");
        else if (observed.Window == target && observed.IsRootObject)
            Add(TargetEvent(observed.Kind));
        Sample();
    }

    static string TargetEvent(WindowEventKind kind)
    {
        if (kind == WindowEventKind.MinimizeStart)
            return "minimize-start-target";
        if (kind == WindowEventKind.MinimizeEnd)
            return "minimize-end-target";
        return "location-target";
    }

    static void Sample()
    {
        if (!clicked)
            return;
        string state = State(target);
        if (state != lastState)
        {
            Add("state-" + state);
            lastState = state;
        }
    }

    static void Finish(TrialStop reason)
    {
        if (!observing)
            return;
        Sample();
        object row = TrialRow(reason);
        Stop();
        target = IntPtr.Zero;
        process = 0;
        string json = new JavaScriptSerializer().Serialize(row);
        File.AppendAllText(file, json + Environment.NewLine);
        Console.WriteLine(json);
        arm.Enabled = scenario.Enabled = true;
        finish.Enabled = false;
        status.Text = "FINISH: hooks stopped. Result saved. Select next case and ARM.";
    }

    static object TrialRow(TrialStop reason)
    {
        uint currentProcess = 0;
        if (clicked)
            GetWindowThreadProcessId(target, out currentProcess);
        int index = ++trials;
        var outcome = ReadOutcome();
        return new
        {
            kind = "trial",
            index,
            scenario = caseName,
            stop = StopLabels[(int)reason],
            clicked,
            released,
            inactiveAtPress = outcome.Inactive,
            inactiveAtPreviousTimerSample = outcome.SampledInactive,
            inactiveAtArm = outcome.ArmedInactive,
            hasCaption = outcome.Caption,
            sameProcess = clicked && process != 0 && process == currentProcess,
            before = outcome.Before,
            after = outcome.After,
            finalForegroundTarget = ForegroundIsTarget(),
            releaseDelay = ReleaseDelay(),
            overflow,
            events = order.ToArray(),
            productPass = false,
        };
    }

    struct PressOutcome
    {
        internal bool Inactive,
            SampledInactive,
            ArmedInactive,
            Caption;
        internal string Before,
            After;
    }

    static PressOutcome ReadOutcome()
    {
        if (!clicked)
            return new PressOutcome { Before = "unknown", After = "unknown" };
        return new PressOutcome
        {
            Inactive = inactive,
            SampledInactive = sampledInactive,
            ArmedInactive = armedInactive,
            Caption = caption,
            Before = before,
            After = lastState,
        };
    }

    static bool ForegroundIsTarget()
    {
        return clicked && GetForegroundWindow() == target;
    }

    static string ReleaseDelay()
    {
        return clicked && released ? Delay(releaseAt - startAt) : "unavailable";
    }

    [STAThread]
    static void Main(string[] args)
    {
        if (IsSelfTest(args))
        {
            SelfTest();
            return;
        }
        if (args.Length != 2 || args[0] != "--observe-consented")
            throw new Exception("Explicit consent required");
        file = args[1];
        SetProcessDpiAwarenessContext(new IntPtr(-4));
        Application.EnableVisualStyles();
        BuildPanel();
        WireControls();
        var timer = new Timer { Interval = 20 };
        long sessionAt = clock.ElapsedMilliseconds;
        timer.Tick += delegate
        {
            Tick();
            if (clock.ElapsedMilliseconds - sessionAt >= 1200000)
                panel.Close();
        };
        timer.Start();
        Application.Run(panel);
        Stop();
    }

    static bool IsSelfTest(string[] args)
    {
        return args.Length == 1 && args[0] == "--self-test";
    }

    static void SelfTest()
    {
        foreach (
            var boundary in new[]
            {
                new DelayBoundary { Milliseconds = 50, Category = "0-50ms" },
                new DelayBoundary { Milliseconds = 51, Category = "51-100ms" },
                new DelayBoundary { Milliseconds = 501, Category = "501-1000ms" },
            }
        )
            CheckDelay(boundary);
        order.Clear();
        for (int i = 0; i < 65; i++)
            Add("mouse-down");
        if (order.Count != 64 || !overflow)
            throw new Exception("Bounded trace");
        Console.WriteLine("INACTIVE_CAPTION_SELF_TEST_OK");
    }

    struct DelayBoundary
    {
        internal long Milliseconds;
        internal string Category;
    }

    static void CheckDelay(DelayBoundary boundary)
    {
        if (Delay(boundary.Milliseconds) != boundary.Category)
            throw new Exception("Delay boundary");
    }

    static void BuildPanel()
    {
        panel = new Form
        {
            Text = "Issue 152 - consented caption click probe",
            Size = new Size(760, 220),
            TopMost = true,
        };
        scenario = new ComboBox
        {
            Left = 12,
            Top = 12,
            Width = 460,
            DropDownStyle = ComboBoxStyle.DropDownList,
        };
        scenario.Items.AddRange(
            new object[]
            {
                "Chrome-normal-maximize",
                "Chrome-normal-minimize",
                "Chrome-maximized-minimize",
                "ChatGPT-normal-maximize",
                "ChatGPT-normal-minimize",
                "ChatGPT-maximized-minimize",
                "Obsidian-normal-maximize",
                "Obsidian-normal-minimize",
                "Obsidian-maximized-minimize",
                "control-active-maximize",
                "control-background-body",
            }
        );
        scenario.SelectedIndex = 0;
        arm = new Button
        {
            Text = "ARM (5 sec)",
            Left = 490,
            Top = 12,
            Width = 110,
        };
        finish = new Button
        {
            Text = "FINISH",
            Left = 610,
            Top = 12,
            Width = 100,
            Enabled = false,
        };
        status = new Label
        {
            Left = 12,
            Top = 60,
            Width = 710,
            Height = 100,
            Text =
                "Select case. ARM, then focus another window within 5 seconds.\nClick the exposed target caption button after ARMED.\nAuto FINISH 2 seconds after release; 20 second limit. No titles, paths, keys or coordinates saved.",
        };
        panel.Controls.AddRange(new Control[] { scenario, arm, finish, status });
    }

    static void WireControls()
    {
        arm.Click += delegate
        {
            caseName = scenario.SelectedItem.ToString();
            arm.Enabled = scenario.Enabled = false;
            pending = true;
            armAt = clock.ElapsedMilliseconds;
            status.Text =
                "5 seconds: focus the starting window. Wait for ARMED before the test click.";
        };
        finish.Click += delegate
        {
            Finish(TrialStop.Manual);
        };
        panel.FormClosing += delegate
        {
            if (observing)
                Finish(TrialStop.Closed);
            Stop();
        };
    }

    static void Tick()
    {
        if (ArmReady())
            Start();
        if (observing)
            SampleTrial();
    }

    static bool ArmReady()
    {
        return pending && clock.ElapsedMilliseconds - armAt >= 5000;
    }

    static void SampleTrial()
    {
        if (!clicked)
            sampledForeground = GetForegroundWindow();
        Sample();
        if (ReleaseSettled())
            Finish(TrialStop.Settled);
        else if (clock.ElapsedMilliseconds - startAt >= 20000)
            Finish(TrialStop.Timeout);
    }

    static bool ReleaseSettled()
    {
        return released && clock.ElapsedMilliseconds - releaseAt >= 2000;
    }
}
