using static NativeMethods;

// Input and key-result replay for the fixed #172 v2 baseline.
internal sealed partial class CandidateTracker
{
    internal WindowCandidate? ConfirmMaximize(TickEvent result)
    {
        var (window, after, now, foreground, date) = (
            result.Target,
            result.After,
            result.At,
            result.Foreground,
            result.Date
        );
        if (IndependentResults)
            return null;
        if (MaximizeTarget(now) is not { } target || target != window)
            return null;
        var pending = gestures.Maximize!;
        if (foreground != window || !SameMaximizeTarget(pending, after))
        {
            gestures.Maximize = null;
            gestures.RetireUnreferenced(Placement.Owns(window));
            return null;
        }
        if (after!.Show != SW_SHOWMAXIMIZED)
            return null;
        gestures.Complete(pending.Gesture, new(window, new(now, after)));
        gestures.Maximize = null;
        gestures.Pending = null;
        Placement.Cancel();
        return (WindowCandidate)Build(
            "maximize",
            pending.Before,
            after,
            pending,
            now - pending.At,
            true,
            false,
            date,
            after.Monitor
        );
    }

    private static bool SameMaximizeTarget(GestureManager.Input pending, WindowState? after) =>
        after is not null && after.Process == pending.Before.Process;

    internal object? FinishKey(KeyResultEvent result)
    {
        var (window, after, now, injected, date) = (
            result.Target,
            result.After,
            result.At,
            result.Injected,
            result.Date
        );
        if (injected)
        {
            gestures.Maximize = null;
            gestures.RetireUnreferenced(Placement.Owns(window));
        }
        var confirmed = ConfirmMaximize(new(0, window, now, after, window, date));
        if (confirmed is not null)
            return confirmed;
        if (ReleasedMonitorInput(window) is { } move)
            return FinishMonitorKey(result, move);
        if (Placement.WinHeld)
            return null;
        var placed = Placement.Finish(window, after, now, injected);
        return placed;
    }

    private GestureManager.Input? ReleasedMonitorInput(nint window) =>
        gestures.Pending is { Route: "win-shift-left" or "win-shift-right" } move
        && move.Window == window
        && moveKeyReleased
            ? move
            : null;

    private object? FinishMonitorKey(KeyResultEvent result, GestureManager.Input move)
    {
        if (result.Injected || result.After is not { } after)
        {
            ClearInput();
            return null;
        }
        return Complete(
            new(
                0,
                result.Target,
                result.At,
                move.Before,
                after,
                result.Target,
                result.Date,
                after.Monitor
            )
        );
    }
}
