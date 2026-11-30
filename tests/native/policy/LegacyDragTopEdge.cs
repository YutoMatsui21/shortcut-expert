internal sealed partial class CandidateTracker
{
    private bool ReachedTopEdge(DragTerminal terminal)
    {
        var release = terminal.Release!;
        long topGap = (long)release.Point.Y - release.Work.y;
        Diagnostic?.Invoke(TopGapReason(topGap));
        var tolerance = PlacementGeometry.ReleaseTolerance(
            terminal.Start.Before,
            terminal.After,
            2
        );
        if (tolerance is null)
        {
            Diagnostic?.Invoke(WindowDiagnosticReason.MaxDockThresholdChanged);
            return false;
        }
        if (!WithinHorizontalWorkArea(release))
        {
            Diagnostic?.Invoke(WindowDiagnosticReason.MaxReleaseXOutside);
            return false;
        }
        return topGap >= 0 && topGap <= tolerance.Value;
    }

    private static bool WithinHorizontalWorkArea(DragRelease release) =>
        release.Point.X >= release.Work.x
        && (long)release.Point.X < (long)release.Work.x + release.Work.width;

    private static WindowDiagnosticReason TopGapReason(long topGap) =>
        topGap switch
        {
            < 0 => WindowDiagnosticReason.MaxReleaseYBeforeTop,
            <= 2 => WindowDiagnosticReason.MaxReleaseTopWithin2,
            <= 8 => WindowDiagnosticReason.MaxReleaseTop3To8,
            <= 32 => WindowDiagnosticReason.MaxReleaseTop9To32,
            <= 64 => WindowDiagnosticReason.MaxReleaseTop33To64,
            _ => WindowDiagnosticReason.MaxReleaseTopAbove64,
        };
}
