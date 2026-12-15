using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using ShortcutExpert.Detection;
using static NativeMethods;
using Point = NativeMethods.Point;

// Uses the existing message-thread hooks. No window identity or raw input crosses the protocol.
internal sealed class WindowSwitchObserver(
    WindowSwitchDetector detector,
    Func<long> now,
    Action<WindowDiagnosticReason>? diagnostic = null,
    Func<bool>? closeInput = null
) : IDisposable
{
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 50 };
    private WindowSwitchPolicy policy => detector.Policy;
    private int generation;
    private uint inputTick;
    private uint shellProcess;
    private Point? mouseDown;
    internal bool MousePending => mouseDown is not null && policy.Pending;
    internal bool CaptionPressReady { get; private set; }

    // Query only defined key/button codes, not reserved virtual values with undefined state.
    private static readonly int[] neutralKeys = Enum.GetValues<System.Windows.Forms.Keys>()
        .Select(k => (int)k)
        .Where(k => k is >= 1 and <= 254)
        .Distinct()
        .ToArray();

    internal void Start(int epoch)
    {
        Stop();
        generation = epoch;
        detector.Start(epoch);
        Neutral();
        timer.Tick += Tick;
        timer.Start();
    }

    internal void Stop()
    {
        timer.Stop();
        timer.Tick -= Tick;
        generation = 0;
        shellProcess = 0;
        detector.Stop();
        mouseDown = null;
        CaptionPressReady = false;
    }

    internal void Cancel()
    {
        detector.Cancel();
        mouseDown = null;
    }

    private void Neutral() =>
        detector.Dispatch(
            new SwitchNeutralEvent(
                generation,
                now(),
                WindowSwitchPolicy.KeysReleased(neutralKeys, k => GetAsyncKeyState(k) >= 0)
            )
        );

    private readonly record struct WindowRead(
        nint Window,
        Action<WindowDiagnosticReason>? Note,
        bool RequireCaption
    )
    {
        internal SwitchWindow? Reject(WindowDiagnosticReason reason)
        {
            Note?.Invoke(reason);
            return null;
        }
    }

    private static readonly HashSet<string> rejectedClasses = new(StringComparer.Ordinal)
    {
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "Progman",
        "WorkerW",
        "XamlExplorerHostIslandWindow",
        "MultitaskingViewFrame",
    };

    internal static SwitchWindow? Read(
        nint window,
        Action<WindowDiagnosticReason>? note = null,
        bool requireCaption = true
    ) => ReadWindow(new(window, note, requireCaption));

    private static SwitchWindow? ReadWindow(WindowRead read)
    {
        if (!IsCandidateWindow(read))
            return read.Reject(WindowDiagnosticReason.W01ReadWindowRejected);
        if (!IsCandidateClass(read))
            return read.Reject(WindowDiagnosticReason.W01ReadClassRejected);
        if (!HasCandidateStyle(read))
            return read.Reject(WindowDiagnosticReason.W01ReadStyleRejected);
        uint thread = GetWindowThreadProcessId(read.Window, out uint pid);
        if (thread == 0 || !IsCandidateProcess(pid))
            return read.Reject(WindowDiagnosticReason.W01ReadProcessRejected);
        return ReadProcessWindow(read, pid);
    }

    private static bool IsCandidateWindow(WindowRead read)
    {
        nint window = read.Window;
        if (window == 0 || IsDesktopSurface(read))
            return false;
        if (GetAncestor(window, GA_ROOT) != window || GetWindow(window, 4) != 0)
            return false;
        return IsWindowVisible(window) && !IsIconic(window);
    }

    private static bool IsDesktopSurface(WindowRead read) =>
        read.Window == GetDesktopWindow() || read.Window == GetShellWindow();

    private static bool IsCandidateClass(WindowRead read)
    {
        var cls = new StringBuilder(256);
        return GetClassNameW(read.Window, cls, cls.Capacity) != 0
            && !rejectedClasses.Contains(cls.ToString());
    }

    private static bool HasCandidateStyle(WindowRead read)
    {
        bool? cloaked =
            DwmGetWindowAttribute(read.Window, DWMWA_CLOAKED, out int cloak, sizeof(int)) == 0
                ? cloak != 0
                : null;
        return WindowSwitchPolicy.AllowsStyle(
            ReadStyle(read, GWL_STYLE),
            ReadStyle(read, -20),
            cloaked,
            read.RequireCaption
        );
    }

    private static long? ReadStyle(WindowRead read, int index)
    {
        nint value = GetWindowStyleChecked(read.Window, index);
        return value == 0 && Marshal.GetLastPInvokeError() != 0 ? null : value.ToInt64();
    }

    private static bool IsCandidateProcess(uint pid) =>
        pid != 0 && pid != Environment.ProcessId && Observer.OrdinaryProcess(pid);

    private static SwitchWindow? ReadProcessWindow(WindowRead read, uint pid)
    {
        try
        {
            using var process = Process.GetProcessById((int)pid);
            // Edge can expose tabs to Alt+Tab; HWND alone does not prove a window-level switch.
            read.Note?.Invoke(WindowDiagnosticReason.W01ReadAccepted);
            return new(
                read.Window,
                pid,
                !process.ProcessName.Equals("msedge", StringComparison.OrdinalIgnoreCase)
            );
        }
        catch
        {
            return read.Reject(WindowDiagnosticReason.W01ReadFailed);
        }
    }

    private readonly record struct PendingInput(bool WasPending, uint Tick);

    private void Capture(PendingInput input)
    {
        if (!input.WasPending && policy.Pending)
        {
            inputTick = input.Tick;
            GetWindowThreadProcessId(GetShellWindow(), out shellProcess);
        }
    }

    internal void Key(RawKeyEvent input)
    {
        if (generation == 0)
            return;
        var stamp = new PendingInput(policy.Pending, input.InputTime);
        detector.Dispatch(
            new SwitchKeyEvent(
                generation,
                now(),
                input.Key,
                input.Down,
                (input.Flags & (LLKHF_INJECTED | LLKHF_LOWER_IL_INJECTED)) != 0,
                input.Key is 0x12 or 0xa4 or 0xa5 ? Read(GetForegroundWindow(), diagnostic) : null
            )
            {
                AltContext = (input.Flags & LLKHF_ALTDOWN) != 0,
            }
        );
        Capture(stamp);
    }

    internal void Mouse(RawMouseEvent input)
    {
        if (generation == 0)
            return;
        if (input.Message == WM_LBUTTONDOWN)
            CaptionPressReady = policy.CanStartMouse;
        if (input.Message == 0x200 && input.Flags == 0)
        {
            CheckDragThreshold(input);
            return;
        }
        var stamp = new PendingInput(policy.Pending, input.InputTime);
        DispatchMouse(input);
        Capture(stamp);
        TrackClick(input);
    }

    private void CheckDragThreshold(RawMouseEvent input)
    {
        if (!policy.Pending || mouseDown is not { } start)
            return;
        if (ReadDragThreshold().Exceeded(start, input.Point))
            Cancel();
    }

    internal static MouseDragThreshold ReadDragThreshold() =>
        new(Math.Max(1, GetSystemMetrics(68) / 2), Math.Max(1, GetSystemMetrics(69) / 2));

    private void DispatchMouse(RawMouseEvent input)
    {
        detector.Dispatch(
            new SwitchMouseEvent(
                generation,
                now(),
                input.Message,
                input.Message is 0x201 or 0x202
                    ? Read(GetAncestor(WindowFromPhysicalPoint(input.Point), GA_ROOT), diagnostic)
                    : null,
                input.Message == 0x201 ? Read(GetForegroundWindow(), diagnostic) : null,
                (input.Flags & (LLMHF_INJECTED | LLMHF_LOWER_IL_INJECTED)) != 0,
                new[] { VK_SHIFT, VK_CONTROL, VK_MENU, VK_LWIN, VK_RWIN }.Any(k =>
                    GetAsyncKeyState(k) < 0
                )
            )
        );
    }

    private void TrackClick(RawMouseEvent input)
    {
        if (input.Message == 0x201)
            mouseDown = policy.Pending ? input.Point : null;
        else if (input.Message == 0x202)
            mouseDown = null;
    }

    internal void Foreground(nint window, uint eventTime)
    {
        if (closeInput?.Invoke() == true)
        {
            Cancel();
            return;
        }
        if (generation == 0 || !policy.Pending)
            return;

        nint current = GetForegroundWindow();
        long at = now();
        detector.Dispatch(
            new SwitchForegroundEvent(
                generation,
                at,
                window,
                current,
                window == current ? Read(current, diagnostic) : null,
                inputTick,
                eventTime,
                window == current && KnownSwitcher(current),
                window == current && KnownSwitcher(current, staging: true)
            )
        );
    }

    private bool KnownSwitcher(nint window, bool staging = false)
    {
        if (window == 0 || GetAncestor(window, GA_ROOT) != window)
            return false;
        var cls = new StringBuilder(256);
        if (GetClassNameW(window, cls, cls.Capacity) == 0)
            return false;
        GetWindowThreadProcessId(window, out uint pid);
        GetWindowThreadProcessId(GetShellWindow(), out uint shellPid);
        if (!WindowSwitchPolicy.ShellHostUnchanged(shellProcess, shellPid))
        {
            diagnostic?.Invoke(WindowDiagnosticReason.W01ShellHostChanged);
            return false;
        }
        var surface = new SwitchShellWindow(cls.ToString(), pid, shellPid);
        bool known = staging
            ? surface.IsStaging || ReadVisibility(window, surface).IsHiddenSwitcher
            : ReadVisibility(window, surface).IsVisibleSwitcher;
        if (!known)
            diagnostic?.Invoke(WindowDiagnosticReason.W01SwitcherUnknownType);
        return known;
    }

    private static SwitchShellWindow ReadVisibility(nint window, SwitchShellWindow surface) =>
        surface with
        {
            Visible = IsWindowVisible(window),
        };

    private void Tick(object? sender, EventArgs args)
    {
        if (generation == 0)
            return;
        try
        {
            Neutral();
            PollForeground();
        }
        catch
        {
            detector.Cancel();
        }
    }

    private void PollForeground()
    {
        var current = policy.Pending ? Read(GetForegroundWindow()) : null;
        if (current is not null && !VerifyPoll(current))
            return;
        detector.Dispatch(
            new SwitchPollEvent(
                generation,
                now(),
                current,
                current is null ? null : DisplayContext.Monitor(current.Handle)
            )
        );
    }

    private bool VerifyPoll(SwitchWindow source)
    {
        nint window = GetForegroundWindow();
        // GetForegroundWindow can be null during deactivation. Unlike an
        // unknown HWND, this requires a subsequent same-Shell transition.
        if (window == 0)
        {
            uint tick = unchecked((uint)Environment.TickCount);
            detector.Dispatch(new SwitchPollEvent(generation, now(), null, null, source, tick));
            return false;
        }
        var next = Read(window);
        if (next == source)
            return true;
        // A timer sample can straddle the source -> Shell transition. Treat
        // that sample as inconclusive, never as evidence of the destination.
        bool handoff =
            next is null
            && window != source.Handle
            && policy.AllowsHandoff(
                source,
                KnownSwitcher(window, staging: true) || KnownSwitcher(window)
            )
            && GetForegroundWindow() == window;
        if (!handoff)
            detector.Cancel();
        return false;
    }

    public void Dispose()
    {
        Stop();
        timer.Dispose();
    }
}
