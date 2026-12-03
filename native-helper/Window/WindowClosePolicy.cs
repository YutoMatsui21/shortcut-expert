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
    private const int CloseDeadlineMs = 1000;
    private const int KeyAfterHideDeadlineMs = 2000;
    private const int CloseProgressDeadlineMs = 5000;
    private const int AccessibleCloseDeadlineMs = 60000;
    private const int CallbackGraceMs = 1000;

    private readonly HashSet<uint> held = new();
    private bool ready,
        released,
        destroying,
        accessibility;
    private uint? hiddenTick;
    private uint releasedTick;
    private int destroyAge;
    private CloseRoute route;
    private CloseWindow? target;
    private Timestamp started;
    internal CloseWindow? Target => target;
    internal bool Ready => ready;
    internal bool DestroyPending => destroying;
    internal long? ReleasedAt { get; private set; }
    internal bool AccessiblePress => accessibility;
    internal bool ReleasedAccessible => accessibility && released;

    internal bool OwnsMousePress(uint tick) => IsAwaitingMouseRelease && started.Tick == tick;

    internal bool HasAccessiblePress(CloseWindow window) =>
        IsAwaitingMouseRelease && accessibility && target == window;

    internal int CallbackDeadlineMs =>
        accessibility ? AccessibleCloseDeadlineMs : CloseDeadlineMs + CallbackGraceMs;
    private int InitialCloseDeadline => accessibility ? CloseProgressDeadlineMs : CloseDeadlineMs;
    private int CloseDeadline =>
        !hiddenTick.HasValue ? InitialCloseDeadline
        : accessibility ? AccessibleCloseDeadlineMs
        : route == CloseRoute.Key ? KeyAfterHideDeadlineMs
        : CloseDeadlineMs;
    private int DeliveryDeadline => Math.Min(CallbackDeadlineMs, CloseDeadline + CallbackGraceMs);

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
        released = destroying = accessibility = false;
        hiddenTick = null;
        ReleasedAt = null;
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
        released = source == CloseRoute.Key;
        releasedTick = time.Tick;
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
            Begin(input.Hit.Window!, CloseRoute.Mouse, input.Time, input.Hit.Accessibility);
        else if (CanReleaseMouse(input))
        {
            accessibility &= input.Hit.Accessibility;
            released = true;
            releasedTick = input.Time.Tick;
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
        && InTime(input.Time.At, MouseReleaseDeadlineMs);

    private bool IsAwaitingMouseRelease =>
        target is not null && route == CloseRoute.Mouse && !released;

    private bool InTime(long at, int deadline = CloseDeadlineMs) =>
        at - started.At >= 0 && at - started.At <= deadline;

    internal CloseCompletion? Poll(Presence presence)
    {
        if (target is null)
            return null;
        // Native events can be queued; the source tick still has to meet the close deadline.
        int deadline =
            !released ? MouseReleaseDeadlineMs
            : ReleasedAccessible || !presence.Exists ? DeliveryDeadline
            : CloseDeadline;
        return ResolvePresence(presence, deadline, waitingForDestroy: false);
    }

    private CloseCompletion? ResolvePresence(
        Presence presence,
        int deadline,
        bool waitingForDestroy
    )
    {
        if (!ValidPresence(presence, deadline))
        {
            Cancel();
            return null;
        }
        if (waitingForDestroy && !presence.Exists)
            return Finish(accessibility ? destroyAge : presence.At - started.At, destroyAge);
        return ConfirmHidden(presence);
    }

    private bool ValidPresence(Presence presence, int deadline) =>
        !presence.Replaced && InTime(presence.At, deadline) && !VisibleAfterHideDeadline(presence);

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
        if (target?.Handle != notice.Window || AgeOf(notice.Tick) < 0)
            return;
        if (notice.Kind == EVENT_OBJECT_CREATE)
            Cancel();
        else if (released && SameEventThread(notice))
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
        hiddenTick is null
        && AgeOf(notice.Tick) <= InitialCloseDeadline
        && AfterRelease(notice.Tick);

    private bool WasReshown(LifecycleEvent notice) =>
        hiddenTick is { } hidden && unchecked((int)(notice.Tick - hidden)) >= 0;

    private bool VisibleAfterHideDeadline(Presence presence) =>
        hiddenTick.HasValue
        && presence.Visible == true
        && !InTime(presence.At, InitialCloseDeadline);

    private CloseCompletion? ConfirmHidden(Presence presence)
    {
        if (!(presence is { Exists: true, Visible: false } && hiddenTick is { } tick))
            return null;
        int age = AgeOf(tick);
        return Finish(age, age, hidden: true);
    }

    private int AgeOf(uint tick) => unchecked((int)(tick - started.Tick));

    private bool AfterRelease(uint tick) => unchecked((int)(tick - releasedTick)) >= 0;

    private bool ValidDestroyTick(DestroyEvent notice)
    {
        int age = AgeOf(notice.Time.Tick);
        return age >= 0
            && age <= CloseDeadline
            && (!accessibility || AfterRelease(notice.Time.Tick));
    }

    private bool ValidDestroyReceipt(DestroyEvent notice) =>
        InTime(
            notice.Time.At,
            notice.WindowExists && !accessibility ? CloseDeadline : DeliveryDeadline
        );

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
        destroyAge = AgeOf(notice.Time.Tick);
        if (!notice.WindowExists)
        {
            // A delayed callback proves when DESTROY occurred through its native tick.
            long age =
                !accessibility && InTime(notice.Time.At, CloseDeadline)
                    ? notice.Time.At - started.At
                    : destroyAge;
            return Finish(age, destroyAge);
        }
        destroying = true;
        return null;
    }

    private bool ConfirmedDestroy(DestroyEvent notice) =>
        released
        && notice.Thread == target!.Thread
        && ValidDestroyTick(notice)
        && ValidDestroyReceipt(notice);

    private void ReportDestroy(DestroyEvent notice, Action<CloseReason>? diagnostic)
    {
        diagnostic?.Invoke(CloseReason.DestroyTarget);
        if (notice.WindowExists)
            diagnostic?.Invoke(CloseReason.DestroyAlive);
        if (notice.Thread != target!.Thread)
            diagnostic?.Invoke(CloseReason.DestroyThread);
        if (!ValidDestroyTick(notice))
            diagnostic?.Invoke(CloseReason.DestroyTick);
        if (!ValidDestroyReceipt(notice))
            diagnostic?.Invoke(CloseReason.DestroyAge);
        if (!released)
            diagnostic?.Invoke(CloseReason.DestroyUnreleased);
    }

    internal CloseCompletion? ConfirmGone(Presence presence)
    {
        if (target is null || !destroying)
            return null;
        int deadline = accessibility ? DeliveryDeadline : CloseDeadline;
        return ResolvePresence(presence, deadline, waitingForDestroy: true);
    }

    private CloseCompletion Finish(long age, int evidenceAge, bool hidden = false)
    {
        var completed = new CloseCompletion(
            route == CloseRoute.Mouse ? "mouse" : "key",
            age,
            target!.Monitor
        )
        {
            Accessibility = accessibility,
            Hidden = hidden,
            EvidenceAge = evidenceAge,
            AwaitingDisappearance = hidden && destroying && destroyAge >= evidenceAge,
        };
        Cancel();
        return completed;
    }
}
