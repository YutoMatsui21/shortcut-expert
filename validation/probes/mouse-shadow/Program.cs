using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;
using static NativeMethods;
using Point = NativeMethods.Point;

internal sealed class ShadowPanel : Form
{
    readonly ComboBox scenario = new()
    {
        Dock = DockStyle.Top,
        DropDownStyle = ComboBoxStyle.DropDownList,
    };
    readonly ComboBox app = new()
    {
        Dock = DockStyle.Top,
        DropDownStyle = ComboBoxStyle.DropDownList,
    };
    readonly Button arm = new() { Text = "ARM (5 second delay)", Dock = DockStyle.Top };
    readonly Button stop = new() { Text = "FINISH / STOP", Dock = DockStyle.Top };
    readonly Label status = new() { Dock = DockStyle.Fill };
    readonly System.Windows.Forms.Timer timer = new() { Interval = 50 };
    readonly Stopwatch clock = Stopwatch.StartNew();
    readonly InputHook mouseCallback,
        keyCallback;
    readonly EventHook eventCallback;
    readonly List<nint> hooks = new();
    readonly List<MouseShadowClicks.Press> clicks = new();
    readonly CandidateTracker current = new();
    readonly List<string> currentReasons = new();
    readonly string output;
    nint mouse,
        key,
        target;
    WindowState? before,
        endState;
    object? actualDrag;
    WindowCandidate? actualClick;
    MouseShadowClicks.Comparison? capturedClick;
    nint endForeground;
    Point press,
        release;
    MonitorBounds? releaseMonitor,
        releaseWork;
    long armAt,
        downAt,
        upAt,
        moveAge,
        endAt,
        resultAt;
    bool dragForegroundLost;
    bool waiting,
        active,
        released,
        moving,
        ended,
        conflict,
        injected,
        resize,
        apiFailed;
    string caseId = "",
        appId = "";
    int hit,
        trial;

    [DllImport("user32.dll")]
    static extern bool IsWindowArranged(nint w);

    internal ShadowPanel(string output)
    {
        this.output = output;
        Text = "Mouse Shadow — isolated physical-input research";
        Width = 650;
        Height = 310;
        TopMost = true;
        scenario.Items.AddRange(
            new object[]
            {
                "max-max",
                "normal-max",
                "half-max",
                "quarter-max",
                "half-half",
                "quarter-quarter",
                "same-placement",
                "resize",
                "cancel",
                "standard-double-max",
                "standard-double-restore",
                "custom-double-max",
                "custom-double-restore",
                "custom-single-minimize",
                "body-single",
                "body-double",
            }
        );
        app.Items.AddRange(new object[] { "chrome", "dia", "obsidian" });
        scenario.SelectedIndex = 0;
        app.SelectedIndex = 0;
        Controls.Add(status);
        Controls.Add(stop);
        Controls.Add(arm);
        Controls.Add(scenario);
        Controls.Add(app);
        mouseCallback = Mouse;
        keyCallback = Key;
        eventCallback = (_, kind, window, obj, child, _, _) =>
            ObserveEvent(kind, window, obj, child);
        arm.Click += (_, _) =>
        {
            caseId = scenario.Text;
            appId = app.Text;
            armAt = clock.ElapsedMilliseconds;
            waiting = true;
            arm.Enabled = false;
            status.Text = "Focus starting app. Hooks start in 5 seconds.";
        };
        stop.Click += (_, _) => Finish("manual-stop");
        FormClosing += (_, _) => Finish("closed");
        timer.Tick += (_, _) => Tick();
        timer.Start();
    }

    static MonitorBounds ToBounds(Rect r) => new(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);

    static (MonitorBounds?, MonitorBounds?) Monitor(nint h)
    {
        var info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
        return GetMonitorInfoW(h, ref info)
            ? (ToBounds(info.Monitor), ToBounds(info.Work))
            : (null, null);
    }

    WindowState? Read(nint w)
    {
        var p = new Placement { Length = (uint)Marshal.SizeOf<Placement>() };
        if (!IsWindow(w) || !GetWindowPlacement(w, ref p))
        {
            apiFailed = true;
            return null;
        }
        GetWindowThreadProcessId(w, out uint process);
        if (!ReadTargetStyle(w, process, out long style))
        {
            apiFailed = true;
            return null;
        }
        var (m, work) = Monitor(MonitorFromWindow(w, 0));
        if (MissingMonitor(m, work) || process == 0)
        {
            apiFailed = true;
            return null;
        }
        MonitorBounds? frame =
            DwmGetWindowAttribute(
                w,
                DWMWA_EXTENDED_FRAME_BOUNDS,
                out Rect r,
                (uint)Marshal.SizeOf<Rect>()
            ) == 0
                ? ToBounds(r)
                : null;
        return new(
            process,
            "ordinary-window",
            p.Show,
            IsWindowArranged(w),
            m!,
            DisplayContext.HorizontalPair(),
            DisplayContext.Layout(),
            frame,
            work,
            GetDpiForWindow(w),
            DisplayContext.TwoDisplayPair(),
            WindowDockSettings.ReadMouseDockThreshold()
        )
        {
            HasCaption = (style & WS_CAPTION) == WS_CAPTION,
        };
    }

    static bool MissingMonitor(MonitorBounds? monitor, MonitorBounds? work) =>
        monitor is null || work is null;

    static bool ReadTargetStyle(nint w, uint process, out long style)
    {
        var cls = new StringBuilder(256);
        GetClassNameW(w, cls, cls.Capacity);
        style = GetWindowStyleChecked(w, -16).ToInt64();
        bool styleOk = Marshal.GetLastPInvokeError() == 0;
        long extended = GetWindowStyleChecked(w, -20).ToInt64();
        bool extendedOk = Marshal.GetLastPInvokeError() == 0;
        bool? cloaked =
            DwmGetWindowAttribute(w, DWMWA_CLOAKED, out int cloak, 4) == 0 ? cloak != 0 : null;
        return styleOk
            && extendedOk
            && WindowTargetPolicy.Allows(
                process,
                (uint)Environment.ProcessId,
                new(
                    (style, extended),
                    GetWindow(w, 4) != 0,
                    cloaked,
                    cls.ToString(),
                    GetAncestor(w, GA_ROOT) == w
                )
            );
    }

    void Start()
    {
        waiting = false;
        dragForegroundLost = false;
        before = endState = null;
        actualDrag = null;
        actualClick = null;
        capturedClick = null;
        endForeground = 0;
        target = 0;
        clicks.Clear();
        currentReasons.Clear();
        current.Reset(1);
        current.Diagnostic = r =>
        {
            if (currentReasons.Count < 16 && !currentReasons.Contains(r.ToString()))
                currentReasons.Add(r.ToString());
        };
        conflict = injected = resize = apiFailed = released = moving = ended = false;
        endAt = upAt = resultAt = 0;
        mouse = SetWindowsHookExW(WH_MOUSE_LL, mouseCallback, GetModuleHandleW(null), 0);
        key = SetWindowsHookExW(WH_KEYBOARD_LL, keyCallback, GetModuleHandleW(null), 0);
        foreach (
            uint kind in new uint[]
            {
                EVENT_SYSTEM_MOVESIZESTART,
                EVENT_SYSTEM_MOVESIZEEND,
                EVENT_OBJECT_DESTROY,
                EVENT_SYSTEM_FOREGROUND,
            }
        )
            hooks.Add(SetWinEventHook(kind, kind, 0, eventCallback, 0, 0, 0));
        active = true;
        if (MissingHook())
        {
            Finish("hook-failed");
            return;
        }
        armAt = clock.ElapsedMilliseconds;
        status.Text = "ARMED: perform one case. Automatic FINISH within 20 seconds.";
    }

    bool MissingHook() => mouse == 0 || key == 0 || hooks.Any(h => h == 0);

    nint Mouse(int code, nint msg, nint data)
    {
        if (IsActiveCallback(code))
            ObserveMouse(msg, Marshal.PtrToStructure<MouseData>(data));
        return CallNextHookEx(mouse, code, msg, data);
    }

    void ObserveMouse(nint message, MouseData data)
    {
        if ((data.Flags & 3) != 0)
            injected = true;
        switch (message)
        {
            case WM_LBUTTONDOWN:
                ObservePress(data);
                break;
            case WM_LBUTTONUP when target != 0:
                ObserveRelease(data);
                break;
            case 0x200:
                ObserveMotion(data);
                break;
            default:
                CancelInput();
                break;
        }
    }

    void ObservePress(MouseData d)
    {
        nint w = GetAncestor(WindowFromPhysicalPoint(d.Point), GA_ROOT);
        conflict |= new[] { VK_SHIFT, VK_CONTROL, VK_MENU, VK_LWIN, VK_RWIN }.Any(k =>
            (GetAsyncKeyState(k) & 0x8000) != 0
        );
        if (w == Handle)
            return;
        if (DifferentTarget(w))
            conflict = true;
        if (target == 0)
            target = w;
        var state = Read(w);
        if (state is null)
        {
            Finish("snapshot-failed");
            return;
        }
        if (clicks.Count >= 2)
        {
            conflict = true;
            Finish("extra-click");
            return;
        }
        before ??= state;
        press = d.Point;
        downAt = clock.ElapsedMilliseconds;
        released = false;
        resultAt = 0;
        capturedClick = null;
        hit = ReadCaptionHit(w, d.Point, state);
        resize = hit is >= 10 and <= 18;
        clicks.Add(
            new(
                state,
                hit,
                d.Point,
                downAt,
                -1,
                w == target,
                (d.Flags & 3) != 0,
                conflict,
                false,
                ForegroundAtPress: GetForegroundWindow() == w
            )
        );
        current.Mouse(
            new(
                0,
                w,
                downAt,
                state,
                hit,
                d.Point,
                GetDoubleClickTime(),
                d.Flags,
                conflict,
                GetForegroundWindow() == w
            )
        );
    }

    bool DifferentTarget(nint window) => target != 0 && target != window;

    static int ReadCaptionHit(nint w, Point point, WindowState state)
    {
        int hit = WindowCaption.QueryRootHit(w, point);
        if (hit == 1)
        {
            nint child = WindowFromPhysicalPoint(point);
            GetWindowThreadProcessId(child, out uint childProcess);
            hit = WindowCaption.ResolveChildCaption(
                (hit, child == w ? 1 : WindowCaption.QueryRootHit(child, point)),
                (GetAncestor(child, GA_ROOT) == w, childProcess == state.Process)
            );
        }
        if (WindowCaption.Read(w, out var title) && GetWindowRect(w, out var rect))
            hit = WindowCaption.Hit(new(title, rect, point), hit);
        return hit;
    }

    void ObserveRelease(MouseData d)
    {
        release = d.Point;
        upAt = clock.ElapsedMilliseconds;
        released = true;
        (releaseMonitor, releaseWork) = Monitor(MonitorFromPoint(d.Point, 0));
        if (clicks.Count > 0)
            clicks[^1] = clicks[^1] with
            {
                Up = upAt,
                Dragged = moving,
                Conflict = conflict,
                Injected = injected,
            };
        current.MouseReleased(d.Point, releaseMonitor, releaseWork, d.Flags);
        if (ReleaseOutsidePress(d.Point))
            clicks[^1] = clicks[^1] with { FurthestPoint = d.Point };
    }

    bool ReleaseOutsidePress(Point point) =>
        clicks.Count > 0 && !moving && Distance(point, press) > 4;

    void ObserveMotion(MouseData d)
    {
        current.MouseMoved(d.Point, d.Flags);
        if (clicks.Count == 0 || released)
            return;
        var previous = clicks[^1];
        var furthest = previous.FurthestPoint ?? previous.Point;
        if (Distance(d.Point, previous.Point) > Distance(furthest, previous.Point))
            clicks[^1] = previous with { FurthestPoint = d.Point };
    }

    static long Distance(Point first, Point second) =>
        Math.Max(Math.Abs((long)first.X - second.X), Math.Abs((long)first.Y - second.Y));

    void CancelInput()
    {
        conflict = true;
        current.ClearInput();
    }

    nint Key(int code, nint msg, nint data)
    {
        if (IsActiveCallback(code) && IsKeyDown(msg))
            CancelInput();
        return CallNextHookEx(key, code, msg, data);
    }

    bool IsActiveCallback(int code) => code >= 0 && active;

    static bool IsKeyDown(nint message) => message is WM_KEYDOWN or WM_SYSKEYDOWN;

    void ObserveEvent(uint kind, nint w, int obj, int child)
    {
        if (!active)
            return;
        if (kind == EVENT_SYSTEM_FOREGROUND)
            ObserveForeground(w);
        if (!IsTargetEvent(w, obj, child))
            return;
        switch (kind)
        {
            case EVENT_OBJECT_DESTROY:
                conflict = true;
                Finish("target-destroyed");
                break;
            case EVENT_SYSTEM_MOVESIZESTART:
                moving = true;
                moveAge = clock.ElapsedMilliseconds - downAt;
                current.MoveStart(w, clock.ElapsedMilliseconds);
                break;
            case EVENT_SYSTEM_MOVESIZEEND:
                ObserveMoveEnd();
                break;
        }
    }

    void ObserveForeground(nint window)
    {
        current.ForegroundChanged(window);
        if (!ended && DifferentTarget(window))
            dragForegroundLost = true;
    }

    bool IsTargetEvent(nint window, int obj, int child) =>
        window == target && target != 0 && obj == 0 && child == 0;

    void ObserveMoveEnd()
    {
        ended = true;
        endAt = clock.ElapsedMilliseconds;
        endState = Read(target);
        endForeground = GetForegroundWindow();
        actualDrag = current.FinishMove(
            new(0, target, endAt, endState, endForeground, "2026-11-07")
        );
    }

    void Tick()
    {
        if (clock.ElapsedMilliseconds > 1200000)
        {
            Finish("session-timeout");
            Close();
            return;
        }
        if (ReadyToArm())
            Start();
        if (!active)
            return;
        if (CanSampleClick())
            SampleClick();
        if (clock.ElapsedMilliseconds - armAt > 20000)
        {
            Finish("timeout");
            return;
        }
        if (DragSettled())
            Finish("terminal");
        else if (ClickSettled())
            Finish("click-terminal");
    }

    bool ReadyToArm() => waiting && clock.ElapsedMilliseconds - armAt >= 5000;

    bool CanSampleClick() =>
        !moving && released && target != 0 && clicks.Count > 0 && resultAt == 0;

    void SampleClick()
    {
        var sampled = Read(target);
        if (sampled is null || sampled.Show == clicks[^1].Before.Show)
            return;
        resultAt = clock.ElapsedMilliseconds;
        actualClick =
            current.Complete(
                new(
                    0,
                    target,
                    resultAt,
                    clicks[^1].Before,
                    sampled,
                    GetForegroundWindow(),
                    "2026-11-07",
                    sampled.Monitor
                )
            ) as WindowCandidate;
        capturedClick = CompareClick(sampled, resultAt);
    }

    MouseShadowClicks.Comparison CompareClick(WindowState after, long? sampledAt = null) =>
        MouseShadowClicks.Compare(
            clicks
                .Select(p =>
                    p with
                    {
                        Conflict = p.Conflict || conflict,
                        Injected = p.Injected || injected,
                    }
                )
                .ToArray(),
            after,
            sampledAt ?? clock.ElapsedMilliseconds,
            GetDoubleClickTime(),
            GetSystemMetrics(36),
            GetSystemMetrics(37),
            GetForegroundWindow() == target
        );

    bool DragSettled() =>
        moving && ended && released && clock.ElapsedMilliseconds - Math.Max(endAt, upAt) >= 150;

    bool ClickSettled() =>
        !moving && released && clock.ElapsedMilliseconds - upAt > GetDoubleClickTime() + 150;

    protected override void WndProc(ref Message m)
    {
        if (active && m.Msg is 0x007E or 0x001A)
            CancelInput();
        base.WndProc(ref m);
    }

    void Finish(string stopReason)
    {
        if (!active)
        {
            waiting = false;
            dragForegroundLost = false;
            arm.Enabled = true;
            return;
        }
        var outcome = ClassifyTrial(Read(target));
        bool removed = RemoveHooks();
        WriteTrial(stopReason, outcome, removed);
        ResetTrial();
        status.Text = "FINISH — hooks removed: " + removed + ". Result saved. Select next case.";
        arm.Enabled = true;
    }

    sealed record Outcome(
        WindowState? After,
        object? Actual,
        MouseDetectionShadow.Result Shadow,
        MouseShadowClicks.Comparison? Click
    );

    Outcome ClassifyTrial(WindowState? after)
    {
        MouseDetectionShadow.Result unavailable = new([], "unavailable");
        if (before is null || after is null)
            return new(after, null, unavailable, null);
        if (moving)
        {
            bool stable = TerminalMatches(after);
            var terminal = endState ?? after;
            return new(terminal, actualDrag, ClassifyDrag(before, terminal, stable), null);
        }
        var comparison = capturedClick ?? CompareClick(after);
        return new(after, null, unavailable, WithCurrentClick(comparison));
    }

    bool TerminalMatches(WindowState after) =>
        endState is { } end
        && end.Process == after.Process
        && end.Show == after.Show
        && end.Monitor == after.Monitor;

    MouseDetectionShadow.Result ClassifyDrag(
        WindowState before,
        WindowState after,
        bool terminalStable
    )
    {
        var d = new MouseDetectionShadow.Drag(
            before,
            after,
            release,
            Physical: clicks.Count == 1,
            Target: SameDragTarget(),
            Stable: terminalStable && before.DisplayLayout == after.DisplayLayout,
            Cancelled: conflict || dragForegroundLost,
            Resize: resize,
            Injected: injected,
            Conflict: conflict,
            Released: released && upAt <= endAt,
            Terminal: ended,
            StartAge: moveAge,
            ReleaseMonitor: releaseMonitor,
            ReleaseWork: releaseWork,
            InputCaption: hit == HTCAPTION,
            CurrentMaximizeConfirmed: CurrentMaximizeConfirmed()
        );
        return MouseDetectionShadow.Evaluate(d);
    }

    bool SameDragTarget() =>
        endForeground == target && clicks.All(p => p.SameTarget && p.ForegroundAtPress);

    bool CurrentMaximizeConfirmed() =>
        actualDrag
            is WindowCandidate { operation: "maximize" }
                or CompoundMoveResult { Terminal: "maximized" };

    MouseShadowClicks.Comparison WithCurrentClick(MouseShadowClicks.Comparison comparison)
    {
        var operations = CurrentClickOperations();
        bool fallback = actualClick?.route == "mouse-state-fallback";
        return comparison with
        {
            Standard = fallback ? [] : operations,
            Fallback = fallback ? operations : [],
        };
    }

    string[] CurrentClickOperations() =>
        actualClick
            is {
                origin: "mouse",
                targetMatched: true,
                injected: false,
                conflicted: false,
                moving: false
            } click
            ? click.operation switch
            {
                "maximize" => ["W03"],
                "restore" or "minimize" => ["W04"],
                _ => [],
            }
            : [];

    bool RemoveHooks()
    {
        bool removed = true;
        active = false;
        if (mouse != 0)
            removed &= UnhookWindowsHookEx(mouse);
        if (key != 0)
            removed &= UnhookWindowsHookEx(key);
        foreach (var h in hooks)
            if (h != 0)
                removed &= UnhookWinEvent(h);
        hooks.Clear();
        mouse = key = 0;
        return removed;
    }

    void WriteTrial(string stopReason, Outcome outcome, bool removed)
    {
        var after = outcome.After;
        var row = new
        {
            kind = "trial",
            index = ++trial,
            app = appId,
            scenario = caseId,
            stop = stopReason,
            current = MouseDetectionShadow.CurrentOperations(outcome.Actual),
            shadow = outcome.Shadow.Operations,
            shadowReason = outcome.Shadow.Reason,
            clicks = outcome.Click,
            clickDiagnostic = ClickDiagnostic(),
            monitorChanged = MonitorChanged(before, after),
            beforeShape = ReadShape(before),
            afterShape = ReadShape(after),
            apiAvailable = ApiAvailable(after),
            finalForegroundTarget = GetForegroundWindow() == target,
            endForegroundTarget = endForeground == target,
            sameProcess = SameProcess(before, after),
            physicalRelease = released,
            moveStart = moving,
            moveEnd = ended,
            beforeState = StateName(before),
            afterState = StateName(after),
            currentReasons = currentReasons.ToArray(),
            hooksRemoved = removed,
            productChanged = false,
        };
        File.AppendAllText(output, JsonSerializer.Serialize(row) + Environment.NewLine);
    }

    object? ClickDiagnostic()
    {
        if (moving)
            return null;
        return new
        {
            count = ClickCount(),
            foregroundAtPress = clicks.Count > 0 && clicks[^1].ForegroundAtPress,
            candidatePresent = actualClick is not null,
            route = actualClick?.route ?? "none",
            origin = actualClick?.origin ?? "none",
            targetMatched = actualClick?.targetMatched ?? false,
            inputAge = ClickAge(),
            conflicted = conflict,
            injected = injected,
        };
    }

    string ClickCount() =>
        clicks.Count switch
        {
            0 => "none",
            1 => "single",
            _ => "double",
        };

    string ClickAge() =>
        actualClick?.inputAgeMs switch
        {
            null or < 0 => "unknown",
            <= 500 => "within-500ms",
            <= 1000 => "501-1000ms",
            _ => "expired",
        };

    bool ApiAvailable(WindowState? after) => !apiFailed && before is not null && after is not null;

    static bool MonitorChanged(WindowState? before, WindowState? after) =>
        before?.Monitor is not null
        && after?.Monitor is not null
        && before.Monitor != after.Monitor;

    static bool SameProcess(WindowState? before, WindowState? after) =>
        before is not null && after is not null && before.Process == after.Process;

    static string StateName(WindowState? state) =>
        state is null ? "unknown" : CandidateTracker.State(state.Show);

    static string? ReadShape(WindowState? state) =>
        state is null ? null : PlacementGeometry.Shape(state);

    void ResetTrial()
    {
        target = 0;
        before = endState = null;
        actualDrag = null;
        actualClick = null;
        capturedClick = null;
        endForeground = 0;
        clicks.Clear();
    }

    [STAThread]
    static void Main(string[] args)
    {
        if (args.Length != 2 || args[0] != "--observe-consented")
            throw new ArgumentException(
                "Use --observe-consented output.jsonl after explicit consent"
            );
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.Run(new ShadowPanel(Path.GetFullPath(args[1])));
    }
}
