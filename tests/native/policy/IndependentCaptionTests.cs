using static NativeMethods;

internal static partial class Program
{
    private static void IndependentCaptionTests()
    {
        foreach (int hit in new[] { HTMAXBUTTON, HTMINBUTTON, 1 })
        foreach (bool unknownArranged in new[] { false, true })
        foreach (
            string mode in new[]
            {
                "valid",
                "no-activation",
                "state-before-release",
                "no-release",
                "injected",
                "foreign",
                "wrong-process",
                "expired",
                "cancel",
                "no-state",
            }
        )
            Check(
                $"independent caption compatibility {hit}/{unknownArranged}/{mode}",
                () => CheckCaptionCompatibility(hit, unknownArranged, mode)
            );
    }

    private static void CheckCaptionCompatibility(int hit, bool unknownArranged, string mode)
    {
        var legacy = ReplayCaption(hit, unknownArranged, mode, false);
        var migrated = ReplayCaption(hit, unknownArranged, mode, true);
        Equal(legacy is null, migrated is null);
        if (
            legacy?.evidence is CaptionClickEvidence prior
            && migrated?.evidence is IndependentResultsEvidence current
        )
        {
            Equal(prior.switched, current.results.OfType<IndependentSwitchProof>().Any());
            Equal(
                prior.terminal == "maximized",
                current
                    .results.OfType<IndependentStateProof>()
                    .Any(p => p.action == IndependentStateAction.Maximize)
            );
            Equal(
                prior.terminal == "minimized",
                current
                    .results.OfType<IndependentStateProof>()
                    .Any(p => p.action == IndependentStateAction.Minimize)
            );
        }
        if (mode == "valid" && migrated is not null)
            independentMouseSamples.Add(
                new
                {
                    line = System.Text.Json.JsonSerializer.Serialize(migrated),
                    expected = new[] { "W01", hit == HTMINBUTTON ? "W04" : "W03" },
                    origin = "mouse",
                }
            );
    }

    private static CandidateEnvelope? ReplayCaption(
        int hit,
        bool unknownArranged,
        string mode,
        bool migrate
    )
    {
        var before = normal with
        {
            Arranged = unknownArranged ? null : false,
            Monitor = new(0, 0, 1920, 1080),
        };
        var after = before with { Show = hit == HTMINBUTTON ? SW_SHOWMINIMIZED : SW_SHOWMAXIMIZED };
        var output = new List<object>();
        var sink = new CandidateSink(output.Add);
        sink.Start(1, 2);
        var session = new DetectionSession();
        session.Start(1);
        var adapter = new CaptionClickResultAdapter(session, sink);
        adapter.Start(1);
        var router = new DetectionRouter();
        router.Reset(1);
        adapter.Register(router);
        var policy = new InactiveCaptionPolicy();
        Equal(
            true,
            policy.Start(new(new(11, before, 0, 1), hit, default, 100), new(true, true, false))
        );
        if (migrate)
            router.Dispatch(new CaptionPressEvent(1, policy.PressFacts!, "2026-11-15"));
        ReplayCaptionEvents(policy, after, mode);
        if (mode == "wrong-process")
            after = after with { Process = 8 };
        if (mode == "cancel")
        {
            policy.Cancel();
            adapter.Cancel();
        }
        if (mode == "no-state")
            after = before;
        long at = mode == "expired" ? 751 : 510;
        PublishCaptionReplay(policy, router, sink, new(after, at, migrate));
        Equal(true, output.Count <= 1);
        return output.Cast<CandidateEnvelope>().SingleOrDefault();
    }

    private static void ReplayCaptionEvents(
        InactiveCaptionPolicy policy,
        WindowState after,
        string mode
    )
    {
        if (mode != "no-activation")
            policy.Foreground(new(11, 11, 110));
        if (mode == "state-before-release")
            policy.State(new(after, 90));
        if (mode != "no-release")
            policy.Mouse(
                new(WM_LBUTTONUP, default, mode == "injected" ? 1u : 0u, false),
                new(11, 7, 100)
            );
        if (mode != "no-state")
            policy.State(new(after, 150));
        if (mode == "foreign")
            policy.Foreground(new(12, 12, 160));
    }

    private sealed record CaptionReplayResult(WindowState After, long At, bool Migrate);

    private static void PublishCaptionReplay(
        InactiveCaptionPolicy policy,
        DetectionRouter router,
        CandidateSink sink,
        CaptionReplayResult result
    )
    {
        if (result.Migrate)
        {
            var facts = policy.PollFacts(new(result.After, result.At));
            if (facts is not null)
            {
                router.Dispatch(new CaptionResultEvent(1, facts));
                router.Dispatch(new CaptionResultEvent(1, facts));
            }
        }
        else if (policy.Poll(result.After, result.At) is { } candidate)
            sink.CaptionClick(new(1, candidate.Transaction, "2026-11-15"), candidate.Evidence);
    }
}
