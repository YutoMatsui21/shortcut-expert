using static NativeMethods;

internal static partial class Program
{
    private sealed record SeriesSnapshots(
        WindowState Before,
        WindowState Half,
        WindowState Quarter
    );

    private static void CheckIndependentSeries(SequenceScenario mode, List<object> samples)
    {
        var f = new IndependentRouterFixture();
        var states = BeginIndependentSeries(f, mode);
        var after = ApplyFinalSeriesInput(f, states, mode);
        if (mode == SequenceScenario.Cancel)
            f.Tracker.ClearInput();
        after = MutateSeriesResult(after, mode);
        ReleaseIndependentSeries(f, after, mode);
        ConfirmSeriesTerminal(f, states, after, mode);
        string? expected = ExpectedSeriesOperation(mode);
        if (expected is null)
            Equal(0, f.Output.Count);
        else
            AddIndependentSample(samples, f, expected);
    }

    private static void ConfirmSeriesTerminal(
        IndependentRouterFixture f,
        SeriesSnapshots states,
        WindowState after,
        SequenceScenario mode
    )
    {
        long at =
            mode == SequenceScenario.Expired ? 15011
            : mode == SequenceScenario.LastExpired ? 1031
            : 90;
        if (EarlySeriesSnapshot(states, mode) is { } early)
        {
            f.Result(early, at);
            Equal(0, f.Output.Count);
            f.State(after, at + 20);
        }
        else
            f.Result(after, at);
        f.Result(after, at + 21);
    }

    private static SeriesSnapshots BeginIndependentSeries(
        IndependentRouterFixture f,
        SequenceScenario mode
    )
    {
        var before = IndependentNormal();
        var half = before with { Arranged = true, Frame = new(0, 0, 960, 1040) };
        var quarter = half with { Frame = new(0, 0, 960, 520) };
        f.Press(null, VK_LWIN, 0);
        if (mode == SequenceScenario.DualWin)
            f.Press(null, VK_RWIN, 1);
        f.Press(before, VK_LEFT, 10);
        f.Release(VK_LEFT, 20);
        f.State(half, 25);
        Equal(0, f.Output.Count);
        f.Press(
            half,
            VK_UP,
            30,
            new(Flags: mode == SequenceScenario.Injected ? LLKHF_INJECTED : 0)
        );
        f.Release(VK_UP, 40);
        f.State(HasStaleQuarterEvidence(mode) ? half : quarter, 45);
        Equal(0, f.Output.Count);
        return new(before, half, quarter);
    }

    private static readonly HashSet<SequenceScenario> MaximizeSeriesScenarios =
    [
        SequenceScenario.Max,
        SequenceScenario.DelayedMax,
        SequenceScenario.TransientMax,
        SequenceScenario.DelayedMaxStalePress,
        SequenceScenario.DelayedMaxReordered,
    ];

    private static bool HasStaleQuarterEvidence(SequenceScenario mode) =>
        mode is SequenceScenario.DelayedMaxStalePress or SequenceScenario.DelayedMaxReordered;

    private static WindowState ApplyFinalSeriesInput(
        IndependentRouterFixture f,
        SeriesSnapshots states,
        SequenceScenario mode
    )
    {
        if (MaximizeSeriesScenarios.Contains(mode))
            return ApplyFinalMaximizeInput(f, states, mode);
        if (mode == SequenceScenario.DelayedBottom)
        {
            f.Press(states.Half, VK_DOWN, 50);
            f.Release(VK_DOWN, 60);
            return states.Quarter with { Frame = new(0, 520, 960, 520) };
        }
        if (mode == SequenceScenario.DelayedPlacementAfterMax)
        {
            f.Press(states.Quarter, VK_RIGHT, 50);
            f.Release(VK_RIGHT, 60);
            return states.Quarter with { Frame = new(960, 0, 960, 520) };
        }
        return states.Quarter;
    }

    private static WindowState ApplyFinalMaximizeInput(
        IndependentRouterFixture f,
        SeriesSnapshots states,
        SequenceScenario mode
    )
    {
        if (mode == SequenceScenario.DelayedMaxReordered)
        {
            f.Press(states.Half, VK_LEFT, 46);
            f.Release(VK_LEFT, 47);
        }
        f.Press(HasStaleQuarterEvidence(mode) ? states.Half : states.Quarter, VK_UP, 50);
        f.Release(VK_UP, 60);
        return states.Before with { Show = SW_SHOWMAXIMIZED };
    }

    private static WindowState MutateSeriesResult(WindowState after, SequenceScenario mode) =>
        mode switch
        {
            SequenceScenario.Process => after with { Process = 8 },
            SequenceScenario.Layout => after with { DisplayLayout = "changed" },
            SequenceScenario.Work => after with { Work = new(0, 0, 1920, 1000) },
            SequenceScenario.Dpi => after with { Dpi = 144 },
            _ => after,
        };

    private static void ReleaseIndependentSeries(
        IndependentRouterFixture f,
        WindowState after,
        SequenceScenario mode
    )
    {
        if (mode != SequenceScenario.Unreleased)
            f.Release(VK_LWIN, 70);
        if (mode != SequenceScenario.DualWin)
            return;
        f.Result(after, 75);
        Equal(0, f.Output.Count);
        f.Release(VK_RWIN, 80);
    }

    private static readonly HashSet<SequenceScenario> QuarterBeforeFinalResult =
    [
        SequenceScenario.DelayedMax,
        SequenceScenario.DelayedMaxStalePress,
        SequenceScenario.DelayedMaxReordered,
        SequenceScenario.DelayedBottom,
    ];

    private static WindowState? EarlySeriesSnapshot(SeriesSnapshots states, SequenceScenario mode)
    {
        if (QuarterBeforeFinalResult.Contains(mode))
            return states.Quarter;
        return mode switch
        {
            SequenceScenario.DelayedQuarter => states.Half,
            SequenceScenario.TransientMax => states.Before,
            SequenceScenario.DelayedPlacementAfterMax => states.Before with
            {
                Show = SW_SHOWMAXIMIZED,
            },
            _ => null,
        };
    }

    private static readonly HashSet<SequenceScenario> PlacementSeriesScenarios =
    [
        SequenceScenario.Quarter,
        SequenceScenario.DelayedQuarter,
        SequenceScenario.DelayedBottom,
        SequenceScenario.DelayedPlacementAfterMax,
        SequenceScenario.DualWin,
        SequenceScenario.Duplicate,
    ];

    private static string? ExpectedSeriesOperation(SequenceScenario mode)
    {
        if (MaximizeSeriesScenarios.Contains(mode))
            return "W03";
        return PlacementSeriesScenarios.Contains(mode) ? "W07" : null;
    }
}
