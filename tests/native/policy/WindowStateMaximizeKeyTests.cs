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
        foreach (
            string mode in new[]
            {
                "no-input",
                "input-captionless",
                "other-window",
                "expired",
                "cancel",
                "destroy",
                "stop",
            }
        )
            Check(
                $"captionless result access requires a live eligible Win+Up candidate: {mode}",
                () =>
                {
                    var tracker = Tracker();
                    if (mode != "no-input")
                        tracker.Key(
                            11,
                            mode == "input-captionless" ? null : start,
                            VK_UP,
                            true,
                            false,
                            0,
                            0
                        );
                    if (mode == "cancel")
                        tracker.ClearInput();
                    if (mode == "destroy")
                        tracker.Forget(11);
                    if (mode == "stop")
                        tracker.Reset(2);
                    Equal<uint?>(
                        null,
                        tracker.MaximizeProcess(
                            mode == "other-window" ? 22 : 11,
                            mode == "expired" ? 1001 : 50
                        )
                    );
                }
            );
    }

    private static void CheckWinUpUnsafeResults()
    {
        foreach (
            string mode in new[]
            {
                "process",
                "self",
                "child",
                "owned",
                "tool",
                "no-activate",
                "cloaked",
                "unknown-cloak",
                "unknown-class",
                "shell",
                "elevated",
                "style-error",
                "extended-style-error",
            }
        )
            Check(
                $"W03 result without caption still rejects unsafe target: {mode}",
                () =>
                {
                    Equal(
                        false,
                        WindowTargetPolicy.AllowsMaximizeResult(
                            mode == "process" ? 8u : 7u,
                            7,
                            mode == "self" ? 7u : 99u,
                            mode == "style-error" ? null
                                : mode == "child" ? 0x40000000
                                : 0,
                            mode == "extended-style-error" ? null
                                : mode == "tool" ? 0x80
                                : mode == "no-activate" ? 0x08000000
                                : 0,
                            mode == "owned",
                            mode == "unknown-cloak" ? null : mode == "cloaked",
                            mode == "unknown-class" ? null
                                : mode == "shell" ? "Shell_TrayWnd"
                                : "fixture-root",
                            mode != "elevated"
                        )
                    );
                }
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
        foreach (
            string mode in new[]
            {
                "already-max",
                "no-change",
                "other-window",
                "process",
                "foreground",
                "injected",
                "lower-injected",
                "injected-win",
                "conflict",
                "mouse",
                "stop",
                "destroy",
                "display",
            }
        )
            Check(
                $"Win+Up requery rejects {mode}",
                () =>
                {
                    var tracker = Tracker();
                    if (mode == "injected-win")
                        tracker.Key(11, null, VK_LWIN, false, false, 0, LLKHF_INJECTED);
                    tracker.Key(
                        11,
                        mode == "already-max" ? max : start,
                        VK_UP,
                        true,
                        false,
                        0,
                        mode == "injected" ? LLKHF_INJECTED
                            : mode == "lower-injected" ? LLKHF_LOWER_IL_INJECTED
                            : 0
                    );
                    if (mode == "conflict")
                        tracker.Key(11, start, 0x41, true, false, 10, 0);
                    if (mode == "mouse")
                        tracker.Mouse(11, start, HTMAXBUTTON, default, 10, 500, 0, false, true);
                    if (mode == "stop")
                        tracker.Reset(2);
                    if (mode == "destroy")
                        tracker.Forget(11);
                    if (mode == "display")
                        tracker.ClearInput();
                    var result = tracker.ConfirmMaximize(
                        mode == "other-window" ? 22 : 11,
                        mode == "no-change" ? start
                            : mode == "process" ? max with { Process = 99 }
                            : max,
                        100,
                        mode == "foreground" ? 22 : 11,
                        "2026-10-28"
                    );
                    Equal<WindowCandidate?>(null, result);
                }
            );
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
