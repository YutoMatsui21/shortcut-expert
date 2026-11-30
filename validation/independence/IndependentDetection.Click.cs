using static NativeMethods;

internal static partial class IndependentDetection
{
    internal sealed record Click(
        Identity Id,
        int Hit = HTMAXBUTTON,
        bool Switched = true,
        uint Final = SW_SHOWMAXIMIZED,
        bool StateSeen = true,
        bool Eligible = true,
        bool Physical = true,
        bool Modifiers = false,
        int Motion = 0,
        long ReleaseAt = 100,
        nint ReleaseTarget = 11,
        uint ReleaseProcess = 7,
        uint FinalProcess = 7,
        uint ForegroundTick = 110,
        bool ForeignAfter = false,
        bool DragStarted = false,
        long PollAt = 510,
        bool Released = true,
        bool Cancelled = false,
        uint Initial = SW_SHOWNORMAL,
        bool ForeignBeforeState = false
    );

    // Shared click facts retain chronology. Foreign foreground is tolerated only after
    // a matching minimization state. This is semantic cancellation, not mere fan-out.
    private static bool Activated(Click g) =>
        g.Switched && unchecked((int)(g.ForegroundTick - 100)) is >= 0 and <= 500;

    private static bool Fallback(Click g) => g.Hit is 1 or 0 or -1;

    private static bool ClickLive(Click g) =>
        EligiblePress(g) && UninterruptedClick(g) && MatchingRelease(g) && ValidClickResult(g);

    private static bool EligiblePress(Click g) =>
        g is { Eligible: true, Physical: true, Modifiers: false }
        && g.Initial is SW_SHOWNORMAL or SW_SHOWMAXIMIZED
        && !MaximizeFromMaximized(g)
        && AllowedHit(g);

    private static bool MaximizeFromMaximized(Click g) =>
        g is { Hit: HTMAXBUTTON, Initial: not SW_SHOWNORMAL };

    private static bool AllowedHit(Click g) => Fallback(g) || g.Hit is HTMAXBUTTON or HTMINBUTTON;

    private static bool UninterruptedClick(Click g) =>
        g is { Cancelled: false, DragStarted: false, Motion: <= 4 };

    private static bool MatchingRelease(Click g) =>
        g is { Released: true, ReleaseAt: >= 0 and <= 500 }
        && g.ReleaseTarget == g.Id.Target
        && g.ReleaseProcess == Start.Process;

    private static bool ValidClickResult(Click g) =>
        g.FinalProcess == Start.Process
        && g.PollAt is >= 500 and <= 750
        && !g.ForeignBeforeState
        && (!g.ForeignAfter || CanLeaveAfterMinimize(g));

    private static bool CanLeaveAfterMinimize(Click g) =>
        g is { StateSeen: true, Final: SW_SHOWMINIMIZED } && MinimizeHit(g);

    private static bool MinimizeHit(Click g) => Fallback(g) || g.Hit == HTMINBUTTON;

    private static Part? Switch(Click g) => ClickLive(g) && Activated(g) ? new(g.Id, "W01") : null;

    private static Part? CaptionMax(Click g) =>
        ClickLive(g)
        && g.StateSeen
        && g.Initial == SW_SHOWNORMAL
        && g.Final == SW_SHOWMAXIMIZED
        && (Fallback(g) || g.Hit == HTMAXBUTTON)
        && (!Fallback(g) || Activated(g))
            ? new(g.Id, "W03")
            : null;

    private static Part? CaptionMin(Click g) =>
        ClickLive(g)
        && g.StateSeen
        && g.Final == SW_SHOWMINIMIZED
        && MinimizeHit(g)
        && (!Fallback(g) || Activated(g))
            ? new(g.Id, "W04")
            : null;

    private static readonly Func<Click, Part?>[] ClickDetectors = [Switch, CaptionMax, CaptionMin];

    private static CandidateEnvelope? Compose(Click g, Part?[] parts)
    {
        var ids = Bundle(g.Id, parts);
        if (ids.Length == 0)
            return null;
        return Capture(wire =>
            wire.CaptionClick(
                g.Id.Generation,
                g.Id.Input,
                Date,
                new(CaptionState(ids), ids.Contains("W01"), true, true, 500, Start.Monitor)
            )
        );
    }

    private static string? CaptionState(string[] ids) =>
        ids.Contains("W03") ? "maximized"
        : ids.Contains("W04") ? "minimized"
        : null;

    private static CandidateEnvelope? Baseline(Click g)
    {
        var policy = new InactiveCaptionPolicy();
        var before = Start with { Show = g.Initial };
        BeginClickReplay(policy, g, before);
        var after = before with { Show = g.Final, Process = g.FinalProcess };
        ReplayClickResult(policy, g, after);
        Require(policy.Poll(after, 499) is null, "caption not published early");
        var result = policy.Poll(after, g.PollAt);
        Require(policy.Poll(after, 751) is null, "caption at most once");
        if (result is not { } completed)
            return null;
        return Capture(wire =>
            wire.CaptionClick(g.Id.Generation, completed.Transaction, Date, completed.Evidence)
        );
    }

    private static void BeginClickReplay(InactiveCaptionPolicy policy, Click g, WindowState before)
    {
        policy.Start(
            11,
            before,
            g.Hit,
            default,
            0,
            100,
            g.Id.Input,
            g.Eligible,
            g.Physical,
            g.Modifiers
        );
        if (g.Switched)
            policy.Foreground(11, 11, g.ForegroundTick);
        if (g.Motion > 0)
            policy.Mouse(0x200, new() { X = g.Motion }, 0, false, 11, 7, 90);
        if (g.Released)
            policy.Mouse(
                WM_LBUTTONUP,
                default,
                0,
                g.Modifiers,
                g.ReleaseTarget,
                g.ReleaseProcess,
                g.ReleaseAt
            );
    }

    private static void ReplayClickResult(InactiveCaptionPolicy policy, Click g, WindowState after)
    {
        if (g.ForeignBeforeState)
            policy.Foreground(12, 12, 140);
        if (g.StateSeen)
            policy.State(after, 150);
        if (g.ForeignAfter)
            policy.Foreground(12, 12, 160);
        if (g.DragStarted || g.Cancelled)
            policy.Cancel();
    }

    private static (string Name, Click Gesture, string[] Expected)[] ClickCases(Identity id) =>
        [
            ("switch-max", new(id), ["W01", "W03"]),
            (
                "switch-min-transient-foreground",
                new(id, Hit: HTMINBUTTON, Final: SW_SHOWMINIMIZED, ForeignAfter: true),
                ["W01", "W04"]
            ),
            ("switch-only", new(id, Final: SW_SHOWNORMAL, StateSeen: false), ["W01"]),
            ("max-only", new(id, Switched: false), ["W03"]),
            (
                "min-only",
                new(
                    id,
                    Hit: HTMINBUTTON,
                    Switched: false,
                    Final: SW_SHOWMINIMIZED,
                    ForeignAfter: true
                ),
                ["W04"]
            ),
            ("fallback-max", new(id, Hit: 1), ["W01", "W03"]),
            ("fallback-no-activation", new(id, Hit: -1, Switched: false), []),
            ("fallback-body", new(id, Hit: 0, Final: SW_SHOWNORMAL), ["W01"]),
            ("drag-handoff", new(id, Hit: 1, DragStarted: true), []),
            .. ClickBoundaryCases(id),
        ];

    private static (string Name, Click Gesture, string[] Expected)[] ClickBoundaryCases(
        Identity id
    ) =>
        [
            ("motion-4", new(id, Motion: 4), ["W01", "W03"]),
            ("motion-5", new(id, Motion: 5), []),
            ("release-500", new(id, ReleaseAt: 500), ["W01", "W03"]),
            ("release-501", new(id, ReleaseAt: 501), []),
            ("wrong-target", new(id, ReleaseTarget: 12), []),
            ("wrong-process", new(id, ReleaseProcess: 8), []),
            ("result-process", new(id, FinalProcess: 8), []),
            ("old-foreground", new(id, ForegroundTick: 99), ["W03"]),
            ("foreign-max", new(id, ForeignAfter: true), []),
            ("injected-click", new(id, Physical: false), []),
            ("modifier", new(id, Modifiers: true), []),
            ("ineligible", new(id, Eligible: false), []),
            ("unreleased", new(id, Released: false), []),
            ("expired", new(id, PollAt: 751), []),
            ("cancelled", new(id, Cancelled: true), []),
            (
                "max-start-min",
                new(
                    id,
                    Hit: HTMINBUTTON,
                    Initial: SW_SHOWMAXIMIZED,
                    Final: SW_SHOWMINIMIZED,
                    ForeignAfter: true
                ),
                ["W01", "W04"]
            ),
            ("max-start-max-button", new(id, Initial: SW_SHOWMAXIMIZED), []),
            (
                "fallback-max-start-restore",
                new(id, Hit: 1, Initial: SW_SHOWMAXIMIZED, Final: SW_SHOWNORMAL),
                ["W01"]
            ),
            (
                "fallback-min",
                new(id, Hit: -1, Final: SW_SHOWMINIMIZED, ForeignAfter: true),
                ["W01", "W04"]
            ),
            (
                "foreign-before-min",
                new(id, Hit: HTMINBUTTON, Final: SW_SHOWMINIMIZED, ForeignBeforeState: true),
                []
            ),
            ("poll-500", new(id, PollAt: 500), ["W01", "W03"]),
            ("poll-750", new(id, PollAt: 750), ["W01", "W03"]),
        ];

    private static void RunClickCases(List<object> rows, Identity id)
    {
        foreach (var (name, g, expected) in ClickCases(id))
        {
            var parts = Evaluate(g, ClickDetectors, id, "click");
            var baseline = Baseline(g);
            var composed = Compose(g, parts);
            Require(Equals(baseline, composed), name + " full envelope parity");
            rows.Add(
                new
                {
                    name,
                    expected,
                    baseline,
                    composed,
                    independent = Bundle(id, parts),
                    confirmedAt = g.PollAt,
                }
            );
        }
    }
}
