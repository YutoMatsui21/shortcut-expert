using static NativeMethods;

internal static partial class Program
{
    private static void CheckWinUpResultsWithoutCaption(
        WindowStateCases fixture,
        Action<WindowCandidate, string?> sample
    )
    {
        var screen = fixture.Screen;
        var start = fixture.Start;
        var max = fixture.Maximized;
        foreach (string route in new[] { "event", "timer", "release" })
            Check(
                $"Win+Up retains eligible target when result loses caption via {route}",
                () =>
                {
                    var tracker = Tracker();
                    bool BeforeAllowed(long style) =>
                        WindowTargetPolicy.Allows(
                            start.Process,
                            99,
                            style,
                            0,
                            false,
                            false,
                            "fixture-root",
                            true
                        );
                    Equal(true, BeforeAllowed(WS_CAPTION));
                    Equal(true, BeforeAllowed(0));
                    tracker.Key(11, start, VK_UP, true, false, 0, 0);
                    uint? expected = tracker.MaximizeProcess(11, 50);
                    Equal<uint?>(start.Process, expected);
                    bool resultAllowed = WindowTargetPolicy.AllowsMaximizeResult(
                        start.Process,
                        expected!.Value,
                        99,
                        0,
                        0,
                        false,
                        false,
                        "fixture-root",
                        true
                    );
                    Equal(true, resultAllowed);
                    // A location event can arrive after caption disappears but before showCmd updates.
                    Equal<object?>(
                        null,
                        tracker.Complete(11, start, start, 20, 11, "2026-10-28", screen)
                    );
                    Equal<uint?>(start.Process, tracker.MaximizeProcess(11, 30));
                    var after = resultAllowed ? max : null;
                    object? result =
                        route == "release" ? tracker.FinishKey(11, after, 50, false, "2026-10-28")
                        : route == "timer"
                            ? tracker.ConfirmMaximize(11, after, 50, 11, "2026-10-28")
                        : tracker.Complete(11, start, after!, 50, 11, "2026-10-28", screen);
                    Equal(
                        true,
                        result is WindowCandidate { operation: "maximize", route: "win-up" }
                    );
                    sample((WindowCandidate)result!, "W03");
                    Equal<uint?>(null, tracker.MaximizeProcess(11, 60));
                    Equal<WindowCandidate?>(
                        null,
                        tracker.ConfirmMaximize(11, max, 60, 11, "2026-10-28")
                    );
                    Equal(true, BeforeAllowed(0)); // W03/W04 also accept captionless input targets.
                }
            );
    }

    private static void CheckWinUpLiveCandidateRequirement(WindowStateCases fixture)
    {
        var start = fixture.Start;
        var cases = new (
            string Name,
            bool Press,
            WindowState? Start,
            int Hwnd,
            int At,
            Action<CandidateTracker>? Interrupt
        )[]
        {
            ("no-input", false, start, 11, 50, null),
            ("input-captionless", true, null, 11, 50, null),
            ("other-window", true, start, 22, 50, null),
            ("expired", true, start, 11, 1001, null),
            ("cancel", true, start, 11, 50, tracker => tracker.ClearInput()),
            ("destroy", true, start, 11, 50, tracker => tracker.Forget(11)),
            ("stop", true, start, 11, 50, tracker => tracker.Reset(2)),
        };
        foreach (var (name, press, before, hwnd, at, interrupt) in cases)
            Check(
                $"captionless result access requires a live eligible Win+Up candidate: {name}",
                () =>
                {
                    var tracker = Tracker();
                    if (press)
                        tracker.Key(11, before, VK_UP, true, false, 0, 0);
                    interrupt?.Invoke(tracker);
                    Equal<uint?>(null, tracker.MaximizeProcess(hwnd, at));
                }
            );
    }

    private static void CheckWinUpUnsafeResults()
    {
        (string Name, WindowTargetCase Target)[] cases =
        [
            ("process", new() { Process = 8 }),
            .. UnsafeCaptionlessTargets(),
            ("style-error", new() { Style = null }),
            ("extended-style-error", new() { Extended = null }),
        ];
        foreach (var (name, target) in cases)
            Check(
                $"W03 result without caption still rejects unsafe target: {name}",
                () =>
                    Equal(
                        false,
                        WindowTargetPolicy.AllowsMaximizeResult(
                            target.Process,
                            7,
                            target.SelfProcess,
                            target.Style,
                            target.Extended,
                            target.Owned,
                            target.Cloaked,
                            target.Class,
                            target.Ordinary
                        )
                    )
            );
    }

    private static void CheckWinUpWithoutCachedStart(
        WindowStateCases fixture,
        Action<WindowCandidate, string?> sample
    )
    {
        var screen = fixture.Screen;
        var start = fixture.Start;
        var max = fixture.Maximized;
        foreach (bool? arranged in new bool?[] { false, true, null })
            Check(
                $"Win+Up confirms live start without cached event state: {arranged}",
                () =>
                {
                    var tracker = Tracker();
                    var before = start with { Arranged = arranged };
                    tracker.Key(11, before, VK_UP, true, false, 0, 0);
                    var result =
                        tracker.Complete(11, null, max, 250, 11, "2026-10-28", screen)
                        as WindowCandidate;
                    Equal(true, result is not null);
                    Equal("win-up", result!.route);
                    Equal(arranged, result.before.arranged);
                    sample(result, "W03");
                    Equal<object?>(
                        null,
                        tracker.Complete(11, max, max, 300, 11, "2026-10-28", screen)
                    );
                }
            );
    }

    private static void CheckWinUpRequeryDeadline(WindowStateCases fixture)
    {
        var start = fixture.Start;
        var max = fixture.Maximized;
        foreach (int delay in new[] { 50, 450, 1000, 1001 })
            Check(
                $"Win+Up requery without any state event at {delay}",
                () =>
                {
                    var tracker = Tracker();
                    tracker.Key(11, start, VK_UP, true, false, 0, 0);
                    tracker.KeyReleased(VK_UP);
                    tracker.KeyReleased(VK_LWIN);
                    for (int at = 50; at < delay; at += 50)
                        Equal<WindowCandidate?>(
                            null,
                            tracker.ConfirmMaximize(11, start, at, 11, "2026-10-28")
                        );
                    var result = tracker.ConfirmMaximize(11, max, delay, 11, "2026-10-28");
                    Equal(delay <= 1000, result is not null);
                    Equal<nint?>(null, tracker.MaximizeTarget(1001));
                    Equal<WindowCandidate?>(
                        null,
                        tracker.ConfirmMaximize(11, max, delay + 1, 11, "2026-10-28")
                    );
                }
            );
    }

    private static void CheckWinUpUnconfirmedOperations(WindowStateCases fixture)
    {
        var start = fixture.Start;
        var max = fixture.Maximized;
        var cases = new (
            string Name,
            WindowState Before,
            WindowState After,
            int Hwnd,
            int Foreground
        )[]
        {
            ("already-max", max, max, 11, 11),
            ("no-change", start, start, 11, 11),
            ("other-window", start, max, 22, 11),
            ("process", start, max with { Process = 99 }, 11, 11),
            ("foreground", start, max, 11, 22),
            ("injected", start, max, 11, 11),
            ("lower-injected", start, max, 11, 11),
            ("injected-win", start, max, 11, 11),
            ("conflict", start, max, 11, 11),
            ("mouse", start, max, 11, 11),
            ("stop", start, max, 11, 11),
            ("destroy", start, max, 11, 11),
            ("display", start, max, 11, 11),
        };
        foreach (var (name, before, after, hwnd, foreground) in cases)
            Check(
                $"Win+Up requery rejects {name}",
                () =>
                {
                    var tracker = Tracker();
                    PressWinUpForRequery(tracker, before, name);
                    InterruptWinUpRequery(tracker, start, name);
                    var result = tracker.ConfirmMaximize(
                        hwnd,
                        after,
                        100,
                        foreground,
                        "2026-10-28"
                    );
                    Equal<WindowCandidate?>(null, result);
                }
            );
    }

    private static void PressWinUpForRequery(
        CandidateTracker tracker,
        WindowState before,
        string mode
    )
    {
        if (mode == "injected-win")
            tracker.Key(11, null, VK_LWIN, false, false, 0, LLKHF_INJECTED);
        uint flags = mode switch
        {
            "injected" => LLKHF_INJECTED,
            "lower-injected" => LLKHF_LOWER_IL_INJECTED,
            _ => 0,
        };
        tracker.Key(11, before, VK_UP, true, false, 0, flags);
    }

    private static void InterruptWinUpRequery(
        CandidateTracker tracker,
        WindowState start,
        string mode
    )
    {
        switch (mode)
        {
            case "conflict":
                tracker.Key(11, start, 0x41, true, false, 10, 0);
                break;
            case "mouse":
                tracker.Mouse(11, start, HTMAXBUTTON, default, 10, 500, 0, false, true);
                break;
            case "stop":
                tracker.Reset(2);
                break;
            case "destroy":
                tracker.Forget(11);
                break;
            case "display":
                tracker.ClearInput();
                break;
        }
    }

    private static void CheckWinUpRepeatAndCancellation(WindowStateCases fixture)
    {
        var screen = fixture.Screen;
        var start = fixture.Start;
        var max = fixture.Maximized;
        Check(
            "Win+Up held after success cannot create another operation",
            () =>
            {
                var tracker = Tracker();
                tracker.Key(11, start, VK_UP, true, false, 0, 0);
                Equal(true, tracker.ConfirmMaximize(11, max, 50, 11, "2026-10-28") is not null);
                tracker.Key(11, start, VK_UP, true, false, 100, 0);
                Equal<WindowCandidate?>(
                    null,
                    tracker.ConfirmMaximize(11, max, 150, 11, "2026-10-28")
                );
                tracker.KeyReleased(VK_UP);
                tracker.Key(11, start, VK_UP, true, false, 200, 0);
                Equal(true, tracker.ConfirmMaximize(11, max, 250, 11, "2026-10-28") is not null);
            }
        );
        Check(
            "Win+Up repeat does not renew the original deadline",
            () =>
            {
                var tracker = Tracker();
                tracker.Key(11, start, VK_UP, true, false, 0, 0);
                tracker.Key(11, start, VK_UP, true, false, 900, 0);
                var result =
                    tracker.Complete(11, start, max, 1100, 11, "2026-10-28", screen)
                    as WindowCandidate;
                Equal(false, result is { origin: "key", targetMatched: true, inputAgeMs: <= 1000 });
            }
        );
        Check(
            "Win+Up foreground departure and return cancels the operation",
            () =>
            {
                var tracker = Tracker();
                tracker.Key(11, start, VK_UP, true, false, 0, 0);
                tracker.ForegroundChanged(22);
                tracker.ForegroundChanged(11);
                var result =
                    tracker.Complete(11, start, max, 100, 11, "2026-10-28", screen)
                    as WindowCandidate;
                Equal(false, result is { origin: "key", targetMatched: true });
            }
        );
    }
}
