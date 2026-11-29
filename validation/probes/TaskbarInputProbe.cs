// Research only. UIA identities/rectangles stay in memory; only trial summaries are saved.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Automation;
using System.Windows.Forms;

class TaskbarInputProbe
{
    [StructLayout(LayoutKind.Sequential)]
    public struct Point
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

    [StructLayout(LayoutKind.Sequential)]
    struct KeyData
    {
        public uint Key,
            Scan,
            Flags,
            Time;
        public UIntPtr Extra;
    }

    delegate IntPtr Hook(int code, IntPtr message, IntPtr data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr FindWindowW(string cls, string name);

    [DllImport("user32.dll")]
    static extern IntPtr WindowFromPhysicalPoint(Point point);

    [DllImport("user32.dll")]
    static extern bool SetProcessDpiAwarenessContext(IntPtr context);

    [DllImport("user32.dll")]
    static extern IntPtr GetThreadDpiAwarenessContext();

    [DllImport("user32.dll")]
    static extern int GetAwarenessFromDpiAwarenessContext(IntPtr context);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetClassNameW(IntPtr window, System.Text.StringBuilder name, int count);

    [DllImport("user32.dll")]
    static extern IntPtr GetAncestor(IntPtr window, uint flags);

    [DllImport("user32.dll")]
    static extern short GetAsyncKeyState(int key);

    [DllImport("user32.dll", SetLastError = true)]
    static extern IntPtr SetWindowsHookExW(int id, Hook callback, IntPtr module, uint thread);

    [DllImport("user32.dll")]
    static extern bool UnhookWindowsHookEx(IntPtr hook);

    [DllImport("user32.dll")]
    static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr GetModuleHandleW(string name);

    public class Item
    {
        public string Id;
        public double X,
            Y,
            W,
            H;
    }

    public class Snapshot
    {
        public string Error = "none";
        public bool Secondary;
        public double X,
            Y,
            W,
            H;
        public List<Item> Items = new List<Item>();
    }

    struct KeyInput
    {
        public uint Key;
        public bool Down,
            Injected;
    }

    // Only Win/modifier/digit state is retained, never text or arbitrary key sequences.
    class KeyState
    {
        readonly HashSet<uint> held = new HashSet<uint>(),
            synthetic = new HashSet<uint>();
        bool tainted;

        public int Step(KeyInput input)
        {
            if (!RelevantKey(input.Key))
                return 0;
            if (input.Injected)
            {
                tainted = true;
                Update(synthetic, input);
                ResetAtNeutral();
                return 0;
            }
            bool repeat = held.Contains(input.Key);
            Update(held, input);
            int slot = input.Down && !repeat ? ResolveSlot(input) : 0;
            ResetAtNeutral();
            return slot;
        }

        static void Update(HashSet<uint> keys, KeyInput input)
        {
            if (input.Down)
                keys.Add(input.Key);
            else
                keys.Remove(input.Key);
        }

        static bool Digit(uint key)
        {
            return key >= 0x30 && key <= 0x39;
        }

        static bool Modifier(uint key)
        {
            return key == 0x10 || key == 0x11 || key == 0x12 || (key >= 0xa0 && key <= 0xa5);
        }

        static bool RelevantKey(uint key)
        {
            return key == 0x5b || key == 0x5c || Digit(key) || Modifier(key);
        }

        void ResetAtNeutral()
        {
            if (held.Count == 0 && synthetic.Count == 0)
                tainted = false;
        }

        bool HasModifier()
        {
            foreach (uint key in held)
                if (Modifier(key))
                    return true;
            return false;
        }

        int ResolveSlot(KeyInput input)
        {
            if (tainted || !Digit(input.Key))
                return 0;
            bool winHeld = held.Contains(0x5b) || held.Contains(0x5c);
            if (!winHeld || HasModifier())
                return 0;
            return input.Key == 0x30 ? 10 : (int)input.Key - 0x30;
        }
    }

    static JavaScriptSerializer json = new JavaScriptSerializer();

    static Snapshot Inspect()
    {
        Snapshot result = new Snapshot();
        result.Secondary = FindWindowW("Shell_SecondaryTrayWnd", null) != IntPtr.Zero;
        IntPtr bar = FindWindowW("Shell_TrayWnd", null);
        if (bar == IntPtr.Zero)
        {
            result.Error = "primary-taskbar-missing";
            return result;
        }
        AutomationElement root = AutomationElement.FromHandle(bar);
        System.Windows.Rect bounds = root.Current.BoundingRectangle;
        if (bounds.IsEmpty || bounds.Width <= bounds.Height)
        {
            result.Error = "unsupported-geometry";
            return result;
        }
        result.X = bounds.X;
        result.Y = bounds.Y;
        result.W = bounds.Width;
        result.H = bounds.Height;
        AutomationElementCollection buttons = root.FindAll(
            TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button)
        );
        var scan = new TaskbarButtons(result, bounds);
        foreach (AutomationElement button in buttons)
            scan.Observe(button);
        SortButtons(result);
        return result;
    }

    sealed class TaskbarButtons
    {
        readonly Snapshot result;
        readonly System.Windows.Rect bounds;
        readonly HashSet<string> ids = new HashSet<string>();

        public TaskbarButtons(Snapshot result, System.Windows.Rect bounds)
        {
            this.result = result;
            this.bounds = bounds;
        }

        public void Observe(AutomationElement button)
        {
            string id = button.Current.AutomationId,
                cls = button.Current.ClassName;
            // Shell implementation detail, not a documented stable Windows contract.
            if (
                id.IndexOf("Overflow", StringComparison.OrdinalIgnoreCase) >= 0
                && !button.Current.IsOffscreen
            )
                result.Error = "overflow-unknown";
            if (!IsAppButton(id, cls))
                return;
            System.Windows.Rect rect = button.Current.BoundingRectangle;
            if (!IsVisibleAppButton(button, rect))
            {
                result.Error = "hidden-app-unknown";
                return;
            }
            if (!ids.Add(id))
                result.Error = "duplicate-identity";
            result.Items.Add(
                new Item
                {
                    Id = id,
                    X = rect.X,
                    Y = rect.Y,
                    W = rect.Width,
                    H = rect.Height,
                }
            );
        }

        bool IsAppButton(string id, string cls)
        {
            bool identified = id.StartsWith("Appid:", StringComparison.OrdinalIgnoreCase);
            bool appClass = cls.IndexOf("TaskListButton", StringComparison.OrdinalIgnoreCase) >= 0;
            if (identified && appClass)
                return true;
            if (identified || appClass)
                result.Error = "unclassified-app-button";
            return false;
        }

        static bool HasBounds(System.Windows.Rect bounds)
        {
            return !bounds.IsEmpty && bounds.Width > 0 && bounds.Height > 0;
        }

        bool IsVisibleAppButton(AutomationElement button, System.Windows.Rect rect)
        {
            if (!HasBounds(rect))
                return false;
            return !button.Current.IsOffscreen && bounds.Contains(rect);
        }
    }

    static void SortButtons(Snapshot result)
    {
        result.Items.Sort(
            delegate(Item a, Item b)
            {
                return a.X.CompareTo(b.X);
            }
        );
        for (int i = 1; i < result.Items.Count; i++)
            if (result.Items[i - 1].X + result.Items[i - 1].W > result.Items[i].X)
                result.Error = "overlapping-buttons";
        if (result.Items.Count == 0 && result.Error == "none")
            result.Error = "no-app-buttons";
    }

    static Process queryWorker;
    static readonly object workerLock = new object();

    static void StopWorker()
    {
        lock (workerLock)
        {
            if (queryWorker == null)
                return;
            try
            {
                if (!queryWorker.HasExited)
                    queryWorker.Kill();
            }
            catch { }
            queryWorker.Dispose();
            queryWorker = null;
        }
    }

    enum WorkerRequest
    {
        Snapshot,
        FixtureDelay,
        FixtureSnapshot,
    }

    static readonly Dictionary<WorkerRequest, string> workerRequests = new Dictionary<
        WorkerRequest,
        string
    >
    {
        { WorkerRequest.Snapshot, "snapshot" },
        { WorkerRequest.FixtureDelay, "fixture-delay" },
        { WorkerRequest.FixtureSnapshot, "fixture-snapshot" },
    };

    static Snapshot Query(WorkerRequest request = WorkerRequest.Snapshot)
    {
        // A stuck provider cannot block the hook message pump or outlive the query timeout.
        try
        {
            Process worker;
            lock (workerLock)
            {
                if (closing)
                    return new Snapshot { Error = "closing" };
                if (queryWorker == null || queryWorker.HasExited)
                {
                    if (queryWorker != null)
                        queryWorker.Dispose();
                    queryWorker = new Process();
                    queryWorker.StartInfo = new ProcessStartInfo(
                        Application.ExecutablePath,
                        "--snapshot-worker " + Process.GetCurrentProcess().Id
                    )
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardInput = true,
                    };
                    queryWorker.Start();
                }
                worker = queryWorker;
            }
            string output = null;
            Thread reader = new Thread(
                delegate()
                {
                    try
                    {
                        output = worker.StandardOutput.ReadLine();
                    }
                    catch { }
                }
            );
            reader.IsBackground = true;
            reader.Start();
            worker.StandardInput.WriteLine(workerRequests[request]);
            worker.StandardInput.Flush();
            if (!reader.Join(2000))
            {
                StopWorker();
                reader.Join(1000);
                return new Snapshot { Error = "provider-timeout" };
            }
            if (output == null)
            {
                StopWorker();
                return new Snapshot { Error = "provider-failed" };
            }
            return json.Deserialize<Snapshot>(output);
        }
        catch
        {
            StopWorker();
            return new Snapshot { Error = "query-failed" };
        }
    }

    static string Fingerprint(Snapshot value)
    {
        return json.Serialize(value);
    }

    static int Hit(Snapshot value, Point point)
    {
        if (value.Error != "none")
            return 0;
        for (int i = 0; i < Math.Min(10, value.Items.Count); i++)
        {
            Item item = value.Items[i];
            if (Contains(item, point))
                return i + 1;
        }
        return 0;
    }

    static bool Contains(Item item, Point point)
    {
        return point.X >= item.X
            && point.X < item.X + item.W
            && point.Y >= item.Y
            && point.Y < item.Y + item.H;
    }

    static Form panel;
    static Label status;
    static ComboBox scenario;
    static NumericUpDown expected;
    static Button arm,
        finish;
    static TextBox trace;
    static string file;
    static Snapshot current;
    static string baseline;
    static long snapshotStart,
        trialStart;
    static bool busy,
        armed,
        closing,
        finishing;
    static string unknown;
    static int mouseCount,
        keyCount,
        mouseSlot,
        keySlot,
        unknownInputs,
        trial,
        primaryDowns,
        boundsDowns,
        itemDowns,
        secondaryDowns;
    static long maxQueryMs,
        maxInputSnapshotAgeMs;
    static KeyState keys;
    static bool mouseHeld;
    static int mouseDownSlot;
    static IntPtr mouseHook,
        keyHook,
        primary;
    static Hook mouseCallback = Mouse,
        keyCallback = Key;
    static Stopwatch clock = Stopwatch.StartNew();

    static void Save(object row)
    {
        string line = json.Serialize(row);
        File.AppendAllText(file, line + Environment.NewLine, new System.Text.UTF8Encoding(false));
        trace.AppendText(line + Environment.NewLine);
    }

    enum RefreshPhase
    {
        Observe,
        Arm,
        Finish,
    }

    sealed class SnapshotRefresh
    {
        public Snapshot Result;
        public long Started;
        public RefreshPhase Phase;
    }

    static void Refresh(RefreshPhase phase)
    {
        if (busy || closing)
            return;
        busy = true;
        long started = clock.ElapsedMilliseconds;
        Thread thread = new Thread(
            delegate()
            {
                var refresh = new SnapshotRefresh
                {
                    Result = Query(),
                    Started = started,
                    Phase = phase,
                };
                try
                {
                    panel.BeginInvoke((Action)(() => ApplySnapshot(refresh)));
                }
                catch (InvalidOperationException) { }
            }
        );
        thread.IsBackground = true;
        thread.Start();
    }

    static void ApplySnapshot(SnapshotRefresh refresh)
    {
        busy = false;
        if (closing)
            return;
        current = refresh.Result;
        snapshotStart = refresh.Started;
        if (armed || finishing)
            maxQueryMs = Math.Max(maxQueryMs, clock.ElapsedMilliseconds - refresh.Started);
        ShowSnapshotStatus(refresh.Result);
        PrepareSnapshotTrial(refresh);
        ContinueSnapshotTrial(refresh.Phase);
    }

    static void ShowSnapshotStatus(Snapshot result)
    {
        status.Text =
            (armed ? "ARMED. " : "DISARMED. ")
            + "Primary apps: "
            + result.Items.Count
            + "; secondary: "
            + result.Secondary
            + "; "
            + result.Error
            + ". Left-to-right rank is a research candidate.";
    }

    static void PrepareSnapshotTrial(SnapshotRefresh refresh)
    {
        if (refresh.Phase == RefreshPhase.Arm)
        {
            RecordArmQuery(refresh);
            BeginTrial();
        }
        else if (SnapshotInUse() && ChangedSnapshot(refresh.Result))
            unknown = "layout-changed-or-query-failed";
    }

    static bool SnapshotInUse()
    {
        return armed || finishing;
    }

    static bool ChangedSnapshot(Snapshot result)
    {
        return result.Error != "none" || Fingerprint(result) != baseline;
    }

    static void RecordArmQuery(SnapshotRefresh refresh)
    {
        Save(
            new
            {
                kind = "arm-query",
                primaryApps = refresh.Result.Items.Count,
                secondaryPresent = refresh.Result.Secondary,
                error = refresh.Result.Error,
                queryFresh = clock.ElapsedMilliseconds - refresh.Started <= 750,
            }
        );
    }

    static void ContinueSnapshotTrial(RefreshPhase phase)
    {
        if (phase == RefreshPhase.Finish)
            EndTrial();
        else if (finishing)
            Refresh(RefreshPhase.Finish);
        else if (!armed)
            arm.Enabled = true;
    }

    static readonly int[] neutralKeys =
    {
        0x30,
        0x31,
        0x32,
        0x33,
        0x34,
        0x35,
        0x36,
        0x37,
        0x38,
        0x39,
        1,
        2,
        4,
        0x10,
        0x11,
        0x12,
        0x5b,
        0x5c,
    };

    static bool Neutral()
    {
        foreach (int key in neutralKeys)
            if (GetAsyncKeyState(key) < 0)
                return false;
        return true;
    }

    static bool SnapshotReadyForArm()
    {
        return current.Error == "none" && clock.ElapsedMilliseconds - snapshotStart <= 750;
    }

    static void BeginTrial()
    {
        if (!SnapshotReadyForArm() || !Neutral())
        {
            status.Text +=
                " ARM refused: query must be fresh and keys/buttons released. Retry ARM.";
            arm.Enabled = true;
            return;
        }
        keys = new KeyState();
        mouseHeld = false;
        mouseCount = keyCount = mouseSlot = keySlot = unknownInputs = 0;
        primaryDowns = boundsDowns = itemDowns = secondaryDowns = 0;
        maxQueryMs = clock.ElapsedMilliseconds - snapshotStart;
        maxInputSnapshotAgeMs = 0;
        unknown = "none";
        baseline = Fingerprint(current);
        primary = FindWindowW("Shell_TrayWnd", null);
        mouseHook = SetWindowsHookExW(14, mouseCallback, GetModuleHandleW(null), 0);
        keyHook = SetWindowsHookExW(13, keyCallback, GetModuleHandleW(null), 0);
        if (mouseHook == IntPtr.Zero || keyHook == IntPtr.Zero)
        {
            StopHooks();
            status.Text = "Hook setup failed; no trial.";
            arm.Enabled = true;
            return;
        }
        trialStart = clock.ElapsedMilliseconds;
        armed = true;
        scenario.Enabled = expected.Enabled = false;
        finish.Enabled = true;
        status.Text =
            "ARMED (30 seconds maximum). Perform the selected case, then FINISH. No foreground/result tracking.";
    }

    static bool Fresh()
    {
        return armed
            && unknown == "none"
            && current != null
            && clock.ElapsedMilliseconds - snapshotStart <= 750;
    }

    static IntPtr Mouse(int code, IntPtr message, IntPtr data)
    {
        if (code >= 0 && armed)
        {
            long type = message.ToInt64();
            if (type == 0x201 || type == 0x202)
                ObserveMouse(type, (MouseData)Marshal.PtrToStructure(data, typeof(MouseData)));
        }
        return CallNextHookEx(IntPtr.Zero, code, message, data);
    }

    static void ObserveMouse(long type, MouseData input)
    {
        if ((input.Flags & 1) != 0)
            ResetMousePress();
        else if (type == 0x201)
            ObserveMousePress(input);
        else
            ObserveMouseRelease(input);
    }

    static void ResetMousePress()
    {
        mouseHeld = false;
        mouseDownSlot = 0;
    }

    static void ObserveMousePress(MouseData input)
    {
        if (mouseHeld)
            return;
        mouseHeld = true;
        IntPtr root = GetAncestor(WindowFromPhysicalPoint(input.Point), 2);
        var press = new TaskbarPress
        {
            Root = root,
            Primary = root == primary,
            InBounds = InPrimaryBounds(input.Point),
            Point = input.Point,
        };
        CountTaskbarPress(press);
    }

    struct TaskbarPress
    {
        public IntPtr Root;
        public bool Primary,
            InBounds;
        public Point Point;
    }

    static void CountTaskbarPress(TaskbarPress press)
    {
        if (press.Primary)
            RecordPrimaryPress();
        if (press.InBounds)
            boundsDowns++;
        int hit = Hit(current, press.Point);
        if (hit > 0)
            itemDowns++;
        RecordSecondaryPress(press);
        TrackPressSlot(press, hit);
    }

    static void TrackPressSlot(TaskbarPress press, int hit)
    {
        if (press.InBounds && !press.Primary)
            unknownInputs++;
        mouseDownSlot = Fresh() && press.Primary ? hit : 0;
        if (press.Primary && !Fresh())
            unknownInputs++;
    }

    static void RecordPrimaryPress()
    {
        primaryDowns++;
        maxInputSnapshotAgeMs = Math.Max(
            maxInputSnapshotAgeMs,
            clock.ElapsedMilliseconds - snapshotStart
        );
    }

    static void RecordSecondaryPress(TaskbarPress press)
    {
        System.Text.StringBuilder cls = new System.Text.StringBuilder(80);
        GetClassNameW(press.Root, cls, cls.Capacity);
        if (cls.ToString() == "Shell_SecondaryTrayWnd")
        {
            secondaryDowns++;
            unknownInputs++;
        }
    }

    static bool InPrimaryBounds(Point point)
    {
        return point.X >= current.X
            && point.X < current.X + current.W
            && point.Y >= current.Y
            && point.Y < current.Y + current.H;
    }

    static void ObserveMouseRelease(MouseData input)
    {
        if (mouseHeld && mouseDownSlot > 0)
        {
            if (!Fresh())
                unknownInputs++;
        }
        if (IsSameSlotRelease(input))
        {
            mouseCount++;
            mouseSlot = mouseDownSlot;
        }
        ResetMousePress();
    }

    static bool IsSameSlotRelease(MouseData input)
    {
        if (!mouseHeld || !Fresh())
            return false;
        if (GetAncestor(WindowFromPhysicalPoint(input.Point), 2) != primary)
            return false;
        return mouseDownSlot > 0 && Hit(current, input.Point) == mouseDownSlot;
    }

    static readonly HashSet<long> keyMessages = new HashSet<long> { 0x100, 0x104, 0x101, 0x105 };

    static IntPtr Key(int code, IntPtr message, IntPtr data)
    {
        if (code >= 0 && armed)
        {
            long type = message.ToInt64();
            if (keyMessages.Contains(type))
                ObserveKey(type, (KeyData)Marshal.PtrToStructure(data, typeof(KeyData)));
        }
        return CallNextHookEx(IntPtr.Zero, code, message, data);
    }

    static void ObserveKey(long type, KeyData input)
    {
        int slot = keys.Step(
            new KeyInput
            {
                Key = input.Key,
                Down = type == 0x100 || type == 0x104,
                Injected = (input.Flags & 0x10) != 0,
            }
        );
        if (slot <= 0)
            return;
        maxInputSnapshotAgeMs = Math.Max(
            maxInputSnapshotAgeMs,
            clock.ElapsedMilliseconds - snapshotStart
        );
        if (!Fresh())
            unknownInputs++;
        else if (slot <= current.Items.Count)
        {
            keyCount++;
            keySlot = slot;
        }
    }

    static void StopHooks()
    {
        armed = false;
        if (mouseHook != IntPtr.Zero)
            UnhookWindowsHookEx(mouseHook);
        if (keyHook != IntPtr.Zero)
            UnhookWindowsHookEx(keyHook);
        mouseHook = keyHook = IntPtr.Zero;
    }

    static void FinishTrial()
    {
        if (!armed)
            return;
        StopHooks();
        finishing = true;
        finish.Enabled = false;
        if (!busy)
            Refresh(RefreshPhase.Finish);
    }

    static void EndTrial()
    {
        if (!finishing)
            return;
        if (current.Error != "none" || Fingerprint(current) != baseline)
            unknown = "layout-changed-or-query-failed";
        if (unknownInputs > 0)
            unknown = "input-mapping-unknown";
        Save(
            new
            {
                kind = "trial",
                index = ++trial,
                scenario = Convert.ToString(scenario.SelectedItem),
                expectedSlot = (int)expected.Value,
                mouseCandidates = mouseCount,
                keyCandidates = keyCount,
                mouseSlot = mouseSlot,
                keySlot = keySlot,
                unknown = unknown,
                primaryApps = current.Items.Count,
                secondaryPresent = current.Secondary,
                primaryMouseDowns = primaryDowns,
                withinPrimaryBoundsDowns = boundsDowns,
                appBoundsDowns = itemDowns,
                secondaryMouseDowns = secondaryDowns,
                maxQueryMs = maxQueryMs,
                maxInputSnapshotAgeMs = maxInputSnapshotAgeMs,
                eventTimeMappingProven = false,
                productPass = false,
            }
        );
        finishing = false;
        scenario.Enabled = expected.Enabled = arm.Enabled = true;
        status.Text =
            "DISARMED. Review summary. No hooks active. Change case/expected slot before ARM.";
    }

    static void Check(bool value, string label)
    {
        if (!value)
            throw new Exception("Self-test: " + label);
    }

    static void SelfTest()
    {
        VerifyBasicChords();
        VerifyInjectedChords();
        VerifySlotMapping();
        VerifyItemBounds();
        VerifySnapshotWorker();
        Console.WriteLine("TASKBAR_INPUT_SELF_TEST_OK (25 fixture checks; no live observation)");
    }

    static void VerifyBasicChords()
    {
        KeyState state = new KeyState();
        state.Step(new KeyInput { Key = 0x5b, Down = true });
        Check(state.Step(new KeyInput { Key = 0x31, Down = true }) == 1, "Win+1");
        Check(state.Step(new KeyInput { Key = 0x31, Down = true }) == 0, "repeat");
        state.Step(new KeyInput { Key = 0x31 });
        Check(state.Step(new KeyInput { Key = 0x30, Down = true }) == 10, "Win+0");
    }

    static void VerifyInjectedChords()
    {
        var state = new KeyState();
        state.Step(new KeyInput { Key = 0x5c, Down = true });
        state.Step(new KeyInput { Key = 0xa0, Down = true });
        Check(state.Step(new KeyInput { Key = 0x39, Down = true }) == 0, "extra modifier");
        state = new KeyState();
        state.Step(
            new KeyInput
            {
                Key = 0x5b,
                Down = true,
                Injected = true,
            }
        );
        Check(state.Step(new KeyInput { Key = 0x31, Down = true }) == 0, "injected modifier");
        state = new KeyState();
        state.Step(new KeyInput { Key = 0x5b, Down = true });
        Check(
            state.Step(
                new KeyInput
                {
                    Key = 0x31,
                    Down = true,
                    Injected = true,
                }
            ) == 0,
            "injected digit"
        );
        state = new KeyState();
        state.Step(
            new KeyInput
            {
                Key = 0x5b,
                Down = true,
                Injected = true,
            }
        );
        state.Step(
            new KeyInput
            {
                Key = 0x31,
                Down = true,
                Injected = true,
            }
        );
        state.Step(new KeyInput { Key = 0x31, Injected = true });
        state.Step(new KeyInput { Key = 0x5b, Injected = true });
        state.Step(new KeyInput { Key = 0x5b, Down = true });
        Check(
            state.Step(new KeyInput { Key = 0x31, Down = true }) == 1,
            "recover after injected chord"
        );
        state = new KeyState();
        Check(state.Step(new KeyInput { Key = 0x31, Down = true }) == 0, "no Win");
    }

    static void VerifySlotMapping()
    {
        uint[] digits = { 0x31, 0x32, 0x33, 0x34, 0x35, 0x36, 0x37, 0x38, 0x39, 0x30 };
        for (int i = 0; i < digits.Length; i++)
        {
            var state = new KeyState();
            state.Step(new KeyInput { Key = 0x5c, Down = true });
            Check(
                state.Step(new KeyInput { Key = digits[i], Down = true }) == i + 1,
                "all ten slot mappings"
            );
        }
    }

    static void VerifyItemBounds()
    {
        Snapshot value = new Snapshot();
        value.Items.Add(
            new Item
            {
                Id = "fixture",
                X = 10,
                Y = 10,
                W = 20,
                H = 20,
            }
        );
        Check(Hit(value, new Point { X = 10, Y = 10 }) == 1, "hit");
        Check(Hit(value, new Point { X = 30, Y = 10 }) == 0, "edge");
        value.Error = "overflow-unknown";
        Check(Hit(value, new Point { X = 15, Y = 15 }) == 0, "unknown layout");
    }

    static void VerifySnapshotWorker()
    {
        try
        {
            Check(Query(WorkerRequest.FixtureSnapshot).Items.Count == 1, "worker roundtrip");
            int workerPid = queryWorker.Id;
            Check(
                Query(WorkerRequest.FixtureSnapshot).Items.Count == 1
                    && queryWorker.Id == workerPid,
                "worker reuse"
            );
            Check(
                Query(WorkerRequest.FixtureDelay).Error == "provider-timeout",
                "blocked worker timeout"
            );
            Check(
                Query(WorkerRequest.FixtureSnapshot).Items.Count == 1
                    && queryWorker.Id != workerPid,
                "worker restart"
            );
        }
        finally
        {
            StopWorker();
        }
    }

    [STAThread]
    static void Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--self-test")
        {
            SelfTest();
            return;
        }
        SetProcessDpiAwarenessContext(new IntPtr(-4));
        if (GetAwarenessFromDpiAwarenessContext(GetThreadDpiAwarenessContext()) != 2)
            throw new InvalidOperationException("Per-monitor DPI awareness required");
        if (args.Length != 2)
            throw new ArgumentException("Explicit consent required");
        if (args[0] == "--snapshot-worker")
        {
            using (Process parent = Process.GetProcessById(int.Parse(args[1])))
                RunSnapshotWorker(parent);
            return;
        }
        if (args[0] != "--observe-consented")
            throw new ArgumentException("Explicit consent required");
        file = args[1];
        Application.EnableVisualStyles();
        BuildPanel();
        BindTrialControls();
        System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 250 };
        timer.Tick += (sender, eventArgs) => PollSnapshot();
        timer.Start();
        panel.FormClosing += delegate
        {
            CloseProbe(timer);
        };
        panel.FormClosed += delegate
        {
            RecordSessionEnd();
        };
        Application.Run(panel);
        GC.KeepAlive(mouseCallback);
        GC.KeepAlive(keyCallback);
    }

    static void PollSnapshot()
    {
        if (armed && clock.ElapsedMilliseconds - trialStart >= 30000)
            FinishTrial();
        else if (armed && !busy)
            Refresh(RefreshPhase.Observe);
    }

    static void RunSnapshotWorker(Process parent)
    {
        IntPtr parentHandle = parent.Handle;
        long activeSince = -1;
        Stopwatch lifetime = Stopwatch.StartNew();
        using (
            System.Threading.Timer watchdog = new System.Threading.Timer(
                delegate(object unused)
                {
                    try
                    {
                        long start = Interlocked.Read(ref activeSince);
                        if (parent.HasExited || WorkerExpired(lifetime, start))
                            Environment.Exit(3);
                    }
                    catch
                    {
                        Environment.Exit(3);
                    }
                },
                null,
                100,
                100
            )
        )
        {
            string request;
            while ((request = Console.ReadLine()) != null)
            {
                Interlocked.Exchange(ref activeSince, lifetime.ElapsedMilliseconds);
                Snapshot result = WorkerSnapshot(request);
                if (result == null)
                    return;
                Console.WriteLine(json.Serialize(result));
                Console.Out.Flush();
                Interlocked.Exchange(ref activeSince, -1);
            }
        }
        GC.KeepAlive(parentHandle);
    }

    static bool WorkerExpired(Stopwatch lifetime, long start)
    {
        return start >= 0 && lifetime.ElapsedMilliseconds - start >= 2500;
    }

    static Snapshot WorkerSnapshot(string request)
    {
        if (request == "fixture-delay")
        {
            Thread.Sleep(Timeout.Infinite);
            return null;
        }
        if (request == "fixture-snapshot")
        {
            var result = new Snapshot();
            result.Items.Add(
                new Item
                {
                    Id = "fixture",
                    X = 10,
                    Y = 10,
                    W = 20,
                    H = 20,
                }
            );
            return result;
        }
        else if (request == "snapshot")
        {
            try
            {
                return Inspect();
            }
            catch
            {
                return new Snapshot { Error = "uia-failed" };
            }
        }
        else
            return null;
    }

    private static void BuildPanel()
    {
        panel = new Form
        {
            Text = "W12 Taskbar Input Research — manual ARM",
            Width = 900,
            Height = 540,
        };
        status = new Label
        {
            Left = 12,
            Top = 10,
            Width = 850,
            Height = 60,
            Text =
                "DISARMED. No hooks active. Select case and expected app number (0 = exclusion).",
        };
        BuildScenarioControls();
        arm = new Button
        {
            Left = 12,
            Top = 120,
            Width = 220,
            Height = 40,
            Text = "ARM (fresh UIA query)",
        };
        finish = new Button
        {
            Left = 250,
            Top = 120,
            Width = 220,
            Height = 40,
            Text = "FINISH / disarm",
            Enabled = false,
        };
        trace = new TextBox
        {
            Left = 12,
            Top = 180,
            Width = 850,
            Height = 300,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Both,
        };
        panel.Controls.AddRange(new Control[] { status, scenario, expected, arm, finish, trace });
    }

    static void BuildScenarioControls()
    {
        scenario = new ComboBox
        {
            Left = 12,
            Top = 80,
            Width = 340,
            DropDownStyle = ComboBoxStyle.DropDownList,
        };
        scenario.Items.AddRange(
            new object[]
            {
                "mouse-app",
                "key-app",
                "key-zero",
                "key-repeat",
                "key-extra-modifier",
                "key-absent",
                "non-app",
                "thumbnail",
                "reorder",
                "pin-unpin",
                "launch-exit",
                "overflow",
                "secondary-taskbar",
            }
        );
        scenario.SelectedIndex = 0;
        expected = new NumericUpDown
        {
            Left = 370,
            Top = 80,
            Minimum = 0,
            Maximum = 10,
            Value = 1,
        };
    }

    private static void BindTrialControls()
    {
        arm.Click += delegate
        {
            arm.Enabled = false;
            Refresh(RefreshPhase.Arm);
        };
        finish.Click += delegate
        {
            FinishTrial();
        };
    }

    private static void CloseProbe(System.Windows.Forms.Timer timer)
    {
        StopHooks();
        closing = true;
        timer.Stop();
        StopWorker();
    }

    private static void RecordSessionEnd()
    {
        Save(
            new
            {
                kind = "session-end",
                completedTrials = trial,
                unfinishedTrialDiscarded = finishing || !arm.Enabled,
            }
        );
    }
}
