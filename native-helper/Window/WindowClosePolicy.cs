using ShortcutExpert.Detection;
using static NativeMethods;
using Point = NativeMethods.Point;

// Identity and native ticks live only for the bounded input transaction; never serialized.
internal sealed record CloseWindow(nint Handle, uint Process, uint Thread, MonitorBounds? Monitor);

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
    AccessibilityClose,
    ReleaseHitUnavailable,
    ReleasePressEvidenceRejected,
}

internal sealed class WindowClosePolicy
{
    internal sealed record CloseCompletion(string Origin, long Age, MonitorBounds? Monitor)
    {
        internal bool Accessibility { get; init; }
        internal bool Hidden { get; init; }
        internal int EvidenceAge { get; init; }
        internal bool AwaitingDisappearance { get; init; }
    }

    internal const int MouseReleaseDeadlineMs = 1000;
    private const int CloseDeadlineMs = 15_000;
    private const int CallbackGraceMs = 1000;
    private const int DeliveryDeadlineMs = CloseDeadlineMs + CallbackGraceMs;

    private HashSet<uint> held = new();
    private bool ready,
        closeF4Held,
        accessibility;
    private uint? closeAltHeld;
    private uint? hiddenTick;
    private uint? destroyTick;
    private CloseRoute route;
    private CloseWindow? target;
    private Timestamp started;
    private Timestamp? inputTime;
    internal CloseWindow? Target => target;
    internal bool Ready => ready;
    internal long? ReleasedAt => inputTime?.At;

    internal bool OwnsMousePress(uint tick) => IsAwaitingMouseRelease && started.Tick == tick;

    internal bool HasAccessiblePress(CloseWindow window) =>
        IsAwaitingMouseRelease && accessibility && target == window;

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
            closeF4Held = false;
            closeAltHeld = null;
        }
    }

    // Only the new admission policy tracks physical keys once this policy is waiting.
    internal WindowClosePolicy ContinueInput()
    {
        var next = new WindowClosePolicy
        {
            ready = true,
            held = held,
            closeF4Held = closeF4Held,
            closeAltHeld = closeAltHeld,
        };
        held = new();
        closeF4Held = false;
        closeAltHeld = null;
        return next;
    }

    internal void Cancel()
    {
        target = null;
        ready = false;
        accessibility = false;
        hiddenTick = destroyTick = null;
        inputTime = null;
    }

    private void Begin(
        CloseWindow window,
        CloseRoute source,
        Timestamp time,
        bool accessible = false
    )
    {
        target = window;
        route = source;
        accessibility = accessible;
        inputTime = source == CloseRoute.Key ? time : null;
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
        internal bool Accessibility { get; init; }
        internal bool OnCloseButton => Window is not null && Button;
    }

    internal readonly record struct MouseInput(nint Message, ClickTarget Hit, Timestamp Time)
    {
        internal bool Injected { get; init; }
        internal bool Modifiers { get; init; }
        internal bool SwitchEligible { get; init; }
        internal MouseDragThreshold DragThreshold { get; init; }
        internal Point Point { get; init; }
        internal bool IsPhysicalMove => Message == 0x200 && !Injected;
    }

    internal readonly record struct DestroyEvent(
        nint Window,
        uint Thread,
        bool WindowExists,
        Timestamp Time
    );

    internal readonly record struct ForegroundChange(
        nint Window,
        bool OwnedDialog,
        bool TargetEnabled
    );

    internal readonly record struct LifecycleEvent(
        uint Kind,
        nint Window,
        uint Tick,
        uint? Thread = null
    );

    internal readonly record struct Presence(bool Exists, bool SameIdentity, long At)
    {
        internal bool Replaced => Exists && !SameIdentity;
        internal bool? Visible { get; init; }
    }

    // A repeat of the admitted chord is part of the same physical input.
    internal bool Key(KeyInput input)
    {
        if (input.Injected)
        {
            Cancel();
            return false;
        }
        input = TrackKey(input);
        if (IsCloseKeyRepeat(input))
            return true;
        if (!ready)
        {
            Cancel();
            return false;
        }
        if (ContinuesKeyInput(input))
            return false;
        if (CanStartKey(input))
        {
            Begin(input.Foreground!, CloseRoute.Key, input.Time);
            closeF4Held = true;
            closeAltHeld = held.Single(key => key != VK_F4);
        }
        else
            Cancel();
        return false;
    }

    private bool IsCloseKeyRepeat(KeyInput input) =>
        input.Repeat && (input.Key == closeAltHeld || input.IsF4 && closeF4Held);

    private KeyInput TrackKey(KeyInput input)
    {
        if (input.Down)
            return input with { Repeat = !held.Add(input.Key) };
        held.Remove(input.Key);
        if (input.IsF4)
            closeF4Held = false;
        if (input.Key == closeAltHeld)
            closeAltHeld = null;
        return input with { Repeat = false };
    }

    private bool ContinuesKeyInput(KeyInput input) =>
        (target is not null && route == CloseRoute.Key)
            ? !input.Down && (input.IsAlt || input.IsF4)
            : StartsAltChord(input) || (target is null && !input.Down);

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
            Begin(input.Hit.Window!, CloseRoute.Mouse, input.Time, input.Hit.Accessibility);
        else if (CanReleaseMouse(input))
        {
            accessibility &= input.Hit.Accessibility;
            inputTime = input.Time;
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
        && Within(input.Time.At - started.At, MouseReleaseDeadlineMs);

    private bool IsAwaitingMouseRelease =>
        target is not null && route == CloseRoute.Mouse && inputTime is null;

    private static bool Within(long age, int deadline) => age >= 0 && age <= deadline;

    internal CloseCompletion? Poll(Presence presence)
    {
        if (target is null)
            return null;
        if (!ValidPresence(presence))
        {
            Cancel();
            return null;
        }
        if (!presence.Exists && destroyTick is { } tick)
            return Finish(tick);
        return ConfirmHidden(presence);
    }

    private bool ValidPresence(Presence presence)
    {
        if (presence.Replaced)
            return false;
        if (inputTime is not { } input)
            return Within(presence.At - started.At, MouseReleaseDeadlineMs);
        // A matched DESTROY can precede the disappearance of a still-visible HWND.
        return Within(presence.At - input.At, PresenceDeadline(presence));
    }

    private int PresenceDeadline(Presence presence) =>
        presence.Visible == true && destroyTick is null ? CloseDeadlineMs : DeliveryDeadlineMs;

    internal void Foreground(ForegroundChange change)
    {
        // A close can activate another window before its result is confirmed.
        // An owned dialog or a disabled target without a hide event cancels the close.
        if (target is null || change.Window == target.Handle)
            return;
        if (change.OwnedDialog || DisabledWithoutHide(change))
            Cancel();
    }

    private bool DisabledWithoutHide(ForegroundChange change) =>
        !change.TargetEnabled && !hiddenTick.HasValue;

    internal void Lifecycle(LifecycleEvent notice)
    {
        if (target?.Handle != notice.Window || TickAge(notice.Tick, started.Tick) < 0)
            return;
        if (notice.Kind == EVENT_OBJECT_CREATE)
            Cancel();
        else if (inputTime is not null && SameEventThread(notice))
            ObserveVisibility(notice);
    }

    private bool SameEventThread(LifecycleEvent notice) =>
        notice.Thread is null || notice.Thread == target!.Thread;

    private void ObserveVisibility(LifecycleEvent notice)
    {
        if (notice.Kind == EVENT_OBJECT_HIDE && IsFirstCloseHide(notice))
            hiddenTick = notice.Tick;
        else if (notice.Kind == EVENT_OBJECT_SHOW && WasReshown(notice))
            Cancel();
    }

    private bool IsFirstCloseHide(LifecycleEvent notice) =>
        hiddenTick is null && ValidResultTick(notice.Tick);

    private bool WasReshown(LifecycleEvent notice) =>
        hiddenTick is { } hidden && unchecked((int)(notice.Tick - hidden)) >= 0;

    private CloseCompletion? ConfirmHidden(Presence presence)
    {
        if (!(presence is { Exists: true, Visible: false } && hiddenTick is { } tick))
            return null;
        return Finish(tick, hidden: true);
    }

    private static int TickAge(uint tick, uint start) => unchecked((int)(tick - start));

    private bool ValidResultTick(uint tick) =>
        inputTime is { } input && Within(TickAge(tick, input.Tick), CloseDeadlineMs);

    private bool ValidReceipt(Timestamp time) =>
        inputTime is { } input && Within(time.At - input.At, DeliveryDeadlineMs);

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
        if (!notice.WindowExists)
            return Finish(notice.Time.Tick);
        destroyTick ??= notice.Time.Tick;
        return null;
    }

    private bool ConfirmedDestroy(DestroyEvent notice) =>
        notice.Thread == target!.Thread
        && ValidResultTick(notice.Time.Tick)
        && ValidReceipt(notice.Time);

    private void ReportDestroy(DestroyEvent notice, Action<CloseReason>? diagnostic)
    {
        diagnostic?.Invoke(CloseReason.DestroyTarget);
        if (notice.WindowExists)
            diagnostic?.Invoke(CloseReason.DestroyAlive);
        if (notice.Thread != target!.Thread)
            diagnostic?.Invoke(CloseReason.DestroyThread);
        if (!ValidResultTick(notice.Time.Tick))
            diagnostic?.Invoke(CloseReason.DestroyTick);
        if (!ValidReceipt(notice.Time))
            diagnostic?.Invoke(CloseReason.DestroyAge);
        if (inputTime is null)
            diagnostic?.Invoke(CloseReason.DestroyUnreleased);
    }

    private CloseCompletion Finish(uint tick, bool hidden = false)
    {
        var completed = new CloseCompletion(
            route == CloseRoute.Mouse ? "mouse" : "key",
            TickAge(tick, inputTime!.Value.Tick),
            target!.Monitor
        )
        {
            Accessibility = accessibility,
            Hidden = hidden,
            EvidenceAge = TickAge(tick, started.Tick),
            AwaitingDisappearance =
                hidden && destroyTick is { } pending && TickAge(pending, tick) >= 0,
        };
        Cancel();
        return completed;
    }
}
