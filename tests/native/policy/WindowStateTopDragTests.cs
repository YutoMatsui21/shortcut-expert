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
                        var tracker = BeginTopDragFixture(before, 1, diagnostic);
                        tracker.MouseReleased(new Point { X = 900, Y = 0 }, screen, screen, 0);
                        return tracker.FinishMove(new(0, 11, 500, after, 11, "2026-10-28"));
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
                    tracker.Mouse(new(0, 11, 0, before, HTCAPTION, default, 500, 0, false, true));
                    tracker.MoveStart(11, 100);
                    tracker.MouseReleased(new Point { X = 900, Y = gap }, screen, screen, 0);
                    var result = tracker.FinishMove(new(0, 11, 5000, after, 11, "2026-10-31"));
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
                    tracker.Mouse(new(0, 11, 0, before, HTCAPTION, default, 500, 0, false, true));
                    tracker.MoveStart(11, 100);
                    tracker.MouseReleased(new Point { X = 900, Y = gap }, screen, screen, 0);
                    Equal(
                        gap == 2,
                        tracker.FinishMove(
                            new(
                                0,
                                11,
                                5000,
                                max with
                                {
                                    MouseDockThresholdPx = threshold,
                                },
                                11,
                                "2026-10-31"
                            )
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
                    new(
                        0,
                        11,
                        0,
                        start with
                        {
                            MouseDockThresholdPx = 64,
                        },
                        HTCAPTION,
                        default,
                        500,
                        0,
                        false,
                        true
                    )
                );
                tracker.MoveStart(11, 100);
                tracker.MouseReleased(new Point { X = 900, Y = 0 }, screen, screen, 0);
                Equal<object?>(
                    null,
                    tracker.FinishMove(
                        new(0, 11, 5000, max with { MouseDockThresholdPx = 8 }, 11, "2026-10-31")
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
        foreach (
            var (gap, accepted, bucket) in new[]
            {
                (-1, false, WindowDiagnosticReason.MaxReleaseYBeforeTop),
                (0, true, WindowDiagnosticReason.MaxReleaseTopWithin2),
                (2, true, WindowDiagnosticReason.MaxReleaseTopWithin2),
                (3, false, WindowDiagnosticReason.MaxReleaseTop3To8),
                (8, false, WindowDiagnosticReason.MaxReleaseTop3To8),
                (9, false, WindowDiagnosticReason.MaxReleaseTop9To32),
                (32, false, WindowDiagnosticReason.MaxReleaseTop9To32),
                (33, false, WindowDiagnosticReason.MaxReleaseTop33To64),
                (64, false, WindowDiagnosticReason.MaxReleaseTop33To64),
                (65, false, WindowDiagnosticReason.MaxReleaseTopAbove64),
            }
        )
            Check(
                $"top release diagnostic is observational at {gap}",
                () =>
                {
                    object? Run(Action<WindowDiagnosticReason>? diagnostic)
                    {
                        var tracker = BeginTopDragFixture(start, HTCAPTION, diagnostic);
                        tracker.MouseReleased(new Point { X = 900, Y = gap }, screen, screen, 0);
                        return tracker.FinishMove(new(0, 11, 5000, max, 11, "2026-10-31"));
                    }

                    var reasons = new List<WindowDiagnosticReason>();
                    Equal(accepted, Run(null) is WindowCandidate);
                    Equal(accepted, Run(reasons.Add) is WindowCandidate);
                    Equal(true, reasons.Contains(bucket));
                }
            );
    }

    private static CandidateTracker BeginTopDragFixture(
        WindowState before,
        int hit,
        Action<WindowDiagnosticReason>? diagnostic
    )
    {
        var tracker = Tracker();
        tracker.Diagnostic = diagnostic;
        tracker.Mouse(new(0, 11, 0, before, hit, default, 500, 0, false, true));
        if (hit == 1)
            tracker.MouseMoved(new Point { X = 500, Y = 100 }, 0);
        tracker.MoveStart(11, 100);
        return tracker;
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
        var cases = new (string Name, WindowState After, int Foreground, bool Valid)[]
        {
            ("direct", max, 11, true),
            ("no-release", max, 11, false),
            ("interior", max, 11, false),
            ("cancel", max, 11, false),
            ("injected", max, 11, false),
            ("other-window", max, 12, false),
            ("process", max with { Process = 8 }, 11, false),
            ("layout", max with { DisplayLayout = "changed" }, 11, false),
            ("cross-monitor", max with { Monitor = new(1920, 0, 1920, 1080) }, 11, false),
            ("no-maximize", start, 11, false),
            ("duplicate", max, 11, true),
            ("stop", max, 11, false),
        };
        foreach (var (mode, after, foreground, valid) in cases)
            Check(
                $"direct top maximize: {mode}",
                () =>
                {
                    var tracker = Tracker();
                    tracker.Mouse(new(0, 11, 0, start, HTCAPTION, default, 500, 0, false, true));
                    tracker.MoveStart(11, 100);
                    Equal<object?>(
                        null,
                        tracker.Complete(new(0, 11, 200, start, max, 11, "2026-10-28", screen))
                    );
                    if (mode != "no-release")
                        tracker.MouseReleased(
                            new Point { X = 900, Y = mode == "interior" ? 180 : 0 },
                            screen,
                            screen,
                            mode == "injected" ? LLMHF_INJECTED : 0
                        );
                    if (mode == "cancel")
                        tracker.Key(new(0, 11, 300, start, 0x1b, false, false, 0));
                    if (mode == "stop")
                        tracker.Reset(2);
                    var result = tracker.FinishMove(
                        new(0, 11, 5000, after, foreground, "2026-10-28")
                    );
                    Equal(valid, result is WindowCandidate);
                    if (valid)
                    {
                        var evidence = (WindowCandidate)result!;
                        Equal("maximize", evidence.operation);
                        Equal("caption-top-drag", evidence.route);
                        Equal(100L, evidence.inputAgeMs);
                        sample(evidence, "W03");
                    }
                    Equal<object?>(
                        null,
                        tracker.FinishMove(new(0, 11, 5001, max, 11, "2026-10-28"))
                    );
                }
            );
    }
}
