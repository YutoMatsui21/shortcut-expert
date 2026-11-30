using static NativeMethods;

internal static partial class Program
{
    private static readonly List<object> independentMouseSamples = new();

    private static void IndependentInputTests()
    {
        Check("independent detector registration", IndependentDetectorRegistration);
        IndependentHalfTests();
        IndependentCaptionTests();
        IndependentSwitchTests();
        IndependentReductionTests();
        IndependentReductionSeriesTests();
        foreach (var (mode, label) in inputScenarios)
            Check("independent input " + label, () => IndependentInputCase(mode));
    }

    private enum InputScenario
    {
        KeyMove,
        KeyMax,
        KeyQuarter,
        KeyHalf,
        Click,
        DoubleClick,
        Fallback,
        NoRelease,
        Injected,
        Foreign,
        Cancel,
        Expired,
    }

    private static readonly (InputScenario Mode, string Label)[] inputScenarios =
    [
        (InputScenario.KeyMove, "key-move"),
        (InputScenario.KeyMax, "key-max"),
        (InputScenario.KeyQuarter, "key-quarter"),
        (InputScenario.KeyHalf, "key-half"),
        (InputScenario.Click, "click"),
        (InputScenario.DoubleClick, "double-click"),
        (InputScenario.Fallback, "fallback"),
        (InputScenario.NoRelease, "no-release"),
        (InputScenario.Injected, "injected"),
        (InputScenario.Foreign, "foreign"),
        (InputScenario.Cancel, "cancel"),
        (InputScenario.Expired, "expired"),
    ];

    private static void IndependentInputCase(InputScenario mode)
    {
        var before = IndependentNormal() with { HorizontalPair = false, TwoDisplayPair = false };
        var f = new IndependentRouterFixture();
        if (IsKeyScenario(mode))
            ReplayIndependentKey(f, before, mode);
        else
            ReplayIndependentMouse(f, before, mode);
        AssertIndependentInput(f, mode);
    }

    private static bool IsKeyScenario(InputScenario mode) =>
        mode
            is InputScenario.KeyMove
                or InputScenario.KeyMax
                or InputScenario.KeyQuarter
                or InputScenario.KeyHalf;

    private static void ReplayIndependentKey(
        IndependentRouterFixture f,
        WindowState before,
        InputScenario mode
    )
    {
        f.Press(null, VK_LWIN, 0);
        uint key = mode == InputScenario.KeyMax ? (uint)VK_UP : VK_LEFT;
        f.Press(before, key, 10, new(Shift: mode == InputScenario.KeyMove));
        var after = IndependentKeyResult(before, mode);
        f.Release(key, 20);
        if (mode == InputScenario.KeyQuarter)
        {
            f.Press(after, VK_UP, 30);
            after = after with { Frame = new(0, 0, 960, 520) };
            f.Release(VK_UP, 40);
        }
        f.State(after, 50);
        Equal(mode == InputScenario.KeyMove ? 1 : 0, f.Output.Count);
        f.Release(VK_LWIN, 60);
        f.Result(after, 70);
    }

    private static WindowState IndependentKeyResult(WindowState before, InputScenario mode) =>
        mode switch
        {
            InputScenario.KeyMove => before with
            {
                Monitor = new(1920, 0, 1920, 1080),
                Work = new(1920, 0, 1920, 1040),
            },
            InputScenario.KeyQuarter or InputScenario.KeyHalf => before with
            {
                Arranged = true,
                Frame = new(0, 0, 960, 1040),
            },
            _ => before with { Show = SW_SHOWMAXIMIZED },
        };

    private static void ReplayIndependentMouse(
        IndependentRouterFixture f,
        WindowState before,
        InputScenario mode
    )
    {
        var after = before with { Show = SW_SHOWMAXIMIZED };
        int hit = IndependentMouseHit(mode);
        if (mode == InputScenario.DoubleClick)
            f.Router.Dispatch(
                new MousePressEvent(1, 11, 0, before, hit, default, 500, 0, false, true)
            );
        f.Router.Dispatch(
            new MousePressEvent(
                1,
                11,
                10,
                before,
                hit,
                default,
                500,
                mode == InputScenario.Injected ? LLMHF_INJECTED : 0,
                false,
                true
            )
        );
        FinishIndependentMouse(f, before, after, mode);
    }

    private static int IndependentMouseHit(InputScenario mode) =>
        mode switch
        {
            InputScenario.Fallback => 1,
            InputScenario.DoubleClick => HTCAPTION,
            _ => HTMAXBUTTON,
        };

    private static void FinishIndependentMouse(
        IndependentRouterFixture f,
        WindowState before,
        WindowState after,
        InputScenario mode
    )
    {
        f.State(after, 20);
        Equal(0, f.Output.Count);
        if (mode == InputScenario.Cancel)
            f.Tracker.ClearInput();
        if (mode != InputScenario.NoRelease)
            f.Router.Dispatch(
                new MouseReleaseEvent(1, 30, default, before.Monitor, before.Work, 0, null, null)
            );
        f.State(
            after,
            mode == InputScenario.Expired ? 1011 : 40,
            foreground: mode == InputScenario.Foreign ? 12 : 11
        );
    }

    private static void AssertIndependentInput(IndependentRouterFixture f, InputScenario mode)
    {
        bool valid = ValidIndependentInput(mode);
        Equal(valid ? 1 : 0, f.Output.Count);
        if (!valid)
            return;
        var envelope = (CandidateEnvelope)f.Output.Single();
        string operation = IndependentOperation(mode);
        independentMouseSamples.Add(
            new
            {
                line = System.Text.Json.JsonSerializer.Serialize(envelope),
                expected = new[] { operation },
                origin = IsKeyScenario(mode) ? "key" : "mouse",
            }
        );
        var proofs = ((IndependentResultsEvidence)envelope.evidence).results;
        Equal(1, proofs.Count);
        Equal(true, ProofMatchesOperation(proofs[0], operation));
    }

    private static bool ValidIndependentInput(InputScenario mode) =>
        mode
            is not (
                InputScenario.NoRelease
                or InputScenario.Injected
                or InputScenario.Foreign
                or InputScenario.Cancel
                or InputScenario.Expired
            );

    private static string IndependentOperation(InputScenario mode) =>
        mode switch
        {
            InputScenario.KeyMove => "W02",
            InputScenario.KeyQuarter => "W07",
            InputScenario.KeyHalf => "W06",
            _ => "W03",
        };

    private static bool ProofMatchesOperation(IndependentProof proof, string operation) =>
        operation switch
        {
            "W02" => proof is IndependentMonitorMoveProof,
            "W06" or "W07" => proof is IndependentPlacementProof,
            _ => proof is IndependentStateProof,
        };
}
