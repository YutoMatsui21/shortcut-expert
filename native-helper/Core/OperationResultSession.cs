internal sealed class OperationResultSession(
    GestureManager gestures,
    DetectionSession session,
    CandidateSink sink,
    Func<string> date
)
{
    private static readonly string[] subscribers =
    [
        "monitor-move",
        "maximize",
        "quarter",
        "reduction",
        "half",
    ];
    private ResultComposer.Pending? pending;
    private GestureManager.Input? input;
    private long now;

    internal void Begin(GestureManager.Input value, long at)
    {
        if (ReferenceEquals(input?.Gesture, value.Gesture))
            return;
        pending?.Cancel();
        input = value with
        {
            Description = value.Description with
            {
                Origin = value.Gesture.Source == "key" ? "key" : "mouse",
            },
        };
        now = at;
        // Mouse drags are bounded by MOVESIZEEND, keys by the series deadline.
        long deadline =
            value.Gesture.Source == "key" ? value.Gesture.Start.At + 15000 : long.MaxValue;
        var timed = new ResultComposer(session, gestures, sink, () => now);
        pending = timed.Begin(
            new(input, "", deadline, () => true, date),
            subscribers.Select(s => new ResultComposer.Subscription(s, deadline))
        );
    }

    internal bool Finish(WindowState after, long at, params IndependentProof?[] proofs)
    {
        if (pending is null || input is null)
            return false;
        now = at;
        if (!gestures.Complete(input.Gesture, new(input.Window, new(at, after))))
        {
            pending.Cancel();
            return false;
        }
        var identity = new DetectionRouter.CompletionIdentity(
            input.Gesture.Generation,
            input.Window,
            input.Before.Process,
            input.Gesture.Source
        );
        for (int i = 0; i < subscribers.Length; i++)
        {
            if (i < proofs.Length && proofs[i] is { } proof)
                pending.Confirm(subscribers[i], identity, input.Gesture, proof);
            else
                pending.Reject(subscribers[i], identity, input.Gesture);
        }
        return pending.Seal();
    }
}
