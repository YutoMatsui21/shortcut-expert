using ShortcutExpert.Detection;
using static NativeMethods;

// Immutable terminal observations shared by independent drag predicates. No detector result lives here.
internal sealed record DragDetectionFacts(
    WindowState Before,
    WindowState After,
    (MonitorBounds Monitor, MonitorBounds Work, NativeMethods.Point Point) Release,
    DragInputEvidence Input
)
{
    internal long StartAge => Input.StartAge;
    internal bool CaptionPress => Input.CaptionPress;

    internal bool Valid => Input.Valid && SameWindowContext() && ReleaseMatchesResult();

    private bool SameWindowContext() =>
        Before.Process == After.Process
        && SameDisplayLayout(Before, After)
        && Before.MouseDockThresholdPx == After.MouseDockThresholdPx;

    private static bool SameDisplayLayout(WindowState before, WindowState after) =>
        before.DisplayLayout is not null && before.DisplayLayout == after.DisplayLayout;

    private bool ReleaseMatchesResult() =>
        Before.Monitor is not null
        && After.Monitor is not null
        && After.Monitor == Release.Monitor
        && After.Work == Release.Work;
}

namespace ShortcutExpert.Detection
{
    internal readonly record struct DragInputEvidence(
        long StartAge,
        bool InputValid,
        bool Released,
        bool CaptionPress
    )
    {
        internal bool Valid => InputValid && Released && StartAge is >= 0 and <= 1000;
    }

    internal static class CaptionDragPlacement
    {
        internal static string? TerminalShape(DragDetectionFacts facts)
        {
            if (!facts.Valid || !facts.CaptionPress)
                return null;
            return PlacementGeometry
                .Drag(
                    facts.Before,
                    facts.After,
                    new(
                        facts.Release.Point,
                        facts.Release.Monitor,
                        facts.Release.Work,
                        facts.StartAge,
                        true
                    )
                )
                ?.shape;
        }
    }
}

internal static partial class MonitorMoveDetector
{
    internal static IndependentMonitorMoveProof? Drag(DragDetectionFacts f)
    {
        var a = f.Before;
        var b = f.After;
        if (!f.Valid || a.Monitor == b.Monitor)
            return null;
        if (!KnownDragMonitor(a) || !KnownDragMonitor(b))
            return null;
        return new(
            IndependentMonitorMoveRoute.CaptionDrag,
            true,
            true,
            f.StartAge,
            a.Monitor!,
            b.Monitor!,
            HorizontalDirection(a, b),
            TwoDisplayLayout(a, b)
        );
    }

    private static bool KnownDragMonitor(WindowState state) =>
        state is { Work: not null, Dpi: not 0, Show: SW_SHOWNORMAL or SW_SHOWMAXIMIZED };
}

internal static partial class MaximizeDetector
{
    internal static IndependentStateProof? Drag(DragDetectionFacts f)
    {
        var a = f.Before;
        var b = f.After;

        int? tolerance = PlacementGeometry.ReleaseTolerance(a, b, 2);
        if (!f.Valid || !KnownDragTransition(a, b))
            return null;
        if (tolerance is null || !ReleasedAtTop(f.Release.Point, f.Release.Work, tolerance.Value))
            return null;
        return new(
            IndependentStateRoute.CaptionTopDrag,
            IndependentStateAction.Maximize,
            IndependentBeforeState.Normal,
            IndependentAfterState.Maximized,
            a.Arranged,
            b.Arranged,
            f.StartAge,
            b.Monitor
        );
    }

    private static bool KnownDragTransition(WindowState before, WindowState after) =>
        before is { Show: SW_SHOWNORMAL, Arranged: not null }
        && after is { Show: SW_SHOWMAXIMIZED, Arranged: false };

    private static bool ReleasedAtTop(NativeMethods.Point p, MonitorBounds w, int tolerance) =>
        InHorizontalBand(p, w) && InTopBand(p, w, tolerance);

    private static bool InHorizontalBand(NativeMethods.Point point, MonitorBounds work) =>
        point.X >= work.x && (long)point.X < (long)work.x + work.width;

    private static bool InTopBand(NativeMethods.Point point, MonitorBounds work, int tolerance) =>
        point.Y >= work.y && (long)point.Y <= (long)work.y + tolerance;
}

internal static partial class QuarterPlacementDetector
{
    internal static IndependentPlacementProof? Drag(DragDetectionFacts f)
    {
        var shape = QuarterShape(CaptionDragPlacement.TerminalShape(f));
        return shape is { } confirmed
            ? new(
                IndependentPlacementRoute.CaptionEdgeDrag,
                confirmed,
                true,
                true,
                f.StartAge,
                f.After.Monitor!
            )
            : null;
    }
}
