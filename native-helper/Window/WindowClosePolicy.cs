using static NativeMethods;

// Identity and native ticks live only for the bounded input transaction; never serialized.
internal sealed record CloseWindow(nint Handle, uint Process, uint Thread, MonitorBounds? Monitor);

internal sealed record CloseCompletion(string Origin, long Age, MonitorBounds? Monitor);

internal enum CloseReason
{
    MouseDown,
    MouseUp,
    KeyF4,
    TargetEligible,
    TargetAbsent,
    TargetStyle,
    TargetCloaked,
    TargetClass,
    TargetProcess,
    CloseRectangle,
    NotReady,
    PendingMouse,
    PendingKey,
    ReleasedMouse,
    ForegroundCancel,
    PollCancel,
    DestroyTarget,
    DestroyAlive,
    DestroyThread,
    DestroyTick,
    DestroyAge,
    DestroyUnreleased,
    HideObserved,
    RecreatedCancel,
    ForegroundDeparture,
    Completed,
    Exception,
    GeometryValid,
    GeometryFallback,
    GeometryInvalid,
    GeometryDisabled,
    GeometryOutside,
    GeometryReadFailed,
    RootHitConfirmed,
    RootHitRejected,
}

internal sealed class WindowClosePolicy
{
    private readonly HashSet<uint> held = new();
    private bool ready,
        released,
        destroying;
    private CloseRoute route;
    private CloseWindow? target;
    private Timestamp started;
    internal CloseWindow? Target => target;
    internal bool Ready => ready;
    internal bool DestroyPending => destroying;
    internal long? ReleasedAt { get; private set; }

    private enum CloseRoute
    {
        Key,
        Mouse,
    }

    internal void Neutral()
    {
        if (target is null)
        {
            ready = true;
            held.Clear();
        }
    }

    internal void Cancel()
    {
        target = null;
        ready = false;
        released = destroying = false;
        ReleasedAt = null;
    }

    private void Begin(CloseWindow window, CloseRoute source, Timestamp time)
    {
        target = window;
        route = source;
        released = source == CloseRoute.Key;
        ReleasedAt = released ? time.At : null;
        started = time;
    }

    internal readonly record struct Timestamp(uint Tick, long At);

    internal readonly record struct KeyInput(uint Key, CloseWindow? Foreground, Timestamp Time)
    {
        internal bool Down { get; init; }
        internal bool Injected { get; init; }
        internal bool Repeat { get; init; }
        internal bool IsAlt => Key is VK_MENU or VK_LMENU or VK_RMENU;
        internal bool IsF4 => Key == VK_F4;
    }

    internal readonly record struct ClickTarget(CloseWindow? Window, bool Button, bool Foreground)
    {
        internal bool OnCloseButton => Window is not null && Button && Foreground;
    }

    internal readonly record struct MouseInput(nint Message, ClickTarget Hit, Timestamp Time)
    {
        internal bool Injected { get; init; }
        internal bool Modifiers { get; init; }
        internal bool IsPhysicalMove => Message == 0x200 && !Injected;
    }

    internal readonly record struct DestroyEvent(
        nint Window,
        uint Thread,
        bool WindowExists,
        Timestamp Time
    );

    internal readonly record struct Presence(bool Exists, bool SameIdentity, long At)
    {
        internal bool Replaced => Exists && !SameIdentity;
    }

    internal void Key(KeyInput input)
    {
        input = TrackKey(input);
        if (!AcceptsKey(input))
        {
            Cancel();
            return;
        }
        if (ContinuesKeyInput(input))
            return;
        if (CanStartKey(input))
            Begin(input.Foreground!, CloseRoute.Key, input.Time);
        else
            Cancel();
    }

    private KeyInput TrackKey(KeyInput input)
    {
        if (input.Down)
            return input with { Repeat = !held.Add(input.Key) };
        held.Remove(input.Key);
        return input with { Repeat = false };
    }

    private bool AcceptsKey(KeyInput input) => ready && !input.Injected;

    private bool ContinuesKeyInput(KeyInput input) =>
        (target is not null && route == CloseRoute.Key)
            ? PreservesPendingChord(input)
            : StartsAltChord(input);

    private static bool PreservesPendingChord(KeyInput input)
    {
        if (!input.Down)
            return input.IsAlt || input.IsF4;
        return input.Repeat && input.IsF4;
    }

    private bool StartsAltChord(KeyInput input) =>
        target is null && input is { IsAlt: true, Down: true } && held.Count == 1;

    private bool CanStartKey(KeyInput input) =>
        input is { IsF4: true, Down: true, Foreground: not null, Repeat: false }
        && target is null
        && HasAltF4Chord();

    private bool HasAltF4Chord() =>
        held.Count == 2 && held.Any(key => key is VK_MENU or VK_LMENU or VK_RMENU);

    internal void Mouse(MouseInput input)
    {
        if (input.IsPhysicalMove)
            return;
        if (!AcceptsMouse(input))
        {
            Cancel();
            return;
        }
        if (CanStartMouse(input))
            Begin(input.Hit.Window!, CloseRoute.Mouse, input.Time);
        else if (CanReleaseMouse(input))
        {
            released = true;
            ReleasedAt = input.Time.At;
        }
        else
            Cancel();
    }

    private bool AcceptsMouse(MouseInput input) =>
        ready && input is { Injected: false, Modifiers: false } && held.Count == 0;

    private bool CanStartMouse(MouseInput input) =>
        target is null && input is { Message: WM_LBUTTONDOWN, Hit.OnCloseButton: true };

    private bool CanReleaseMouse(MouseInput input) =>
        IsAwaitingMouseRelease
        && input is { Message: WM_LBUTTONUP, Hit.OnCloseButton: true }
        && input.Hit.Window == target
        && InTime(input.Time.At);

    private bool IsAwaitingMouseRelease =>
        target is not null && route == CloseRoute.Mouse && !released;

    private bool InTime(long at) => at - started.At is >= 0 and <= 1000;

    internal void Poll(Presence presence)
    {
        if (target is null)
            return;
        if (presence.Replaced || !InTime(presence.At))
            Cancel();
    }

    internal void Foreground(nint window, bool ownedDialog, bool targetEnabled)
    {
        // A normal close can activate B before A's DESTROY. Only a verified modal/disabled
        // target cancels here; independent input, hide, identity change and deadline still cancel.
        if (target is null || window == target.Handle)
            return;
        if (ownedDialog || !targetEnabled)
            Cancel();
    }

    internal void Lifecycle(uint kind, nint window, uint tick)
    {
        if (target?.Handle != window)
            return;
        // HIDE also precedes a normal close in observed Windows callbacks. It cannot
        // prove either cancellation or closure. Hide-only expires without any completion.
        if (kind == EVENT_OBJECT_CREATE && unchecked((int)(tick - started.Tick)) >= 0)
            Cancel();
    }

    private bool ValidDestroyTick(DestroyEvent notice) =>
        unchecked((int)(notice.Time.Tick - started.Tick)) is >= 0 and <= 1000;

    internal CloseCompletion? Destroy(DestroyEvent notice, Action<CloseReason>? diagnostic = null)
    {
        if (target?.Handle != notice.Window)
            return null;
        ReportDestroy(notice, diagnostic);
        if (!ConfirmedDestroy(notice))
        {
            Cancel();
            return null;
        }
        destroying = true;
        return ConfirmGone(new(notice.WindowExists, true, notice.Time.At));
    }

    private bool ConfirmedDestroy(DestroyEvent notice) =>
        released
        && notice.Thread == target!.Thread
        && ValidDestroyTick(notice)
        && InTime(notice.Time.At);

    private void ReportDestroy(DestroyEvent notice, Action<CloseReason>? diagnostic)
    {
        diagnostic?.Invoke(CloseReason.DestroyTarget);
        if (notice.WindowExists)
            diagnostic?.Invoke(CloseReason.DestroyAlive);
        if (notice.Thread != target!.Thread)
            diagnostic?.Invoke(CloseReason.DestroyThread);
        if (!ValidDestroyTick(notice))
            diagnostic?.Invoke(CloseReason.DestroyTick);
        if (!InTime(notice.Time.At))
            diagnostic?.Invoke(CloseReason.DestroyAge);
        if (!released)
            diagnostic?.Invoke(CloseReason.DestroyUnreleased);
    }

    internal CloseCompletion? ConfirmGone(Presence presence)
    {
        if (target is null || !destroying)
            return null;
        if (!InTime(presence.At) || presence.Replaced)
        {
            Cancel();
            return null;
        }
        if (presence.Exists)
            return null;
        var before = target;
        Cancel();
        return new(
            route == CloseRoute.Mouse ? "mouse" : "key",
            presence.At - started.At,
            before.Monitor
        );
    }
}
