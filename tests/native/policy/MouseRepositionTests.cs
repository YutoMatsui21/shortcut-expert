using static NativeMethods;

internal static partial class Program
{
    private static void CheckMouseReposition(List<object> placementSamples)
    {
        var start = normal with
        {
            Monitor = new(0, 0, 1920, 1080),
            Work = new(0, 0, 1920, 1040),
            Dpi = 96,
            DisplayLayout = "stable",
            Frame = new(960, 0, 960, 1040),
            Arranged = true,
        };
        foreach (string operation in new[] { "max", "half", "quarter" })
        foreach (
            string mode in new[]
            {
                "valid",
                "same",
                "unknown",
                "unknown-arranged",
                "resize",
                "custom-resize",
                "cancel",
                "late-end-after-cancel",
                "layout",
                "process",
                "release",
                "expired",
                "foreground",
                "no-start",
                "no-press",
                "injected",
                "release-work",
                "work-change",
                "dpi-change",
                "mixed-dpi",
                "duplicate",
            }
        )
            Check(
                $"production reposition {operation}/{mode}",
                () => CheckRepositionCase(start, new(operation, mode), placementSamples)
            );
    }

    private readonly record struct RepositionCase(string Operation, string Mode);

    private static void CheckRepositionCase(
        WindowState start,
        RepositionCase test,
        List<object> placementSamples
    )
    {
        var snapshots = RepositionSnapshots(start, test);
        var tracker = Tracker();
        PressReposition(tracker, snapshots.Before, test);
        ReplayRepositionDrag(tracker, snapshots, test);
        var result = tracker.FinishMove(
            new(0, 11, 500, snapshots.After, test.Mode == "foreground" ? 12 : 11, "2026-10-28")
        );
        AssertRepositionResult(test, result);
        if (test.Mode == "duplicate")
            Equal<object?>(
                null,
                tracker.FinishMove(new(0, 11, 600, snapshots.After, 11, "2026-11-07"))
            );
        RecordRepositionResult(placementSamples, test, result);
    }

    private static void PressReposition(
        CandidateTracker tracker,
        WindowState before,
        RepositionCase test
    )
    {
        var mode = test.Mode;
        if (mode != "no-press")
            tracker.Mouse(
                new(
                    0,
                    11,
                    0,
                    before,
                    mode == "resize" ? 10
                        : mode == "custom-resize" ? 1
                        : HTCAPTION,
                    default,
                    500,
                    mode == "injected" ? 1u : 0u,
                    false,
                    true
                )
            );
    }

    private static void ReplayRepositionDrag(
        CandidateTracker tracker,
        (WindowState Before, WindowState After) snapshots,
        RepositionCase test
    )
    {
        var mode = test.Mode;
        if (mode != "no-start")
            tracker.MoveStart(11, mode == "expired" ? 1001 : 100);
        if (mode == "cancel")
            tracker.Key(new(0, 11, 200, null, 0x1b, false, false, 0));
        ReleaseReposition(tracker, snapshots, test);
        if (mode == "late-end-after-cancel")
            tracker.ClearInput();
    }

    private static void ReleaseReposition(
        CandidateTracker tracker,
        (WindowState Before, WindowState After) snapshots,
        RepositionCase test
    )
    {
        var (operation, mode) = test;
        var (before, after) = snapshots;
        if (mode != "release")
            tracker.MouseReleased(
                new Point
                {
                    X =
                        operation == "max" ? 2800
                        : operation == "half" ? 0
                        : 1919,
                    Y = 0,
                },
                after.Monitor,
                mode == "release-work" ? before.Work! with { height = 900 } : after.Work,
                0
            );
    }

    private static void AssertRepositionResult(RepositionCase test, object? result)
    {
        var (operation, mode) = test;
        bool accepted =
            mode is "valid" or "duplicate"
            || operation == "max"
                && mode
                    is "unknown"
                        or "unknown-arranged"
                        or "mixed-dpi"
                        or "dpi-change"
                        or "work-change";
        Equal(
            accepted
                ? operation == "max"
                    ? "W02"
                    : operation == "half"
                        ? "W06"
                        : "W07"
                : "",
            string.Join(',', MouseDetectionShadow.CurrentOperations(result))
        );
    }

    private static void RecordRepositionResult(
        List<object> placementSamples,
        RepositionCase test,
        object? result
    )
    {
        if (result is PlacementResult placement)
        {
            int id = 1000 + placementSamples.Count;
            placementSamples.Add(
                new
                {
                    candidate = new CandidateEnvelope(
                        "candidate",
                        2,
                        1,
                        id,
                        id,
                        "2026-10-28",
                        "mouse",
                        "caption-edge-drag",
                        false,
                        false,
                        placement.Evidence
                    ),
                    expected = test.Operation == "half" ? "W06" : "W07",
                }
            );
        }
        if (result is WindowCandidate c)
        {
            int id = 2000 + monitorMoveSamples.Count;
            monitorMoveSamples.Add(
                new { candidate = CandidateProtocol.V2(c, id, id), expected = "W02" }
            );
        }
    }
}
