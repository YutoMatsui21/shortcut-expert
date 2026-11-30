using static NativeMethods;

internal static partial class Program
{
    private static void CheckClientClickTransitions(
        WindowStateCases fixture,
        Action<WindowCandidate, string?> sample
    )
    {
        var screen = fixture.Screen;
        var start = fixture.Start;
        var max = fixture.Maximized;
        var min = fixture.Minimized;
        var cases = new (
            string Transition,
            WindowState Before,
            WindowState After,
            int Foreground,
            string Expected
        )[]
        {
            ("maximize", start, max, 11, "W03"),
            ("restore", max, start, 11, "W04"),
            ("min-normal", start, min, 12, "W04"),
            ("min-max", max, min, 12, "W04"),
        };
        foreach (var (transition, before, after, foreground, expected) in cases)
            Check(
                $"unidentified client click fallback: {transition}",
                () =>
                {
                    var tracker = Tracker();
                    tracker.Mouse(new(0, 11, 0, before, 1, default, 500, 0, false, true));
                    tracker.MouseReleased(default, screen, screen, 0);
                    var result = (WindowCandidate)
                        tracker.Complete(
                            new(0, 11, 500, before, after, foreground, "2026-10-28", screen)
                        )!;
                    Equal("mouse", result.origin);
                    Equal("mouse-state-fallback", result.route);
                    sample(result, expected);
                    // Repeated state events cannot consume the click twice, even with a stale cache.
                    var duplicate =
                        tracker.Complete(new(0, 11, 501, before, after, 11, "2026-10-28", screen))
                        as WindowCandidate;
                    Equal(false, duplicate?.origin == "mouse");
                }
            );
    }

    private static void CheckClientClickRejections(
        WindowStateCases fixture,
        Action<WindowCandidate, string?> sample
    )
    {
        var screen = fixture.Screen;
        var start = fixture.Start;
        foreach (
            string reason in new[]
            {
                "no-click",
                "other-window",
                "process",
                "expired",
                "negative-age",
                "key",
                "key-up",
                "modifier",
                "other-click",
                "injected",
                "lower-injected",
                "release-injected",
                "drag",
                "move-return",
                "release-moved",
                "held",
                "foreground",
                "initial-foreground",
                "held-modifier",
                "stop",
                "unchanged",
            }
        )
            Check(
                $"client fallback rejects {reason}",
                () =>
                {
                    var tracker = Tracker();
                    PressClientMouse(tracker, start, reason);
                    InterruptClientClick(tracker, start, reason);
                    ReleaseClientMouse(tracker, screen, reason);
                    var result = CompleteRejectedClientClick(tracker, fixture, reason);
                    Equal(
                        false,
                        result
                            is {
                                origin: "mouse",
                                injected: false,
                                conflicted: false,
                                targetMatched: true,
                                moving: false
                            }
                    );
                    if (result is not null)
                        sample(result, null);
                }
            );
    }

    private static void CheckClientStateEventBeforeRelease(
        WindowStateCases fixture,
        Action<WindowCandidate, string?> sample
    )
    {
        var screen = fixture.Screen;
        var start = fixture.Start;
        var max = fixture.Maximized;
        Check(
            "client state event before release is confirmed against click start after release",
            () =>
            {
                var tracker = Tracker();
                tracker.Mouse(new(0, 11, 0, start, 1, default, 500, 0, false, true));
                Equal<object?>(
                    null,
                    tracker.Complete(new(0, 11, 20, start, max, 11, "2026-10-28", screen))
                );
                tracker.MouseReleased(default, screen, screen, 0);
                var result = (WindowCandidate)
                    tracker.Complete(new(0, 11, 40, max, max, 11, "2026-10-28", screen))!;
                Equal("mouse-state-fallback", result.route);
                sample(result, "W03");
            }
        );
    }

    private static void CheckClientClickCancellation(
        WindowStateCases fixture,
        Action<WindowCandidate, string?> sample
    )
    {
        var screen = fixture.Screen;
        var start = fixture.Start;
        var max = fixture.Maximized;
        foreach (
            int message in new[]
            {
                WM_RBUTTONDOWN,
                WM_MBUTTONDOWN,
                WM_MOUSEWHEEL,
                0x20b,
                0x20c,
                0x20e,
            }
        )
            Check(
                $"client fallback cancels competing mouse message {message}",
                () =>
                {
                    var tracker = Tracker();
                    tracker.Mouse(new(0, 11, 0, start, 1, default, 500, 0, false, true));
                    tracker.MouseReleased(default, screen, screen, 0);
                    tracker.MouseMessage(message);
                    var result = (WindowCandidate)
                        tracker.Complete(new(0, 11, 100, start, max, 11, "2026-10-28", screen))!;
                    Equal("unknown", result.origin);
                    sample(result, null);
                }
            );
        foreach (uint flags in new[] { LLMHF_INJECTED, LLMHF_LOWER_IL_INJECTED })
            Check(
                $"client fallback cancels injected movement after release {flags}",
                () =>
                {
                    var tracker = Tracker();
                    tracker.Mouse(new(0, 11, 0, start, 1, default, 500, 0, false, true));
                    tracker.MouseReleased(default, screen, screen, 0);
                    tracker.MouseMoved(default, flags);
                    var result = (WindowCandidate)
                        tracker.Complete(new(0, 11, 100, start, max, 11, "2026-10-28", screen))!;
                    Equal("unknown", result.origin);
                    sample(result, null);
                }
            );
    }

    private static void PressClientMouse(CandidateTracker tracker, WindowState start, string reason)
    {
        if (reason != "no-click")
            tracker.Mouse(
                new(
                    0,
                    reason == "other-window" ? 12 : 11,
                    0,
                    start,
                    1,
                    default,
                    500,
                    reason == "injected" ? LLMHF_INJECTED
                        : reason == "lower-injected" ? LLMHF_LOWER_IL_INJECTED
                        : 0,
                    reason == "held-modifier",
                    reason != "initial-foreground"
                )
            );
    }

    private static void InterruptClientClick(
        CandidateTracker tracker,
        WindowState start,
        string reason
    )
    {
        if (reason == "key-up")
            tracker.CancelMouseState(); // Observer cancels on every key event, including key-up.
        if (reason == "key")
            tracker.Key(new(0, 11, 10, start, 0x41, false, false, 0));
        if (reason == "modifier")
            tracker.Key(new(0, 11, 10, start, VK_SHIFT, false, true, 0));
        if (reason == "other-click")
            tracker.Mouse(new(0, 12, 10, start, 1, default, 500, 0, false, true));
        if (reason == "drag")
            tracker.MoveStart(11, 10);
        if (reason == "move-return")
        {
            tracker.MouseMoved(new Point { X = 20 }, 0);
            tracker.MouseMoved(default, 0);
        }
    }

    private static void ReleaseClientMouse(
        CandidateTracker tracker,
        MonitorBounds screen,
        string reason
    )
    {
        if (reason != "held")
            tracker.MouseReleased(
                reason == "release-moved" ? new Point { X = 20 } : default,
                screen,
                screen,
                reason == "release-injected" ? LLMHF_INJECTED : 0
            );
        if (reason == "stop")
            tracker.Reset(2);
    }

    private static WindowCandidate? CompleteRejectedClientClick(
        CandidateTracker tracker,
        WindowStateCases fixture,
        string reason
    )
    {
        var start = fixture.Start;
        var max = fixture.Maximized;
        return tracker.Complete(
                new(
                    0,
                    11,
                    reason == "expired" ? 501
                        : reason == "negative-age" ? -1
                        : 100,
                    start,
                    reason == "unchanged" ? start
                        : reason == "process" ? max with { Process = 8 }
                        : max,
                    reason == "foreground" ? 12 : 11,
                    "2026-10-28",
                    fixture.Screen
                )
            ) as WindowCandidate;
    }
}
