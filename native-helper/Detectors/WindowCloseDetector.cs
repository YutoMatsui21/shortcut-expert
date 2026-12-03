using static NativeMethods;
using CloseCompletion = WindowClosePolicy.CloseCompletion;
using Point = NativeMethods.Point;

// W11 keeps physical press validation separate from target lifecycles after release.
internal sealed class WindowCloseDetector(
    DetectionSession session,
    GestureManager gestures,
    CandidateSink sink,
    Func<long> now,
    Func<string>? date = null,
    Action<CloseReason>? diagnostic = null
)
{
    private sealed record Transaction(
        CloseWindow Target,
        WindowClosePolicy Policy,
        CloseGesture Gesture,
        ClickActivation? Activation
    )
    {
        internal GestureManager Gestures => Gesture.Owner;
        internal GestureManager.Input Input => Gesture.Input;
        internal CloseCompletion? Close { get; set; }

        internal void Cancel()
        {
            Policy.Cancel();
            Gestures.Cancel(Input.Gesture);
        }
    }

    private sealed record CloseGesture(
        GestureManager Owner,
        GestureManager.Input Input,
        Func<bool> Lease
    );

    internal readonly record struct ActivationEvent(
        nint Window,
        uint Thread,
        uint Process,
        WindowClosePolicy.Timestamp Time
    );

    // W01 uses the same proof as a direct click, with the foreground event retained
    // if the clicked window subsequently disappears.
    private sealed class ClickActivation(CloseWindow target, WindowClosePolicy.MouseInput press)
    {
        private enum HiddenDestruction
        {
            None,
            Notified,
            Confirmed,
        }

        private const int ActivationDeadlineMs = 500;
        private bool dragged;
        private bool observing = true;
        private int? foregroundAge;
        private int? foregroundAgeWithoutProcess;
        private HiddenDestruction hiddenDestruction;
        internal long? ReleasedAt { get; private set; }

        private bool OutsidePress(Point point) => press.DragThreshold.Exceeded(press.Point, point);

        internal void Moved(Point point) => dragged |= OutsidePress(point);

        internal void Release(WindowClosePolicy.MouseInput input)
        {
            if (
                input.Message != WM_LBUTTONUP
                || !InTime(input.Time.At, WindowClosePolicy.MouseReleaseDeadlineMs)
            )
                return;
            if (!CleanRelease(input))
                return;
            if (input.Hit.Window == target)
                ReleasedAt = input.Time.At;
        }

        private bool CleanRelease(WindowClosePolicy.MouseInput input) =>
            !dragged && !OutsidePress(input.Point) && !input.Injected && !input.Modifiers;

        internal void Foreground(ActivationEvent notice)
        {
            if (!IsMatchingCallback(notice))
                return;
            int age = SourceAge(notice.Time.Tick);
            if (age is < 0 or > ActivationDeadlineMs)
                return;
            if (notice.Process == target.Process)
                foregroundAge = Math.Min(foregroundAge ?? age, age);
            else if (notice.Process == 0)
                foregroundAgeWithoutProcess = Math.Min(foregroundAgeWithoutProcess ?? age, age);
        }

        private int SourceAge(uint tick) => unchecked((int)(tick - press.Time.Tick));

        private bool IsMatchingCallback(ActivationEvent notice) =>
            observing
            && !dragged
            && notice.Thread == target.Thread
            && WithinCallbackDeadline(notice.Time.At);

        private bool InTime(long at, int deadline) =>
            at - press.Time.At >= 0 && at - press.Time.At <= deadline;

        private bool WithinCallbackDeadline(long at) =>
            InTime(at, WindowSwitchPolicy.MouseDeadlineMs);

        internal bool AwaitingForeground(CloseCompletion? close, long at) =>
            observing
            && ReleasedAt.HasValue
            && ConfirmedAge(close) is null
            && WithinCallbackDeadline(at);

        private int? ConfirmedAge(CloseCompletion? close)
        {
            // The PID can be unavailable if dispatch lags behind destruction.
            // Reuse the verified destruction of the same HWND/thread as identity evidence.
            if (PrecedesClose(foregroundAge, close))
                return foregroundAge;
            return DestructionVerified(close) && PrecedesClose(foregroundAgeWithoutProcess, close)
                ? foregroundAgeWithoutProcess
                : null;
        }

        private static bool PrecedesClose(int? age, CloseCompletion? close) =>
            age.HasValue && (close is null || age <= close.EvidenceAge);

        private bool DestructionVerified(CloseCompletion? close) =>
            close is { Hidden: false } || hiddenDestruction == HiddenDestruction.Confirmed;

        internal void ObserveDestroyAfterHide(
            WindowClosePolicy.DestroyEvent notice,
            CloseCompletion hidden
        )
        {
            if (hiddenDestruction == HiddenDestruction.Confirmed)
                return;
            if (notice.Thread != target.Thread || !WithinCallbackDeadline(notice.Time.At))
                return;
            if (SourceAge(notice.Time.Tick) < hidden.EvidenceAge)
                return;
            hiddenDestruction = notice.WindowExists
                ? HiddenDestruction.Notified
                : HiddenDestruction.Confirmed;
        }

        internal void ObservePresence(WindowClosePolicy.Presence presence)
        {
            if (presence.Replaced)
            {
                CancelActivation();
                return;
            }
            if (hiddenDestruction != HiddenDestruction.Notified)
                return;
            if (!presence.Exists && WithinCallbackDeadline(presence.At))
                hiddenDestruction = HiddenDestruction.Confirmed;
        }

        internal void ObserveClose(CloseCompletion? close)
        {
            if (close is { AwaitingDisappearance: true })
                hiddenDestruction = HiddenDestruction.Notified;
        }

        internal void ObserveLifecycle(WindowClosePolicy.LifecycleEvent notice)
        {
            if (notice.Kind == EVENT_OBJECT_CREATE && SourceAge(notice.Tick) >= 0)
                CancelActivation();
        }

        private void CancelActivation()
        {
            StopObserving();
            foregroundAge = foregroundAgeWithoutProcess = null;
            hiddenDestruction = HiddenDestruction.None;
        }

        internal void StopObserving() => observing = false;

        internal IndependentSwitchProof? Proof(CloseCompletion? close) =>
            ReleasedAt is { } released && ConfirmedAge(close) is { } age
                ? new(
                    IndependentSwitchRoute.DirectClick,
                    true,
                    true,
                    true,
                    Math.Max(released - press.Time.At, age),
                    0,
                    target.Monitor
                )
                : null;
    }

    private readonly Dictionary<nint, Transaction> waiting = new();
    private WindowClosePolicy policy = new();
    private Transaction? active,
        recentReleased;
    private int generation;
    internal CloseWindow? Target => policy.Target;
    internal bool Ready => policy.Ready;
    internal bool HasWaiting => waiting.Count != 0;

    internal bool OwnsMousePress(uint tick) => policy.OwnsMousePress(tick);

    internal bool HasAccessiblePress(CloseWindow window) => policy.HasAccessiblePress(window);

    internal bool TracksActivation(nint window) => Find(window)?.Activation is not null;

    internal bool IsCloseInput(long at) =>
        gestures.IsCloseInput(at)
        || active?.Gestures.IsCloseInput(at) == true
        || recentReleased?.Gestures.IsCloseInput(at) == true;

    internal IEnumerable<CloseWindow> Targets()
    {
        if (Target is { } target)
            yield return target;
        foreach (var transaction in waiting.Values.ToArray())
            yield return transaction.Target;
    }

    internal void Start(int epoch)
    {
        Stop();
        generation = epoch;
        gestures.Reset(epoch);
    }

    internal void Stop()
    {
        Cancel();
        generation = 0;
        policy = new();
        gestures.Reset(0);
    }

    internal void Cancel()
    {
        CancelPress();
        foreach (var transaction in waiting.Values)
            transaction.Cancel();
        waiting.Clear();
        recentReleased = null;
    }

    internal void CancelPress()
    {
        policy.Cancel();
        CancelActive();
    }

    private void CancelActive()
    {
        active?.Cancel();
        active = null;
        gestures.Reset(generation);
    }

    // Zero denotes an input whose recipient cannot be established.
    internal void Interrupt(nint window)
    {
        if (window != 0)
        {
            if (waiting.GetValueOrDefault(window) is { } transaction)
                Interrupt(transaction);
            return;
        }
        foreach (var transaction in waiting.Values.ToArray())
            Interrupt(transaction);
    }

    private void Interrupt(Transaction transaction)
    {
        transaction.Policy.Cancel();
        Finish(transaction, null, now(), interrupted: true);
    }

    internal void Neutral(bool neutral)
    {
        if (neutral)
            policy.Neutral();
    }

    internal void PointerMoved(Point point) => active?.Activation?.Moved(point);

    internal bool Mouse(WindowClosePolicy.MouseInput observed)
    {
        if (generation == 0 || observed.IsPhysicalMove)
            return false;
        EndPreviousActivation(observed.Time.At);
        var current = active;
        if (current is null)
            gestures.Reset(generation);
        var before = policy.ReleasedAt;
        current?.Activation?.Release(observed);
        policy.Mouse(observed);
        if (current is null)
        {
            BeginMouse(observed);
            return false;
        }
        return UpdateMouse(current, before, observed.Time.At);
    }

    private void BeginMouse(WindowClosePolicy.MouseInput observed)
    {
        if (policy.Target is not { } target)
            return;
        var activation =
            observed.SwitchEligible && !observed.Hit.Foreground
                ? new ClickActivation(target, observed)
                : null;
        active = Begin(target, "mouse", observed.Time.At, activation);
    }

    private bool UpdateMouse(Transaction current, long? before, long at)
    {
        var closeRelease = policy.ReleasedAt;
        if (before is null && (closeRelease ?? current.Activation?.ReleasedAt) is { } released)
        {
            current.Gestures.AwaitResult(current.Input.Gesture, released);
            if (policy.ReleasedAccessible || current.Activation is not null)
                WaitForResult(current);
        }
        Finish(current, null, at);
        return before is null && closeRelease.HasValue;
    }

    private void WaitForResult(Transaction transaction)
    {
        Interrupt(transaction.Target.Handle);
        waiting.Add(transaction.Target.Handle, transaction);
        recentReleased = transaction;
        active = null;
        policy = new();
        policy.Neutral();
    }

    internal void Key(WindowClosePolicy.KeyInput observed)
    {
        if (generation == 0)
            return;
        if (observed.Down)
        {
            EndPreviousActivation(observed.Time.At);
            if (active is null)
                gestures.Reset(generation);
        }
        policy.Key(observed);
        if (policy.Target is { } target)
            active ??= Begin(target, "key", observed.Time.At);
        else if (active is not null)
            CancelActive();
    }

    private void EndPreviousActivation(long at)
    {
        var previous = recentReleased;
        recentReleased = null;
        if (
            previous?.Activation is not { } activation
            || !ReferenceEquals(Find(previous.Target.Handle), previous)
        )
            return;
        activation.StopObserving();
        Finish(previous, null, at);
    }

    private Transaction Begin(
        CloseWindow target,
        string origin,
        long at,
        ClickActivation? activation = null
    )
    {
        bool independent = policy.AccessiblePress || activation is not null;
        var owner = independent ? new GestureManager() : gestures;
        if (independent)
            owner.Reset(generation);
        var identity = new WindowState(target.Process, "", 0, null, target.Monitor);
        var input = owner.Begin(
            new(target.Handle, new(at, identity)),
            new(false, false, true),
            new(
                origin,
                origin == "mouse" ? "close-button" : "alt-f4",
                session.Allocator(generation)()
            )
        );
        if (policy.ReleasedAt is { } released)
            owner.AwaitResult(input.Gesture, released);
        return new(target, policy, new(owner, input, session.Lease(generation)), activation);
    }

    internal void ObserveActivation(ActivationEvent notice)
    {
        if (Find(notice.Window) is not { Activation: { } activation } transaction)
            return;
        activation.Foreground(notice);
        Finish(transaction, null, notice.Time.At);
    }

    internal void Foreground(WindowClosePolicy.ForegroundChange change)
    {
        if (Target is { } current)
            Foreground(current.Handle, change);
    }

    internal void Foreground(nint target, WindowClosePolicy.ForegroundChange change)
    {
        if (Find(target) is not { } transaction)
            return;
        transaction.Policy.Foreground(change);
        Finish(transaction, null, now());
    }

    internal bool Tracks(nint window) => Find(window) is not null;

    internal CloseWindow? TargetFor(nint window) => Find(window)?.Policy.Target;

    private Transaction? Find(nint window) =>
        active?.Target.Handle == window ? active : waiting.GetValueOrDefault(window);

    internal void Lifecycle(WindowClosePolicy.LifecycleEvent notice)
    {
        if (Find(notice.Window) is not { } transaction)
            return;
        transaction.Activation?.ObserveLifecycle(notice);
        transaction.Policy.Lifecycle(notice);
        Finish(transaction, null, now());
    }

    internal void Destroy(
        WindowClosePolicy.DestroyEvent observed,
        Action<CloseReason>? diagnostic = null
    )
    {
        if (Find(observed.Window) is not { } transaction)
            return;
        if (transaction.Close is { Hidden: true } hidden)
        {
            transaction.Activation?.ObserveDestroyAfterHide(observed, hidden);
            Finish(transaction, null, observed.Time.At);
            return;
        }
        var completed = transaction.Policy.Destroy(observed, diagnostic);
        Finish(transaction, completed, observed.Time.At);
    }

    internal void Poll(WindowClosePolicy.Presence presence)
    {
        if (Target is { } target)
            Poll(target.Handle, presence);
    }

    internal void Poll(nint window, WindowClosePolicy.Presence presence)
    {
        if (Find(window) is not { } transaction)
            return;
        transaction.Activation?.ObservePresence(presence);
        var tracked = transaction.Policy;
        bool trackedClose = tracked.Target is not null;
        var completed = tracked.DestroyPending
            ? tracked.ConfirmGone(presence)
            : tracked.Poll(presence);
        transaction.Activation?.ObserveClose(completed);
        Finish(transaction, completed, presence.At);
        if (trackedClose && CloseWasCanceled(tracked, completed))
            diagnostic?.Invoke(CloseReason.PollCancel);
    }

    private static bool CloseWasCanceled(WindowClosePolicy tracked, CloseCompletion? completed) =>
        tracked.Target is null && completed is null;

    private void Finish(
        Transaction transaction,
        CloseCompletion? close,
        long at,
        bool interrupted = false
    )
    {
        transaction.Close ??= close;
        if (transaction.Policy.Target is not null)
            return;
        if (
            !interrupted
            && transaction.Activation?.AwaitingForeground(transaction.Close, at) == true
        )
            return;
        Remove(transaction);
        var switched = transaction.Activation?.Proof(transaction.Close);
        if (transaction.Close is null && switched is null)
        {
            transaction.Cancel();
            return;
        }
        Publish(transaction, switched, at);
    }

    private void Publish(Transaction transaction, IndependentSwitchProof? switched, long at)
    {
        var input = transaction.Input;
        var gesture = input.Gesture;
        if (
            !transaction.Gesture.Lease()
            || !transaction.Gestures.Complete(gesture, new(input.Window, new(at, input.Before)))
        )
        {
            transaction.Cancel();
            return;
        }
        var pending = new ResultComposer(session, transaction.Gestures, sink, () => at).Begin(
            new(input, date?.Invoke() ?? DateTime.Now.ToString("yyyy-MM-dd"), at, () => true),
            new ResultComposer.Subscription[] { new("switch", at), new("close", at) }
        );
        var identity = new DetectionRouter.CompletionIdentity(
            generation,
            input.Window,
            input.Before.Process,
            gesture.Source
        );
        if (switched is not null)
            pending.Confirm("switch", identity, gesture, switched);
        else
            pending.Reject("switch", identity, gesture);
        bool closed = false;
        if (transaction.Close is { } close)
            closed = pending.Confirm("close", identity, gesture, CloseProof(close));
        else
            pending.Reject("close", identity, gesture);
        if (pending.Seal() && closed)
            diagnostic?.Invoke(CloseReason.Completed);
    }

    private static IndependentCloseProof CloseProof(CloseCompletion completed) =>
        new(
            (completed.Origin, completed.Accessibility) switch
            {
                ("mouse", true) => IndependentCloseRoute.AccessibilityCloseButton,
                ("mouse", false) => IndependentCloseRoute.CloseButton,
                _ => IndependentCloseRoute.AltF4,
            },
            !completed.Hidden,
            completed.Age,
            completed.Monitor
        )
        {
            hidden = completed.Hidden,
        };

    private void Remove(Transaction transaction)
    {
        if (ReferenceEquals(transaction, active))
            active = null;
        else
            waiting.Remove(transaction.Target.Handle);
    }
}
