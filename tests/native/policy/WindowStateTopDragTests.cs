using static NativeMethods;

internal static partial class Program
{
    private static void CheckTopDragStateRejections(
        WindowStateCases fixture,
        Action<WindowCandidate, string?> sample
    )
    {
        var screen = fixture.Screen;
        var start = fixture.Start;
        var max = fixture.Maximized;
        foreach (
            string mode in new[]
            {
                "accepted",
                "start-maximized",
                "start-arranged",
                "start-arranged-unknown",
                "result-arranged-unknown",
                "combined",
            }
        )
            Check(
                $"top drag rejection identifies state without changing decision: {mode}",
                () =>
                {
                    var before = start with { HasCaption = false };
                    var after = max with { HasCaption = false };
                    if (mode is "start-maximized" or "combined")
                        before = before with { Show = SW_SHOWMAXIMIZED };
                    if (mode is "start-arranged" or "combined")
                        before = before with { Arranged = true };
                    if (mode == "start-arranged-unknown")
                        before = before with { Arranged = null };
                    if (mode is "result-arranged-unknown" or "combined")
                        after = after with { Arranged = null };
                    object? Run(Action<WindowDiagnosticReason>? diagnostic)
                    {
                        var tracker = Tracker();
                        tracker.Diagnostic = diagnostic;
                        tracker.Mouse(11, before, 1, default, 0, 500, 0, false, true);
                        tracker.MouseMoved(new Point { X = 500, Y = 100 }, 0);
                        tracker.MoveStart(11, 100);
                        tracker.MouseReleased(new Point { X = 900, Y = 0 }, screen, screen, 0);
                        return tracker.FinishMove(11, after, 500, 11, "2026-10-28");
                    }
                    var reasons = new List<string>();
                    Equal(mode is "accepted" or "start-arranged", Run(null) is WindowCandidate);
                    Equal(Run(null), Run(reason => reasons.Add(reason.ToString())));
                    Equal(
                        mode is not ("accepted" or "start-arranged"),
                        reasons.Contains("MaxStartInvalid")
                    );
                    Equal(
                        mode is "start-maximized" or "combined",
                        reasons.Contains("MaxStartNotNormal")
                    );
                    Equal(false, reasons.Contains("MaxStartArranged"));
                    Equal(
                        mode == "start-arranged-unknown",
                        reasons.Contains("MaxStartArrangedUnknown")
                    );
                    Equal(
                        mode is "result-arranged-unknown" or "combined",
                        reasons.Contains("MaxResultArrangedUnknown")
                    );
                    if (mode == "start-arranged")
                        sample((WindowCandidate)Run(null)!, "W03");
                }
            );
    }

    private static void CheckOsDockingThreshold(WindowStateCases fixture)
    {
        var screen = fixture.Screen;
        var start = fixture.Start;
        var max = fixture.Maximized;
        foreach (int gap in new[] { -1, 2, 3, 8, 33, 64, 65, 500 })
            Check(
                $"OS docking threshold governs top preview release {gap}",
                () =>
                {
                    var tracker = Tracker();
                    var before = start with { MouseDockThresholdPx = 64 };
                    var after = max with { MouseDockThresholdPx = 64 };
                    tracker.Mouse(11, before, HTCAPTION, default, 0, 500, 0, false, true);
                    tracker.MoveStart(11, 100);
                    tracker.MouseReleased(new Point { X = 900, Y = gap }, screen, screen, 0);
                    var result = tracker.FinishMove(11, after, 5000, 11, "2026-10-31");
                    Equal(gap >= 0 && gap <= 64, result is WindowCandidate);
                    if (result is WindowCandidate value)
                    {
                        Equal("caption-top-drag", value.route);
                        Equal("maximize", value.operation);
                    }
                }
            );
    }

    private static void CheckFallbackDockingThreshold(WindowStateCases fixture)
    {
        var screen = fixture.Screen;
        var start = fixture.Start;
        var max = fixture.Maximized;
        foreach (int? threshold in new int?[] { null, 0, -1, 257, int.MaxValue })
        foreach (int gap in new[] { 2, 3 })
            Check(
                $"top fallback threshold {threshold}/{gap}",
                () =>
                {
                    var tracker = Tracker();
                    var before = start with { MouseDockThresholdPx = threshold };
                    tracker.Mouse(11, before, HTCAPTION, default, 0, 500, 0, false, true);
                    tracker.MoveStart(11, 100);
                    tracker.MouseReleased(new Point { X = 900, Y = gap }, screen, screen, 0);
                    Equal(
                        gap == 2,
                        tracker.FinishMove(
                            11,
                            max with
                            {
                                MouseDockThresholdPx = threshold,
                            },
                            5000,
                            11,
                            "2026-10-31"
                        ) is WindowCandidate
                    );
                }
            );
    }

    private static void CheckChangedDockingSetting(WindowStateCases fixture)
    {
        var screen = fixture.Screen;
        var start = fixture.Start;
        var max = fixture.Maximized;
        Check(
            "top gesture rejects changed docking setting even at edge",
            () =>
            {
                var tracker = Tracker();
                tracker.Mouse(
                    11,
                    start with
                    {
                        MouseDockThresholdPx = 64,
                    },
                    HTCAPTION,
                    default,
                    0,
                    500,
                    0,
                    false,
                    true
                );
                tracker.MoveStart(11, 100);
                tracker.MouseReleased(new Point { X = 900, Y = 0 }, screen, screen, 0);
                Equal<object?>(
                    null,
                    tracker.FinishMove(
                        11,
                        max with
                        {
                            MouseDockThresholdPx = 8,
                        },
                        5000,
                        11,
                        "2026-10-31"
                    )
                );
            }
        );
    }

    private static void CheckTopReleaseDiagnostics(WindowStateCases fixture)
    {
        var screen = fixture.Screen;
        var start = fixture.Start;
        var max = fixture.Maximized;
        foreach (int gap in new[] { -1, 0, 2, 3, 8, 9, 32, 33, 64, 65 })
            Check(
                $"top release diagnostic is observational at {gap}",
                () =>
                {
                    object? Run(bool diagnostics, List<WindowDiagnosticReason> reasons)
                    {
                        var tracker = Tracker();
                        if (diagnostics)
                            tracker.Diagnostic = reasons.Add;
                        tracker.Mouse(11, start, HTCAPTION, default, 0, 500, 0, false, true);
                        tracker.MoveStart(11, 100);
                        tracker.MouseReleased(new Point { X = 900, Y = gap }, screen, screen, 0);
                        return tracker.FinishMove(11, max, 5000, 11, "2026-10-31");
                    }
                    var reasons = new List<WindowDiagnosticReason>();
                    Equal(gap >= 0 && gap <= 2, Run(false, reasons) is WindowCandidate);
                    Equal(gap >= 0 && gap <= 2, Run(true, reasons) is WindowCandidate);
                    var bucket =
                        gap < 0 ? WindowDiagnosticReason.MaxReleaseYBeforeTop
                        : gap <= 2 ? WindowDiagnosticReason.MaxReleaseTopWithin2
                        : gap <= 8 ? WindowDiagnosticReason.MaxReleaseTop3To8
                        : gap <= 32 ? WindowDiagnosticReason.MaxReleaseTop9To32
                        : gap <= 64 ? WindowDiagnosticReason.MaxReleaseTop33To64
                        : WindowDiagnosticReason.MaxReleaseTopAbove64;
                    Equal(true, reasons.Contains(bucket));
                }
            );
    }

    private static void CheckDirectTopMaximize(
        WindowStateCases fixture,
        Action<WindowCandidate, string?> sample
    )
    {
        var screen = fixture.Screen;
        var start = fixture.Start;
        var max = fixture.Maximized;
        // State callbacks during the drag are not independent W04/W03 operations.
        foreach (
            string mode in new[]
            {
                "direct",
                "no-release",
                "interior",
                "cancel",
                "injected",
                "other-window",
                "process",
                "layout",
                "cross-monitor",
                "no-maximize",
                "duplicate",
                "stop",
            }
        )
            Check(
                $"direct top maximize: {mode}",
                () =>
                {
                    var tracker = Tracker();
                    tracker.Mouse(11, start, HTCAPTION, default, 0, 500, 0, false, true);
                    tracker.MoveStart(11, 100);
                    Equal<object?>(
                        null,
                        tracker.Complete(11, start, max, 200, 11, "2026-10-28", screen)
                    );
                    if (mode != "no-release")
                        tracker.MouseReleased(
                            new Point { X = 900, Y = mode == "interior" ? 180 : 0 },
                            screen,
                            screen,
                            mode == "injected" ? LLMHF_INJECTED : 0
                        );
                    if (mode == "cancel")
                        tracker.Key(11, start, 0x1b, false, false, 300, 0);
                    if (mode == "stop")
                        tracker.Reset(2);
                    var after = mode switch
                    {
                        "process" => max with { Process = 8 },
                        "layout" => max with { DisplayLayout = "changed" },
                        "cross-monitor" => max with { Monitor = new(1920, 0, 1920, 1080) },
                        "no-maximize" => start,
                        _ => max,
                    };
                    var result = tracker.FinishMove(
                        11,
                        after,
                        5000,
                        mode == "other-window" ? 12 : 11,
                        "2026-10-28"
                    );
                    bool valid = mode is "direct" or "duplicate";
                    Equal(valid, result is WindowCandidate);
                    if (valid)
                    {
                        var evidence = (WindowCandidate)result!;
                        Equal("maximize", evidence.operation);
                        Equal("caption-top-drag", evidence.route);
                        Equal(100L, evidence.inputAgeMs);
                        sample(evidence, "W03");
                    }
                    Equal<object?>(null, tracker.FinishMove(11, max, 5001, 11, "2026-10-28"));
                }
            );
    }
}
