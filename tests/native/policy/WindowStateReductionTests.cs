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
                        tracker.Key(new(0, 11, 0, before, VK_DOWN, true, false, 0));
                    else
                    {
                        tracker.Mouse(new(0, 11, 0, before, hit, default, 500, 0, false, true));
                        if (route == "caption-double-click")
                            tracker.Mouse(
                                new(0, 11, 100, before, hit, default, 500, 0, false, true)
                            );
                    }
                    sample(
                        (WindowCandidate)
                            tracker.Complete(
                                new(0, 11, 200, before, after, foreground, "2026-10-28", screen)
                            )!,
                        "W04"
                    );
                    Equal<object?>(
                        null,
                        tracker.Complete(new(0, 11, 201, after, after, 11, "2026-10-28", screen))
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
                    tracker.Key(new(0, 11, 0, max, VK_DOWN, true, false, 0));
                    sample(
                        (WindowCandidate)
                            tracker.Complete(new(0, 11, 50, max, start, 11, "2026-10-28", screen))!,
                        "W04"
                    );
                    tracker.KeyReleased(VK_DOWN);
                    tracker.Key(new(0, 11, at, start, VK_DOWN, true, false, 0));
                    var second = tracker.Complete(
                        new(0, 11, at + 50, start, min, 12, "2026-10-28", screen)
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
                    tracker.Key(new(0, 11, 0, null, VK_LWIN, false, false, 1));
                    tracker.Key(new(0, 11, 10, max, VK_DOWN, true, false, 0));
                    tracker.Complete(new(0, 11, 50, max, start, 11, "2026-10-28", screen));
                    tracker.KeyReleased(VK_DOWN);
                    tracker.KeyReleased(VK_LWIN);
                    tracker.Key(new(0, 11, 200, null, VK_LWIN, false, false, flag));
                    tracker.Key(new(0, 11, 210, start, VK_DOWN, true, false, 0));
                    var second = tracker.Complete(
                        new(0, 11, 250, start, min, 12, "2026-10-28", screen)
                    );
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
                tracker.Key(new(0, 11, 0, max, VK_DOWN, true, false, 0));
                tracker.Complete(new(0, 11, 50, max, start, 11, "2026-10-28", screen));
                tracker.KeyReleased(VK_DOWN);
                // A later press starts at maximized again; it is not normal -> minimized continuation.
                tracker.Key(new(0, 11, 200, max, VK_DOWN, true, false, 0));
                var result = tracker.Complete(
                    new(0, 11, 250, max, start, 11, "2026-10-28", screen)
                );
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
                        tracker.Mouse(new(0, 11, 0, max, HTCAPTION, default, 500, 0, false, true));
                        tracker.MoveStart(11, 10);
                        Equal<object?>(
                            null,
                            tracker.Complete(new(0, 11, 20, max, start, 11, "2026-10-28", screen))
                        );
                        return;
                    }
                    PressUnattributedReductionKey(tracker, before, reason);
                    sample(
                        (WindowCandidate)
                            tracker.Complete(
                                new(0, 11, 50, before, min, 12, "2026-10-28", screen)
                            )!,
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
                new(
                    0,
                    reason == "wrong-target" ? 12 : 11,
                    0,
                    reason == "unknown" ? null : before,
                    reason == "win-m" ? 0x4du
                        : reason == "win-d" ? 0x44u
                        : VK_DOWN,
                    true,
                    false,
                    reason == "injected" ? LLKHF_INJECTED : 0
                )
            );
    }
}
