using static NativeMethods;
using Point = NativeMethods.Point;

internal sealed record PlacementResult(int Transaction, string Origin, PlacementEvidence Evidence);

// Physical DWM frame and monitor work area; never serialize window rectangles or input sequences.
internal static class PlacementGeometry
{
    // Bounded implementation tolerance, informed by the observed 3..8px natural-input counterexample.
    // This is not a measurement or guarantee of Windows' complete Snap activation region.
    internal const int DirectSideReleaseTolerancePx = 8;

    internal static int? NormalizeMouseDockThreshold(int? raw) =>
        raw is >= 1 and <= 256 ? raw : null;

    internal static int? ReleaseTolerance(
        WindowState before,
        WindowState after,
        int fallback = DirectSideReleaseTolerancePx
    ) =>
        before.MouseDockThresholdPx != after.MouseDockThresholdPx
            ? null
            : Math.Max(
                fallback,
                NormalizeMouseDockThreshold(before.MouseDockThresholdPx) ?? fallback
            );

    internal static string? Shape(
        WindowState state,
        Action<WindowDiagnosticReason>? diagnostic = null
    )
    {
        if (!TryMeasureShape(state, out var edges))
        {
            diagnostic?.Invoke(WindowDiagnosticReason.ShapeInputInvalid);
            return null;
        }
        edges.Report(diagnostic);
        string? side = edges.Side();
        string? height = edges.Height();
        return side is not null && height is not null ? side + "-" + height : null;
    }

    private static bool TryMeasureShape(WindowState state, out ShapeEdges edges)
    {
        edges = default;
        if (!IsArrangedNormal(state) || !HasShapeBounds(state))
            return false;
        edges = ShapeEdges.Measure(state.Frame!, state.Work!);
        return true;
    }

    private static bool IsArrangedNormal(WindowState state) =>
        state.Show == SW_SHOWNORMAL && state.Arranged == true;

    private static bool HasShapeBounds(WindowState state) =>
        state.Frame is not null
        && state.Work is { width: >= 2, height: >= 2 }
        && state.Dpi is not (< 48 or > 768);

    private readonly record struct ShapeEdges(AxisEdges X, AxisEdges Y)
    {
        internal string? Side() =>
            X is { AtStart: true, EndsAtMid: true } ? "left"
            : X is { StartsAtMid: true, AtEnd: true } ? "right"
            : null;

        internal string? Height() =>
            Y is { AtStart: true, AtEnd: true } ? "half"
            : Y is { AtStart: true, EndsAtMid: true } ? "top"
            : Y is { StartsAtMid: true, AtEnd: true } ? "bottom"
            : null;

        internal static ShapeEdges Measure(MonitorBounds frame, MonitorBounds work) =>
            new(
                MeasureAxis((frame.x, frame.width), (work.x, work.width)),
                MeasureAxis((frame.y, frame.height), (work.y, work.height))
            );

        internal void Report(Action<WindowDiagnosticReason>? diagnostic)
        {
            if (diagnostic is null)
                return;
            ReportHorizontal(diagnostic);
            ReportVertical(diagnostic);
        }

        private void ReportHorizontal(Action<WindowDiagnosticReason> diagnostic)
        {
            if (X.AtStart)
                diagnostic(WindowDiagnosticReason.ShapeLeftEdge);
            if (X.AtEnd)
                diagnostic(WindowDiagnosticReason.ShapeRightEdge);
            if (X.EndsAtMid)
                diagnostic(WindowDiagnosticReason.ShapeLeftEndAtMid);
            if (X.StartsAtMid)
                diagnostic(WindowDiagnosticReason.ShapeRightStartAtMid);
        }

        private void ReportVertical(Action<WindowDiagnosticReason> diagnostic)
        {
            if (Y.AtStart)
                diagnostic(WindowDiagnosticReason.ShapeTop);
            if (Y.AtEnd)
                diagnostic(WindowDiagnosticReason.ShapeBottom);
            if (Y.StartsAtMid)
                diagnostic(WindowDiagnosticReason.ShapeMidStart);
            if (Y.EndsAtMid)
                diagnostic(WindowDiagnosticReason.ShapeMidEnd);
        }
    }

    private readonly record struct AxisEdges(
        bool AtStart,
        bool AtEnd,
        bool StartsAtMid,
        bool EndsAtMid
    );

    private static AxisEdges MeasureAxis(
        (int Start, int Length) frame,
        (int Start, int Length) work
    )
    {
        long end = (long)work.Start + work.Length;
        long mid = (long)work.Start + work.Length / 2;
        long frameEnd = (long)frame.Start + frame.Length;
        return new(
            Near((long)frame.Start - work.Start),
            Near(frameEnd - end),
            Near((long)frame.Start - mid),
            Near(frameEnd - mid)
        );
    }

    // Physical coordinate rounding only. Size-limited and free-ratio windows stay unknown.
    private static bool Near(long difference) => Math.Abs(difference) <= 1;

    internal static bool Compatible(WindowState a, WindowState b) =>
        a.HasCaption
        && b.HasCaption
        && a.Process == b.Process
        && a.DisplayLayout is not null
        && a.DisplayLayout == b.DisplayLayout
        && a.Monitor is not null
        && b.Monitor is not null;

    internal readonly record struct DragRelease(
        Point Point,
        MonitorBounds Monitor,
        MonitorBounds Work,
        long Age,
        bool Matched
    );

    internal static PlacementEvidence? Drag(
        WindowState before,
        WindowState after,
        DragRelease release,
        Action<WindowDiagnosticReason>? diagnostic = null
    )
    {
        string? shape = Shape(after, diagnostic);
        var rejection = DragRejection(before, after, release, shape);
        if (rejection is { } reason)
            return Reject(reason, diagnostic);
        int? tolerance = ReleaseTolerance(before, after);
        if (tolerance is null)
            return Reject(WindowDiagnosticReason.PlacementGeometryChanged, diagnostic);
        if (!MatchesRelease(release, shape!, tolerance.Value, diagnostic))
            return null;
        diagnostic?.Invoke(WindowDiagnosticReason.PlacementAccepted);
        return new(shape!, true, release.Age, before.Monitor != after.Monitor, after.Monitor);
    }

    private static PlacementEvidence? Reject(
        WindowDiagnosticReason reason,
        Action<WindowDiagnosticReason>? diagnostic
    )
    {
        diagnostic?.Invoke(reason);
        return null;
    }

    private static WindowDiagnosticReason? DragRejection(
        WindowState before,
        WindowState after,
        DragRelease release,
        string? shape
    )
    {
        if (!release.Matched)
            return WindowDiagnosticReason.PlacementInputUnmatched;
        if (!Compatible(before, after))
            return WindowDiagnosticReason.PlacementIncompatible;
        if (!ValidStart(before, after, shape))
            return WindowDiagnosticReason.PlacementStartInvalid;
        if (shape is null)
            return WindowDiagnosticReason.PlacementShapeUnknown;
        return ReleaseRejection(before, after, release);
    }

    private static bool ValidStart(WindowState before, WindowState after, string? shape)
    {
        string? initial = Shape(before);
        return before.Show is (SW_SHOWNORMAL or SW_SHOWMAXIMIZED)
            && before.Arranged is not null
            && (before.Arranged != true || initial is not null)
            && !SamePlacement(before, after, initial, shape);
    }

    private static bool SamePlacement(
        WindowState before,
        WindowState after,
        string? initial,
        string? shape
    ) => initial is not null && before.Monitor == after.Monitor && initial == shape;

    private static WindowDiagnosticReason? ReleaseRejection(
        WindowState before,
        WindowState after,
        DragRelease release
    )
    {
        if (after.Monitor != release.Monitor)
            return WindowDiagnosticReason.PlacementReleaseMonitorMismatch;
        if (after.Work != release.Work)
            return WindowDiagnosticReason.PlacementReleaseWorkMismatch;
        if (release.Age is < 0 or > 1000)
            return WindowDiagnosticReason.PlacementStartAgeInvalid;
        return ChangedOnSameMonitor(before, after)
            ? WindowDiagnosticReason.PlacementGeometryChanged
            : null;
    }

    private static bool ChangedOnSameMonitor(WindowState before, WindowState after) =>
        before.Monitor == after.Monitor && (before.Work != after.Work || before.Dpi != after.Dpi);

    private static bool MatchesRelease(
        DragRelease release,
        string shape,
        int tolerance,
        Action<WindowDiagnosticReason>? diagnostic
    )
    {
        long distance = SideDistance(release, shape);
        diagnostic?.Invoke(SideDistanceReason(distance));
        if (distance > tolerance)
            return false;
        var rejection = VerticalRejection(release, shape);
        if (rejection is null)
            return true;
        diagnostic?.Invoke(rejection.Value);
        return false;
    }

    // A direct side-edge release excludes the interior top Snap Layout selection area.
    private static long SideDistance(DragRelease release, string shape)
    {
        var work = release.Work;
        long edge = shape.StartsWith("left-") ? work.x : (long)work.x + work.width - 1;
        return Math.Abs((long)release.Point.X - edge);
    }

    private static WindowDiagnosticReason SideDistanceReason(long distance) =>
        distance switch
        {
            <= 2 => WindowDiagnosticReason.PlacementSideWithin2,
            <= 8 => WindowDiagnosticReason.PlacementSide3To8,
            <= 32 => WindowDiagnosticReason.PlacementSide9To32,
            _ => WindowDiagnosticReason.PlacementSideAbove32,
        };

    private static WindowDiagnosticReason? VerticalRejection(DragRelease release, string shape)
    {
        var work = release.Work;
        long y = release.Point.Y;
        if (y < work.y || y >= (long)work.y + work.height)
            return WindowDiagnosticReason.PlacementYOutside;
        long mid = (long)work.y + work.height / 2;
        return WrongVerticalHalf(shape, y >= mid)
            ? WindowDiagnosticReason.PlacementVerticalMismatch
            : null;
    }

    private static bool WrongVerticalHalf(string shape, bool bottom) =>
        bottom ? shape.EndsWith("-top") : shape.EndsWith("-bottom");
}
