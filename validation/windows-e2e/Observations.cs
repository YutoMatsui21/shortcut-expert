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

    internal Observations(ShellFixture? cold = null, uint? observedProcess = null)
    {
        this.cold = cold;
        onMouse = ObserveMouse;
        onKey = ObserveKey;
        onEvent = (_, kind, hwnd, obj, child, _, time) =>
        {
            if (input == null && observedProcess.HasValue && kind == 3)
            {
                GetWindowThreadProcessId(hwnd, out var owner);
                anchorForeground |= owner == Environment.ProcessId;
                browserForeground |= owner == observedProcess;
            }
            if (obj == 0 && child == 0)
                ObserveWindow(kind, hwnd, time);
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

    internal bool Active => events.All(hook => hook != 0);
    internal string? Interruption => input?.Interruption;
    internal bool HoldingLeft => input?.HoldingLeft == true;
    internal bool InputComplete => input?.Complete == true;

    internal void StopNewPresses() => input?.StopNewPresses();

    internal void StopInput() => input?.Stop();

    internal bool RecoverRelease() => input?.RecoverRelease() != false;

    internal bool DismissalAdmitted(nint window) => input?.AdmittedDismissal == window;

    internal void ConfirmSwitchSelection(SwitchSelection selected, long deadline)
    {
        if (input is not null)
            input.SelectedFixture = (selected, deadline);
    }

    internal void RecoverSwitcher(nint switcher)
    {
        if (input is null)
            return;
        input.DismissingSwitcher = switcher;
        input.RecoveringAlt = true;
    }

    internal bool Begin(nint target, nint switchTarget, FixtureGesture gesture)
    {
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
        sourceMinimize = departure = null;
        switchedBeforeMinimize = foregroundConfirmed = false;
        locations = closes = switches = recipientLocations = minimizes = 0;
        completedKeys = 0;
        input = new(target, gesture);
        return mouse != 0 && keys != 0;
    }

    internal bool Continue(OverlayKeys.Next next)
    {
        if (
            input?.Complete != true
            || Interruption != null
            || !Neutral()
            || GetForegroundWindow() != next.Host
        )
            return false;
        completedKeys += input.KeyCount;
        input = new(next.Host, next.Gesture);
        return true;
    }

    internal void StopMonitoring()
    {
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
            locations,
            recipientLocations,
            minimizes,
            closes,
            switches,
            launched = launched != 0
                && launched == GetForegroundWindow()
                && cold?.Owns(launched) == true
                && IsWindowVisible(launched)
                && !Cloaked(launched),
            switchedBeforeMinimize,
            anchorForeground,
            browserForeground,
            foregroundConfirmed,
            minimizedByDeadline,
            repressedAfterRestore = input?.RepressedAfterRestore == true,
            minimizeFollowedPress = sourceMinimize is { } start
                && input?.DownRepressedAt is { } press
                && unchecked((int)(start - press)) > 0,
            matchingDeparture = sourceMinimize != null && departure == sourceMinimize,
        };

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

    private void ObserveWindow(uint kind, nint hwnd, uint time)
    {
        if (input is null || unchecked((int)time - started) < 0)
            return;
        if (cold != null && kind == 3 && InputPreceded(time) && cold.Owns(hwnd))
        {
            launched = hwnd;
            ObserveRecipientSwitch(time);
            return;
        }
        if (hwnd == alternate)
            ObserveRecipient(kind, time);
        if (hwnd != window)
            return;
        if (kind == 0x16)
        {
            minimizes = Math.Min(100, minimizes + 1);
            sourceMinimize ??= time;
        }
        if (kind == 0x800b)
            ObserveLocation();
        if (kind is 0x8001 or 0x8003)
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

    private void ObserveRecipient(uint kind, uint time)
    {
        if (
            input?.AcceptedPressAt is > 0 and var pressed
            && unchecked((uint)Environment.TickCount - pressed) <= 500
            && IsIconic(alternate)
        )
            minimizedByDeadline = true;
        switch (kind)
        {
            case 3:
                ObserveRecipientSwitch(time);
                break;
            case 0x800b:
                recipientLocations = Math.Min(100, recipientLocations + 1);
                break;
            case 0x16:
                minimizes = Math.Min(100, minimizes + 1);
                minimizedAt = time;
                break;
        }
    }

    private void ObserveRecipientSwitch(uint time)
    {
        departure ??= time;
        if (
            alternate != 0
            && input?.AcceptedPressAt is > 0 and var press
            && unchecked(time - press) <= 500
            && GetForegroundWindow() == alternate
        )
            foregroundConfirmed = true;
        if (minimizedAt == 0 && InputPreceded(time))
            switchedBeforeMinimize = true;
        switches = Math.Min(100, switches + 1);
    }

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
