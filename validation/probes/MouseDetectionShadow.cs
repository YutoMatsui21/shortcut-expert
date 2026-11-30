using static NativeMethods;
using Point = NativeMethods.Point;

// Research only. No protocol, persistence, notification, or installed hooks.
internal static class MouseDetectionShadow
{
    internal sealed record Drag(
        WindowState Before,
        WindowState After,
        Point Release,
        bool Physical = true,
        bool Target = true,
        bool Stable = true,
        bool Cancelled = false,
        bool Resize = false,
        bool Injected = false,
        bool Conflict = false,
        bool Released = true,
        bool Terminal = true,
        long StartAge = 100,
        MonitorBounds? ReleaseMonitor = null,
        MonitorBounds? ReleaseWork = null,
        bool? CurrentMaximizeConfirmed = null,
        bool InputCaption = true
    );

    internal sealed record Result(string[] Operations, string Reason);

    internal static Result Evaluate(Drag d)
    {
        Result Reject(string reason) => new([], reason);
        var a = d.Before;
        var b = d.After;
        if (!d.Terminal)
            return Reject("intermediate");
        if (!HasDragInput(d))
            return Reject("input-invalid");
        if (!d.Target || a.Process != b.Process)
            return Reject("target-invalid");
        if (!HasStableDragLayout(d))
            return Reject("layout-invalid");
        if (d.StartAge is < 0 or > 1000)
            return Reject("input-expired");
        if (!HasStateGeometry(a) || !HasStateGeometry(b))
            return Reject("state-unknown");
        if (d.ReleaseMonitor != b.Monitor || d.ReleaseWork != b.Work)
            return Reject("release-mismatch");
        bool changed = a.Monitor != b.Monitor;
        if (!changed && (a.Work != b.Work || a.Dpi != b.Dpi))
            return Reject("geometry-changed");
        return EvaluateDragOperations(d, changed);
    }

    private static bool HasDragInput(Drag d) =>
        d
            is {
                Physical: true,
                Released: true,
                Cancelled: false,
                Resize: false,
                Injected: false,
                Conflict: false
            };

    private static bool HasStableDragLayout(Drag d) =>
        d.Stable
        && d.Before.DisplayLayout is not null
        && d.Before.DisplayLayout == d.After.DisplayLayout;

    private static bool HasStateGeometry(WindowState state) =>
        state
            is {
                Monitor: not null,
                Work: not null,
                Dpi: not 0,
                Show: SW_SHOWNORMAL or SW_SHOWMAXIMIZED
            };

    private static Result EvaluateDragOperations(Drag d, bool changed)
    {
        var a = d.Before;
        var operations = new List<string>();
        if (changed)
            operations.Add("W02");
        // Reuse all current release/shape/target gates, relaxing only the known arranged origin.
        string? initial = PlacementGeometry.Shape(a);
        if (a.Arranged == true && initial is null)
            return new(operations.ToArray(), "start-shape-unknown");
        if (a.Arranged is null)
            return new(operations.ToArray(), "start-state-unknown");
        AddPlacement(d, changed, initial, operations);
        if (WasMaximizedByCurrentDetector(d))
            operations.Add("W03");
        return new(
            operations.ToArray(),
            operations.Count == 0 ? "unchanged-or-unconfirmed" : "confirmed"
        );
    }

    // Reuse the current release and shape checks, allowing a known arranged origin.
    private static void AddPlacement(
        Drag drag,
        bool changed,
        string? initial,
        List<string> operations
    )
    {
        if (!drag.InputCaption)
            return;
        var after = drag.After;
        var placement = PlacementGeometry.Drag(
            drag.Before with
            {
                Arranged = false,
            },
            after,
            new(drag.Release, after.Monitor!, after.Work!, drag.StartAge, true)
        );
        if (placement is null)
            return;
        if (changed || initial != placement.shape)
            operations.Add(placement.shape.EndsWith("-half") ? "W06" : "W07");
    }

    // B delegates terminal validation to the current tracker.
    private static bool WasMaximizedByCurrentDetector(Drag drag)
    {
        if (drag.Before.Show != SW_SHOWNORMAL || drag.After.Show != SW_SHOWMAXIMIZED)
            return false;
        return drag.CurrentMaximizeConfirmed
            ?? (
                Current(drag)
                is WindowCandidate { operation: "maximize" }
                    or CompoundMoveResult { Terminal: "maximized" }
            );
    }

    internal static object? Current(Drag d)
    {
        var tracker = new CandidateTracker();
        tracker.Reset(1);
        tracker.Mouse(
            new(
                0,
                11,
                0,
                d.Before,
                d.Resize ? 10
                    : d.InputCaption ? HTCAPTION
                    : 1,
                default,
                500,
                d.Injected ? 1u : 0u,
                d.Conflict,
                d.Target
            )
        );
        tracker.MoveStart(11, d.StartAge);
        if (DragInterrupted(d))
            tracker.ClearInput();
        if (d.Released)
            tracker.MouseReleased(d.Release, d.ReleaseMonitor, d.ReleaseWork, d.Injected ? 1u : 0u);
        return FinishCurrentDrag(tracker, d);
    }

    private static bool DragInterrupted(Drag drag) =>
        drag.Cancelled || !drag.Physical || !drag.Stable;

    private static object? FinishCurrentDrag(CandidateTracker tracker, Drag drag) =>
        drag.Terminal
            ? tracker.FinishMove(new(0, drag.Target ? 11 : 12, 500, drag.After, 11, "2026-11-07"))
            : null;

    internal static string[] CurrentOperations(object? value) =>
        value switch
        {
            WindowCandidate { operation: "monitor-move", targetMatched: true } => ["W02"],
            WindowCandidate { operation: "maximize", targetMatched: true } => ["W03"],
            PlacementResult p => [p.Evidence.shape.EndsWith("-half") ? "W06" : "W07"],
            CompoundMoveResult c => ["W02", c.Terminal == "maximized" ? "W03" : "W07"],
            _ => [],
        };

    // Facts remain ephemeral. Caller must obtain these from physical input, never UI meaning guesses.
    internal sealed record Click(
        bool SameTarget,
        bool PhysicalReleases,
        bool Nearby,
        bool WithinDoubleClickTime,
        bool Conflict,
        bool Dragged,
        bool Injected,
        bool StateChanged,
        bool FirstClickChangedState,
        bool ResultWithinDeadline
    );

    internal static Result DoubleClick(Click c) =>
        EligibleClickPair(c) && EligibleClickResult(c)
            ? new(["state-change"], "causality-unproven")
            : new([], "click-rejected");

    private static bool EligibleClickPair(Click c) =>
        c
            is {
                SameTarget: true,
                PhysicalReleases: true,
                Nearby: true,
                WithinDoubleClickTime: true,
                Conflict: false,
                Dragged: false,
                Injected: false,
            };

    private static bool EligibleClickResult(Click c) =>
        c.StateChanged && !c.FirstClickChangedState && c.ResultWithinDeadline;
}
