// Operation-local pending/deadline policy. No Switch/Tracker/Taskbar state is consulted.
internal sealed class WindowCloseDetector(
    DetectionSession session,
    GestureManager gestures,
    CandidateSink sink,
    Func<long> now,
    Func<string>? date = null,
    Action<CloseReason>? diagnostic = null
)
{
    private WindowClosePolicy policy = new();
    private GestureManager.Input? input;
    private ResultComposer.Pending? pending;
    private int generation;
    internal CloseWindow? Target => policy.Target;
    internal bool Ready => policy.Ready;
    internal bool DestroyPending => policy.DestroyPending;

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
        policy.Cancel();
        pending?.Cancel();
        gestures.Cancel(input?.Gesture);
        pending = null;
        input = null;
        gestures.Reset(generation);
    }

    internal void Neutral(bool neutral)
    {
        if (neutral)
            policy.Neutral();
    }

    internal void Mouse(WindowClosePolicy.MouseInput observed)
    {
        if (generation == 0)
            return;
        if (input is null && observed.Message != 0x200)
            gestures.Reset(generation);
        policy.Mouse(observed);
        Synchronize(CloseInputSource.Mouse, observed.Time);
    }

    internal void Key(WindowClosePolicy.KeyInput observed)
    {
        if (generation == 0)
            return;
        if (input is null && observed.Down)
            gestures.Reset(generation);
        policy.Key(observed);
        Synchronize(CloseInputSource.Key, observed.Time);
    }

    private enum CloseInputSource
    {
        Mouse,
        Key,
    }

    private void Synchronize(CloseInputSource source, WindowClosePolicy.Timestamp time)
    {
        if (policy.Target is not { } target)
        {
            RetireCancelledInput();
            return;
        }
        if (input is null)
            Begin(target, source, time);
        else
            ObserveRelease();
    }

    private void RetireCancelledInput()
    {
        if (input is not null)
            Cancel();
    }

    private void ObserveRelease()
    {
        if (input is { } current && policy.ReleasedAt is { } released)
            gestures.AwaitResult(current.Gesture, released);
    }

    private void Begin(
        CloseWindow target,
        CloseInputSource source,
        WindowClosePolicy.Timestamp time
    )
    {
        var (origin, route) =
            source == CloseInputSource.Mouse ? ("mouse", "close-button") : ("key", "alt-f4");
        long at = time.At;
        // Close needs identity only: no live post-destruction state is fabricated or serialized.
        var identity = new WindowState(target.Process, "", 0, null, target.Monitor);
        input = gestures.Begin(
            new(target.Handle, new(at, identity)),
            new(false, false, true),
            new(origin, route, session.Allocator(generation)())
        );
        if (policy.ReleasedAt is { } accepted)
            gestures.AwaitResult(input.Gesture, accepted);
        var composer = new ResultComposer(session, gestures, sink, now);
        pending = composer.Begin(
            new(
                input,
                "",
                at + 1000,
                () => true,
                date ?? (() => DateTime.Now.ToString("yyyy-MM-dd"))
            ),
            new[] { new ResultComposer.Subscription("close", at + 1000) }
        );
    }

    internal void Foreground(nint window, bool ownedDialog, bool enabled)
    {
        policy.Foreground(window, ownedDialog, enabled);
        if (policy.Target is null && input is not null)
            Cancel();
    }

    internal void Lifecycle(uint kind, nint window, uint tick)
    {
        policy.Lifecycle(kind, window, tick);
        if (policy.Target is null && input is not null)
            Cancel();
    }

    internal void Destroy(
        WindowClosePolicy.DestroyEvent observed,
        Action<CloseReason>? diagnostic = null
    ) => Complete(policy.Destroy(observed, diagnostic), observed.Time.At);

    internal void Poll(WindowClosePolicy.Presence presence)
    {
        if (policy.DestroyPending)
            ConfirmDisappearance(presence);
        else
            CheckIdentityAndDeadline(presence);
    }

    private void ConfirmDisappearance(WindowClosePolicy.Presence presence)
    {
        var before = input;
        var completed = policy.ConfirmGone(presence);
        Complete(completed, presence.At);
        if (completed is null && PreviousInputLost(before))
            diagnostic?.Invoke(CloseReason.PollCancel);
    }

    private bool PreviousInputLost(GestureManager.Input? previous) =>
        previous is not null && policy.Target is null;

    private void CheckIdentityAndDeadline(WindowClosePolicy.Presence presence)
    {
        policy.Poll(presence);
        if (policy.Target is not null || input is null)
            return;
        diagnostic?.Invoke(CloseReason.PollCancel);
        Cancel();
    }

    private void RetireIfTargetGone()
    {
        if (policy.Target is null)
            RetireCancelledInput();
    }

    private void Complete(CloseCompletion? completed, long at)
    {
        if (completed is null)
        {
            RetireIfTargetGone();
            return;
        }
        if (input is null || pending is null)
            return;
        // The retained policy proves mouse release or the Alt+F4 chord, and DESTROY + gone.
        if (!gestures.Complete(input.Gesture, new(input.Window, new(at, input.Before))))
        {
            Cancel();
            return;
        }
        bool confirmed = pending.Confirm(
            "close",
            new(generation, input.Window, input.Before.Process, input.Gesture.Source),
            input.Gesture,
            new IndependentCloseProof(
                completed.Origin == "mouse"
                    ? IndependentCloseRoute.CloseButton
                    : IndependentCloseRoute.AltF4,
                true,
                completed.Age,
                completed.Monitor
            )
        );
        if (pending.Seal() && confirmed)
            diagnostic?.Invoke(CloseReason.Completed);
        pending = null;
        input = null;
    }
}
