using System.Runtime.InteropServices;
using static E2EWin32;

internal sealed class Observations : IDisposable
{
    private readonly Hook onMouse,
        onKey;
    private readonly WinEvent onEvent;
    private readonly nint[] events;
    private nint mouse,
        keys,
        window,
        alternate;
    private int started,
        locations,
        recipientLocations,
        minimizes,
        closes,
        switches;
    private FixtureInput? input;
    private int completedKeys;
    private nint startingMonitor;
    private bool crossedMonitor;
    private uint minimizedAt;
    private bool anchorForeground,
        browserForeground;
    private bool minimizedByDeadline;
    private uint? sourceMinimize;
    private uint? departure;
    private bool switchedBeforeMinimize,
        foregroundConfirmed;

    private readonly ShellFixture? cold;
    private nint launched;

    private readonly record struct WindowChange(uint Kind, nint Window, uint At);

    internal Observations(ShellFixture? cold = null, uint? observedProcess = null)
    {
        this.cold = cold;
        onMouse = ObserveMouse;
        onKey = ObserveKey;
        onEvent = (_, kind, hwnd, obj, child, _, time) =>
        {
            if (kind == 3 && observedProcess is { } browser)
                ObserveBrowserPreparation(hwnd, browser);
            if (obj == 0 && child == 0)
                ObserveWindow(new(kind, hwnd, time));
        };
        uint process = observedProcess ?? (uint)Environment.ProcessId;
        events =
        [
            SetWinEventHook(0x800b, 0x800b, 0, onEvent, process, 0, 0),
            SetWinEventHook(0x8001, 0x8003, 0, onEvent, process, 0, 0),
            // Keep foreground and minimize events in one out-of-context notification queue.
            SetWinEventHook(3, 0x16, 0, onEvent, observedProcess.HasValue ? 0 : process, 0, 0),
        ];
        if (cold != null)
            events = [.. events, SetWinEventHook(3, 3, 0, onEvent, 0, 0, 0)];
    }

    private void ObserveBrowserPreparation(nint hwnd, uint browser)
    {
        if (input != null && idleSince == null)
            return;
        GetWindowThreadProcessId(hwnd, out var owner);
        anchorForeground |= owner == Environment.ProcessId;
        browserForeground |= owner == browser;
    }

    internal bool Active => events.All(hook => hook != 0);
    private uint? idleSince;
    internal string? Interruption => input?.Interruption ?? IdleProblem();

    private string? IdleProblem() =>
        idleSince is { } tick && LastInputTick() != tick ? "input-between-trials" : null;

    internal bool WatchIdle(uint since)
    {
        if (!Begin(0, 0, new("", [])))
            return false;
        StopInput();
        idleSince = since;
        return Interruption == null;
    }

    internal bool OwnsAlt => input?.OwnsAlt == true;
    internal bool WaitedForSwitcher { get; set; }
    internal bool HasSwitchedWithTab => input?.TabCount > 0;
    internal bool HoldingLeft => input?.HoldingLeft == true;
    internal bool RejectedClickOnly => input?.RejectedClickOnly == true;
    internal bool InputComplete => input?.Complete == true;

    internal void StopNewPresses() => input?.StopNewPresses();

    internal void StopInput() => input?.Stop();

    internal bool RecoverRelease() => input?.RecoverRelease() != false;

    internal bool DismissalAdmitted(nint window) => input?.AdmittedDismissal == window;

    internal void ConfirmSwitchSelection(SwitchSelection selected, long deadline)
    {
        if (input is not null)
            input.ConfirmSwitchSelection(selected, deadline);
    }

    internal bool RecoverOnSource() => input?.RecoverOnSource() == true;

    internal void RecoverSwitcher(nint switcher)
    {
        if (input is null)
            return;
        input.DismissingSwitcher = switcher;
        input.RecoveringAlt = true;
    }

    internal bool Begin(nint target, nint switchTarget, FixtureGesture gesture)
    {
        if (Interruption != null)
            return false;
        // Install after the product arms, so the verifier sees the chain before the product.
        StopMonitoring();
        nint module = GetModuleHandleW(null);
        mouse = SetWindowsHookExW(14, onMouse, module, 0);
        keys = SetWindowsHookExW(13, onKey, module, 0);
        window = target;
        alternate = switchTarget;
        started = Environment.TickCount;
        startingMonitor = gesture.Drag ? MonitorFromWindow(window, 0) : 0;
        crossedMonitor = false;
        minimizedAt = 0;
        minimizedByDeadline = false;
        launched = 0;
        sourceMinimize = departure = null;
        switchedBeforeMinimize = foregroundConfirmed = false;
        locations = closes = switches = recipientLocations = minimizes = 0;
        WaitedForSwitcher = false;
        completedKeys = 0;
        input = new(target, gesture);
        return mouse != 0 && keys != 0;
    }

    internal bool Continue(OverlayKeys.Next next)
    {
        if (input?.Complete != true || Interruption != null)
            return false;
        if (!Neutral() || GetForegroundWindow() != next.Host)
            return false;
        completedKeys += input.KeyCount;
        input = new(next.Host, next.Gesture);
        return true;
    }

    internal void StopMonitoring()
    {
        idleSince = null;
        input = null;
        if (mouse != 0)
            UnhookWindowsHookEx(mouse);
        if (keys != 0)
            UnhookWindowsHookEx(keys);
        mouse = keys = 0;
    }

    internal object Report() =>
        new
        {
            mouseCount = input?.MouseCount ?? 0,
            keyCount = completedKeys + (input?.KeyCount ?? 0),
            dragEndpointReached = input?.DragEndpointReached == true,
            crossedMonitor,
            switcher = input?.Switcher,
            waitedForSwitcher = WaitedForSwitcher,
            tabCount = input?.TabCount ?? 0,
            locations,
            recipientLocations,
            minimizes,
            closes,
            switches,
            launched = LaunchConfirmed(),
            switchedBeforeMinimize,
            anchorForeground,
            browserForeground,
            foregroundConfirmed,
            minimizedByDeadline,
            repressedAfterRestore = input?.RepressedAfterRestore == true,
            minimizeFollowedPress = MinimizeFollowedPress(),
            samePressTick = sourceMinimize != null && sourceMinimize == input?.DownRepressedAt,
            matchingDeparture = sourceMinimize != null && departure == sourceMinimize,
        };

    private bool LaunchConfirmed() =>
        launched != 0
        && launched == GetForegroundWindow()
        && cold?.Owns(launched) == true
        && IsWindowVisible(launched)
        && !Cloaked(launched);

    private bool MinimizeFollowedPress() =>
        sourceMinimize is { } start
        && input?.DownRepressedAt is { } press
        && unchecked((int)(start - press)) > 0;

    private nint ObserveMouse(int code, nint message, nint data)
    {
        if (
            code >= 0
            && input?.BlockMouse((MouseMessage)message, Marshal.PtrToStructure<MouseData>(data))
                == true
        )
            return 1;
        return CallNextHookEx(0, code, message, data);
    }

    private nint ObserveKey(int code, nint message, nint data)
    {
        if (code >= 0 && input?.BlockKey(Marshal.PtrToStructure<KeyData>(data)) == true)
            return 1;
        return CallNextHookEx(0, code, message, data);
    }

    private void ObserveWindow(WindowChange change)
    {
        if (input is null || unchecked((int)change.At - started) < 0)
            return;
        if (change.Window == 0)
            return;
        if (IsColdLaunch(change))
        {
            launched = change.Window;
            ObserveRecipientSwitch(change.At);
            return;
        }
        if (change.Window == alternate)
            ObserveRecipient(change);
        if (change.Window == window)
            ObserveSource(change);
    }

    private bool IsColdLaunch(WindowChange change) =>
        cold != null && change.Kind == 3 && InputPreceded(change.At) && cold.Owns(change.Window);

    private void ObserveSource(WindowChange change)
    {
        if (change.Kind == 0x16)
        {
            minimizes = Math.Min(100, minimizes + 1);
            sourceMinimize ??= change.At;
        }
        if (change.Kind == 0x800b)
            ObserveLocation();
        if (change.Kind is 0x8001 or 0x8003)
            closes = Math.Min(100, closes + 1);
    }

    private void ObserveLocation()
    {
        locations = Math.Min(100, locations + 1);
        if (startingMonitor == 0 || crossedMonitor)
            return;
        nint monitor = MonitorFromWindow(window, 0);
        crossedMonitor = monitor != 0 && monitor != startingMonitor;
    }

    private void ObserveRecipient(WindowChange change)
    {
        if (WithinClickDeadline((uint)Environment.TickCount) && IsIconic(alternate))
            minimizedByDeadline = true;
        switch (change.Kind)
        {
            case 3:
                ObserveRecipientSwitch(change.At);
                break;
            case 0x800b:
                recipientLocations = Math.Min(100, recipientLocations + 1);
                break;
            case 0x16:
                minimizes = Math.Min(100, minimizes + 1);
                minimizedAt = change.At;
                break;
        }
    }

    private void ObserveRecipientSwitch(uint time)
    {
        departure ??= time;
        if (WithinClickDeadline(time) && GetForegroundWindow() == alternate)
            foregroundConfirmed = true;
        if (minimizedAt == 0 && InputPreceded(time))
            switchedBeforeMinimize = true;
        switches = Math.Min(100, switches + 1);
    }

    private bool WithinClickDeadline(uint time) =>
        alternate != 0
        && input?.AcceptedPressAt is > 0 and var press
        && unchecked(time - press) <= 500;

    private bool InputPreceded(uint time) =>
        input?.AcceptedPressAt is > 0 and var press && unchecked((int)(time - press)) >= 0;

    public void Dispose()
    {
        StopMonitoring();
        foreach (nint hook in events)
            if (hook != 0)
                UnhookWinEvent(hook);
    }
}
