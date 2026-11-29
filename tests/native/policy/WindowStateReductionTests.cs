using static NativeMethods;

internal static partial class Program
{
    private static void CheckConfirmedReductionRoutes(
        WindowStateCases fixture,
        Action<WindowCandidate, string?> sample
    )
    {
        var screen = fixture.Screen;
        var start = fixture.Start;
        var max = fixture.Maximized;
        var min = fixture.Minimized;
        var cases = new (
            string Route,
            WindowState Before,
            WindowState After,
            int Hit,
            int Foreground
        )[]
        {
            ("max-button", max, start, HTMAXBUTTON, 11),
            ("caption-double-click", max, start, HTCAPTION, 11),
            ("win-down", max, start, 0, 11),
            ("min-normal", start, min, HTMINBUTTON, 12),
            ("min-max", max, min, HTMINBUTTON, 12),
        };
        foreach (var (route, before, after, hit, foreground) in cases)
            Check(
                $"W04 confirmed route: {route}",
                () =>
                {
                    var tracker = Tracker();
                    if (route == "win-down")
                        tracker.Key(11, before, VK_DOWN, true, false, 0, 0);
                    else
                    {
                        tracker.Mouse(11, before, hit, default, 0, 500, 0, false, true);
                        if (route == "caption-double-click")
                            tracker.Mouse(11, before, hit, default, 100, 500, 0, false, true);
                    }
                    sample(
                        (WindowCandidate)
                            tracker.Complete(
                                11,
                                before,
                                after,
                                200,
                                foreground,
                                "2026-10-28",
                                screen
                            )!,
                        "W04"
                    );
                    Equal<object?>(
                        null,
                        tracker.Complete(11, after, after, 201, 11, "2026-10-28", screen)
                    );
                }
            );
    }

    private static void CheckSecondWinDownDeadline(
        WindowStateCases fixture,
        Action<WindowCandidate, string?> sample
    )
    {
        var screen = fixture.Screen;
        var start = fixture.Start;
        var max = fixture.Maximized;
        var min = fixture.Minimized;
        foreach (long at in new long[] { 1000, 1001 })
            Check(
                $"W04 physical second press at {at}",
                () =>
                {
                    var tracker = Tracker();
                    tracker.Key(11, max, VK_DOWN, true, false, 0, 0);
                    sample(
                        (WindowCandidate)
                            tracker.Complete(11, max, start, 50, 11, "2026-10-28", screen)!,
                        "W04"
                    );
                    tracker.KeyReleased(VK_DOWN);
                    tracker.Key(11, start, VK_DOWN, true, false, at, 0);
                    var second = tracker.Complete(
                        11,
                        start,
                        min,
                        at + 50,
                        12,
                        "2026-10-28",
                        screen
                    );
                    Equal(at > 1000, second is WindowCandidate);
                    if (second is WindowCandidate c)
                        sample(c, "W04");
                }
            );
    }

    private static void CheckWinReleaseAndRepress(WindowStateCases fixture)
    {
        var screen = fixture.Screen;
        var start = fixture.Start;
        var max = fixture.Maximized;
        var min = fixture.Minimized;
        foreach (uint flag in new uint[] { 0, 1, LLKHF_INJECTED, LLKHF_LOWER_IL_INJECTED })
            Check(
                $"W04 full Win release/repress sequence, modifier flags {flag}",
                () =>
                {
                    var tracker = Tracker();
                    tracker.Key(11, null, VK_LWIN, false, false, 0, 1);
                    tracker.Key(11, max, VK_DOWN, true, false, 10, 0);
                    tracker.Complete(11, max, start, 50, 11, "2026-10-28", screen);
                    tracker.KeyReleased(VK_DOWN);
                    tracker.KeyReleased(VK_LWIN);
                    tracker.Key(11, null, VK_LWIN, false, false, 200, flag);
                    tracker.Key(11, start, VK_DOWN, true, false, 210, 0);
                    var second = tracker.Complete(11, start, min, 250, 12, "2026-10-28", screen);
                    bool injected = (flag & (LLKHF_INJECTED | LLKHF_LOWER_IL_INJECTED)) != 0;
                    Equal(injected, second is WindowCandidate);
                }
            );
    }

    private static void CheckIndependentWinDownReduction(
        WindowStateCases fixture,
        Action<WindowCandidate, string?> sample
    )
    {
        var screen = fixture.Screen;
        var start = fixture.Start;
        var max = fixture.Maximized;
        Check(
            "W04 independent maximize then reduction is not swallowed by grouping",
            () =>
            {
                var tracker = Tracker();
                tracker.Key(11, max, VK_DOWN, true, false, 0, 0);
                tracker.Complete(11, max, start, 50, 11, "2026-10-28", screen);
                tracker.KeyReleased(VK_DOWN);
                // A later press starts at maximized again; it is not normal -> minimized continuation.
                tracker.Key(11, max, VK_DOWN, true, false, 200, 0);
                var result = tracker.Complete(11, max, start, 250, 11, "2026-10-28", screen);
                Equal(true, result is WindowCandidate);
                sample((WindowCandidate)result!, "W04");
            }
        );
    }

    private static void CheckUnattributedReduction(
        WindowStateCases fixture,
        Action<WindowCandidate, string?> sample
    )
    {
        var screen = fixture.Screen;
        var start = fixture.Start;
        var max = fixture.Maximized;
        var min = fixture.Minimized;
        foreach (
            string reason in new[]
            {
                "program",
                "win-m",
                "win-d",
                "arranged",
                "injected",
                "wrong-target",
                "unknown",
                "drag-restore",
            }
        )
            Check(
                $"W04 rejection: {reason}",
                () =>
                {
                    var tracker = Tracker();
                    var before = reason == "arranged" ? start with { Arranged = true } : max;
                    if (reason == "drag-restore")
                    {
                        tracker.Mouse(11, max, HTCAPTION, default, 0, 500, 0, false, true);
                        tracker.MoveStart(11, 10);
                        Equal<object?>(
                            null,
                            tracker.Complete(11, max, start, 20, 11, "2026-10-28", screen)
                        );
                        return;
                    }
                    PressUnattributedReductionKey(tracker, before, reason);
                    sample(
                        (WindowCandidate)
                            tracker.Complete(11, before, min, 50, 12, "2026-10-28", screen)!,
                        null
                    );
                }
            );
    }

    private static void PressUnattributedReductionKey(
        CandidateTracker tracker,
        WindowState before,
        string reason
    )
    {
        if (reason != "program")
            tracker.Key(
                reason == "wrong-target" ? 12 : 11,
                reason == "unknown" ? null : before,
                reason == "win-m" ? 0x4du
                    : reason == "win-d" ? 0x44u
                    : VK_DOWN,
                true,
                false,
                0,
                reason == "injected" ? LLKHF_INJECTED : 0
            );
    }
}
