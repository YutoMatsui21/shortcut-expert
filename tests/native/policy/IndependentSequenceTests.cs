using System.Text.Json;
using static NativeMethods;

internal static partial class Program
{
    private enum SequenceScenario
    {
        Valid,
        UnknownArranged,
        CaptionlessResult,
        CaptionlessStart,
        Unreleased,
        WinHeld,
        Cancel,
        Injected,
        InjectedRelease,
        Foreign,
        Process,
        Layout,
        Expired,
        Boundary,
        Duplicate,
        Reset,
        Stop,
        Repeat,
        Return,
        Unknown,
        Captionless,
        Quarter,
        Max,
        DelayedMax,
        DelayedMaxStalePress,
        DelayedMaxReordered,
        DelayedBottom,
        DelayedPlacementAfterMax,
        DelayedQuarter,
        TransientMax,
        DualWin,
        Work,
        Dpi,
        LastExpired,
    }

    private static List<object> IndependentSequenceTests()
    {
        RetainedWindowOperationTests();
        IndependentAsyncLifetimeTests();
        var samples = new List<object>();
        CheckIndependentMaxCases(samples);
        CheckIndependentMoveCases(samples);
        CheckIndependentSeriesCases(samples);
        return samples;
    }

    private static void CheckIndependentMaxCases(List<object> samples)
    {
        foreach (
            var (label, mode) in new[]
            {
                ("valid", SequenceScenario.Valid),
                ("unknown-arranged", SequenceScenario.UnknownArranged),
                ("captionless-result", SequenceScenario.CaptionlessResult),
                ("captionless-start", SequenceScenario.CaptionlessStart),
                ("unreleased", SequenceScenario.Unreleased),
                ("win-held", SequenceScenario.WinHeld),
                ("cancel", SequenceScenario.Cancel),
                ("injected", SequenceScenario.Injected),
                ("injected-release", SequenceScenario.InjectedRelease),
                ("foreign", SequenceScenario.Foreign),
                ("process", SequenceScenario.Process),
                ("layout", SequenceScenario.Layout),
                ("expired", SequenceScenario.Expired),
                ("boundary", SequenceScenario.Boundary),
                ("duplicate", SequenceScenario.Duplicate),
                ("reset", SequenceScenario.Reset),
                ("stop", SequenceScenario.Stop),
            }
        )
            Check("independent WinUp lifecycle " + label, () => CheckIndependentMax(mode, samples));
    }

    private static void CheckIndependentMoveCases(List<object> samples)
    {
        foreach (
            var (label, mode) in new[]
            {
                ("valid", SequenceScenario.Valid),
                ("repeat", SequenceScenario.Repeat),
                ("unreleased", SequenceScenario.Unreleased),
                ("return", SequenceScenario.Return),
                ("unknown", SequenceScenario.Unknown),
                ("layout", SequenceScenario.Layout),
                ("process", SequenceScenario.Process),
                ("captionless", SequenceScenario.Captionless),
                ("expired", SequenceScenario.Expired),
                ("duplicate", SequenceScenario.Duplicate),
            }
        )
            Check("independent monitor chord " + label, () => CheckIndependentMove(mode, samples));
    }

    private static void CheckIndependentSeriesCases(List<object> samples)
    {
        foreach (
            var (label, mode) in new[]
            {
                ("quarter", SequenceScenario.Quarter),
                ("max", SequenceScenario.Max),
                ("delayed-max", SequenceScenario.DelayedMax),
                ("delayed-max-stale-press", SequenceScenario.DelayedMaxStalePress),
                ("delayed-max-reordered", SequenceScenario.DelayedMaxReordered),
                ("delayed-bottom", SequenceScenario.DelayedBottom),
                ("delayed-placement-after-max", SequenceScenario.DelayedPlacementAfterMax),
                ("delayed-quarter", SequenceScenario.DelayedQuarter),
                ("transient-max", SequenceScenario.TransientMax),
                ("dual-win", SequenceScenario.DualWin),
                ("unreleased", SequenceScenario.Unreleased),
                ("cancel", SequenceScenario.Cancel),
                ("injected", SequenceScenario.Injected),
                ("process", SequenceScenario.Process),
                ("layout", SequenceScenario.Layout),
                ("work", SequenceScenario.Work),
                ("dpi", SequenceScenario.Dpi),
                ("expired", SequenceScenario.Expired),
                ("last-expired", SequenceScenario.LastExpired),
                ("duplicate", SequenceScenario.Duplicate),
            }
        )
            Check("independent held series " + label, () => CheckIndependentSeries(mode, samples));
    }

    private static void AddIndependentSample(
        List<object> samples,
        IndependentRouterFixture f,
        string expected,
        string origin = "key"
    )
    {
        Equal(1, f.Output.Count);
        samples.Add(
            new
            {
                line = JsonSerializer.Serialize((CandidateEnvelope)f.Output.Single()),
                expected = expected.Split(','),
                origin,
            }
        );
    }

    private static void CheckIndependentMax(SequenceScenario mode, List<object> samples)
    {
        var f = new IndependentRouterFixture();
        var before = MaxInputSnapshot(mode);
        var after = before with
        {
            Show = SW_SHOWMAXIMIZED,
            HasCaption = mode != SequenceScenario.CaptionlessResult,
        };
        f.Press(null, VK_LWIN, 0);
        f.Press(
            before,
            VK_UP,
            10,
            new(Flags: mode == SequenceScenario.Injected ? LLKHF_INJECTED : 0)
        );
        f.State(after, 20);
        Equal(0, f.Output.Count);
        CancelIndependentMax(f, mode);
        ReleaseIndependentMax(f, mode);
        after = MutateSeriesResult(after, mode);
        long at =
            mode == SequenceScenario.Expired ? 1011
            : mode == SequenceScenario.Boundary ? 1010
            : 50;
        f.Result(after, at, mode == SequenceScenario.InjectedRelease);
        f.State(after, at + 1);
        bool valid =
            mode
            is SequenceScenario.Valid
                or SequenceScenario.UnknownArranged
                or SequenceScenario.CaptionlessResult
                or SequenceScenario.CaptionlessStart
                or SequenceScenario.Boundary
                or SequenceScenario.Duplicate;
        if (valid)
            AddIndependentSample(samples, f, "W03");
        else
            Equal(0, f.Output.Count);
    }

    private static WindowState MaxInputSnapshot(SequenceScenario mode) =>
        mode switch
        {
            SequenceScenario.UnknownArranged => IndependentNormal() with { Arranged = null },
            SequenceScenario.CaptionlessStart => IndependentNormal() with { HasCaption = false },
            _ => IndependentNormal(),
        };

    private static void CancelIndependentMax(IndependentRouterFixture f, SequenceScenario mode)
    {
        switch (mode)
        {
            case SequenceScenario.Cancel:
                f.Tracker.ClearInput();
                break;
            case SequenceScenario.Reset:
                f.Tracker.Reset(1);
                f.Router.Reset(1);
                break;
            case SequenceScenario.Stop:
                f.Session.Stop();
                f.Router.Stop();
                break;
            case SequenceScenario.Foreign:
                f.Router.Dispatch(new ObservedEvent(ObservedKind.Foreground, 1, 12, 25));
                break;
        }
    }

    private static void ReleaseIndependentMax(IndependentRouterFixture f, SequenceScenario mode)
    {
        if (mode == SequenceScenario.Unreleased)
            return;
        f.Release(VK_UP, 30);
        if (mode != SequenceScenario.WinHeld)
            f.Release(VK_LWIN, 40);
    }

    private static void CheckIndependentMove(SequenceScenario mode, List<object> samples)
    {
        var f = new IndependentRouterFixture();
        var before = IndependentNormal();
        var after = before with
        {
            Monitor = new(1920, 0, 1920, 1080),
            Work = new(1920, 0, 1920, 1040),
        };
        f.Press(null, VK_LWIN, 0);
        f.Press(before, VK_RIGHT, 10, new(Shift: true));
        f.State(after, 20);
        Equal(0, f.Output.Count);
        if (mode == SequenceScenario.Repeat)
            f.Press(after, VK_RIGHT, 30, new(Shift: true));
        if (mode != SequenceScenario.Unreleased)
            f.Release(VK_RIGHT, 40);
        after = MutateMonitorResult(before, after, mode);
        long at = mode == SequenceScenario.Expired ? 1011 : 50;
        f.Result(after, at);
        f.Result(after, at + 1);
        bool valid =
            mode is SequenceScenario.Valid or SequenceScenario.Repeat or SequenceScenario.Duplicate;
        if (valid)
            AddIndependentSample(samples, f, "W02");
        else
            Equal(0, f.Output.Count);
    }

    private static WindowState MutateMonitorResult(
        WindowState before,
        WindowState after,
        SequenceScenario mode
    ) =>
        mode switch
        {
            SequenceScenario.Return => before,
            SequenceScenario.Unknown => after with { Monitor = null },
            SequenceScenario.Captionless => after with { HasCaption = false },
            _ => MutateSeriesResult(after, mode),
        };
}
