using ShortcutExpert.Detection;
using static NativeMethods;

internal static partial class Program
{
    private static readonly List<object> compoundSamples = new();

    private static void CheckCompoundDrags()
    {
        var start = normal with
        {
            Monitor = new(-1920, 0, 1920, 1080),
            Work = new(-1920, 0, 1920, 1040),
            Dpi = 96,
            DisplayLayout = "pair",
            HorizontalPair = true,
        };
        CheckCompoundCaptionless(start);
        CheckCompoundArrangedMaximize(start);
        CheckCompoundTopTolerance(start);
        CheckCompoundReleaseReasons();
        CheckCompoundDiagnosticParity(start);
        CheckCompoundVerticalPair(start);
        CheckCompoundDockPreview(start);
        CheckCompoundSideTolerance(start);
        CheckCompoundTerminal(start);
    }

    private static void CheckCompoundCaptionless(WindowState start)
    {
        foreach (int hit in new[] { 1, -1 })
            Check(
                $"captionless cross-monitor maximize without caption hit: {hit}",
                () =>
                {
                    var before = start with { HasCaption = false };
                    var after = before with
                    {
                        Monitor = new(0, 0, 1920, 1080),
                        Work = new(0, 0, 1920, 1040),
                        Show = SW_SHOWMAXIMIZED,
                    };
                    var tracker = Tracker();
                    tracker.Mouse(new(0, 11, 0, before, hit, default, 500, 0, false, true));
                    tracker.MouseMoved(new Point { X = -500, Y = 200 }, 0);
                    tracker.MoveStart(11, 100);
                    tracker.MouseReleased(
                        new Point { X = 900, Y = 0 },
                        after.Monitor,
                        after.Work,
                        0
                    );
                    Equal(
                        true,
                        tracker.FinishMove(new(0, 11, 5000, after, 11, "2026-10-28"))
                            is CompoundMoveResult { Terminal: "maximized" }
                    );
                }
            );
    }

    private static void CheckCompoundArrangedMaximize(WindowState start)
    {
        Check(
            "arranged origin maximizes across monitors with representative terminal shortcut",
            () =>
            {
                var before = start with { Arranged = true };
                var after = start with
                {
                    Monitor = new(0, 0, 1920, 1080),
                    Work = new(0, 0, 1920, 1040),
                    Show = SW_SHOWMAXIMIZED,
                };
                var tracker = Tracker();
                tracker.Mouse(new(0, 11, 0, before, 1, default, 500, 0, false, true));
                tracker.MoveStart(11, 100);
                tracker.MouseReleased(new Point { X = 900, Y = 0 }, after.Monitor, after.Work, 0);
                var result =
                    tracker.FinishMove(new(0, 11, 500, after, 11, "2026-10-28"))
                    as CompoundMoveResult;
                Equal(true, result is not null);
                var emitted = new List<object>();
                var protocol = new CandidateSink(emitted.Add);
                protocol.Start(1, 2);
                protocol.Compound(1, "2026-10-28", result!);
                Equal(
                    true,
                    (
                        (CompoundDragEvidence)((CandidateEnvelope)emitted[0]).evidence
                    ).terminalEquivalent
                );
                compoundSamples.Add(emitted[0]);
            }
        );
    }

    private static void CheckCompoundTopTolerance(WindowState start)
    {
        foreach (int gap in new[] { 3, 8, 33, 64, 65, 500 })
            Check(
                $"cross-monitor top preview is atomic within OS threshold {gap}",
                () =>
                {
                    var before = start with { MouseDockThresholdPx = 64 };
                    var destination = new MonitorBounds(0, 0, 1920, 1080);
                    var work = destination with { height = 1040 };
                    var after = before with
                    {
                        Monitor = destination,
                        Work = work,
                        Show = SW_SHOWMAXIMIZED,
                    };
                    var tracker = Tracker();
                    tracker.Mouse(new(0, 11, 0, before, HTCAPTION, default, 500, 0, false, true));
                    tracker.MoveStart(11, 100);
                    tracker.MouseReleased(new Point { X = 900, Y = gap }, destination, work, 0);
                    var result = tracker.FinishMove(new(0, 11, 5000, after, 11, "2026-10-31"));
                    Equal(gap <= 64, result is CompoundMoveResult);
                    if (gap > 64)
                        Equal<object?>(null, result); // no partial W02 fallback
                }
            );
    }

    private static void CheckCompoundReleaseReasons()
    {
        Check(
            "release diagnostic distinguishes event, physical cursor and prior corner contact",
            () =>
            {
                var probe = new WindowDragReleaseProbe();
                var reasons = new List<WindowDiagnosticReason>();
                var monitor = new MonitorBounds(0, -1440, 2560, 1440);
                var work = monitor with { height = 1392 };
                var corner = new Point { X = 0, Y = -1440 };
                var inside = new Point { X = 80, Y = -1300 };
                probe.Sample(new Point { X = 300, Y = 100 }, 0);
                probe.Sample(corner, 0);
                probe.Record(inside, monitor, work, corner, inside, reasons.Add);
                foreach (
                    var reason in new[]
                    {
                        WindowDiagnosticReason.ReleaseWorkLeftSame,
                        WindowDiagnosticReason.ReleaseWorkLeft65To128,
                        WindowDiagnosticReason.ReleaseBeforeFar,
                        WindowDiagnosticReason.ReleaseAfterEqual,
                        WindowDiagnosticReason.ReleaseObserverCursorShift,
                        WindowDiagnosticReason.DragExtremaAtMonitorTopLeft,
                        WindowDiagnosticReason.DragExtremaAtWorkTopLeft,
                        WindowDiagnosticReason.DragLastAtMonitorLeft,
                        WindowDiagnosticReason.ReleaseLastMotionFar,
                    }
                )
                    Equal(true, reasons.Contains(reason));
                Equal(false, reasons.Contains(WindowDiagnosticReason.ReleaseEventAtMonitorLeft));
                reasons.Clear();
                probe = new();
                probe.Sample(corner, LLMHF_INJECTED);
                probe.Record(corner, monitor, work with { x = 80 }, null, null, reasons.Add);
                foreach (
                    var reason in new[]
                    {
                        WindowDiagnosticReason.ReleaseWorkLeftDifferent,
                        WindowDiagnosticReason.ReleaseEventAtMonitorLeft,
                        WindowDiagnosticReason.ReleaseBeforeUnavailable,
                        WindowDiagnosticReason.ReleaseAfterUnavailable,
                        WindowDiagnosticReason.DragInjectedMotionObserved,
                        WindowDiagnosticReason.DragLastMotionInjected,
                    }
                )
                    Equal(true, reasons.Contains(reason));
                Equal(false, reasons.Contains(WindowDiagnosticReason.DragExtremaAtMonitorTopLeft));
            }
        );
    }

    private static void CheckCompoundDiagnosticParity(WindowState start)
    {
        Check(
            "release diagnostic cannot change edge admission and retires with the drag",
            () =>
            {
                var monitor = new MonitorBounds(0, 0, 1920, 1080);
                var work = new MonitorBounds(0, 0, 1920, 1040);
                var after = start with
                {
                    Monitor = monitor,
                    Work = work,
                    Arranged = true,
                    Frame = new(0, 0, 960, 520),
                };
                foreach (int distance in new[] { 0, 80 })
                {
                    object? Run(bool diagnostics)
                    {
                        var tracker = Tracker();
                        var reasons = new List<WindowDiagnosticReason>();
                        if (diagnostics)
                            tracker.Diagnostic = reasons.Add;
                        tracker.Mouse(
                            new(0, 11, 0, start, HTCAPTION, default, 500, 0, false, true)
                        );
                        tracker.MoveStart(11, 100);
                        tracker.MouseMoved(default, 0);
                        tracker.MouseReleased(
                            new PointerRelease(new Point { X = distance, Y = 0 }, 0)
                            {
                                Monitor = monitor,
                                Work = work,
                                Physical = (default(Point), default(Point)),
                            }
                        );
                        Equal(diagnostics, reasons.Contains(WindowDiagnosticReason.ReleaseSampled));
                        var result = tracker.FinishMove(new(0, 11, 5000, after, 11, "2026-10-28"));
                        Equal(false, tracker.HasDrag);
                        int count = reasons.Count;
                        tracker.MouseMoved(default, 0);
                        tracker.MouseReleased(default, monitor, work, 0);
                        Equal(count, reasons.Count);
                        return result;
                    }
                    var expected = Run(false);
                    Equal(expected, Run(true));
                    Equal(distance == 0, expected is CompoundMoveResult);
                }
            }
        );
    }

    private static void CheckCompoundVerticalPair(WindowState start)
    {
        Check(
            "vertical compound carries stable two-display proof without a spatial left/right direction",
            () =>
            {
                var upper = new MonitorBounds(-1920, -1440, 2560, 1440);
                foreach (bool proven in new[] { false, true })
                {
                    var before = start with { TwoDisplayPair = proven };
                    var after = before with
                    {
                        Monitor = upper,
                        Work = upper with { height = 1400 },
                        Show = SW_SHOWMAXIMIZED,
                        HorizontalPair = false,
                        TwoDisplayPair = true,
                    };
                    var tracker = Tracker();
                    tracker.Mouse(new(0, 11, 0, before, HTCAPTION, default, 500, 0, false, true));
                    tracker.MoveStart(11, 100);
                    tracker.MouseReleased(
                        new Point { X = upper.x + 500, Y = upper.y },
                        upper,
                        after.Work,
                        0
                    );
                    var result =
                        tracker.FinishMove(new(0, 11, 500, after, 11, "2026-10-28"))
                        as CompoundMoveResult;
                    Equal(true, result is not null);
                    Equal(proven, result!.TwoDisplayLayoutConfirmed);
                    Equal<string?>(null, result.MoveDirection);
                    var emitted = new List<object>();
                    var protocol = new CandidateSink(emitted.Add);
                    protocol.Start(1, 2);
                    protocol.Compound(1, "2026-10-28", result);
                    Equal(
                        proven,
                        (
                            (CompoundDragEvidence)((CandidateEnvelope)emitted[0]).evidence
                        ).twoDisplayLayoutConfirmed
                    );
                }
            }
        );
    }

    private static void CheckCompoundDockPreview(WindowState start) =>
        Check(
            "OS docking preview remains one compound result or rejects both operations",
            () =>
                CheckCompoundQuarterDistances(
                    start with
                    {
                        MouseDockThresholdPx = 64,
                    },
                    [33, 64, 65, 500],
                    64
                )
        );

    private static void CheckCompoundSideTolerance(WindowState start) =>
        Check(
            "compound quarter shares the side tolerance without emitting a partial monitor move",
            () => CheckCompoundQuarterDistances(start, [8, 9], 8)
        );

    private static void CheckCompoundQuarterDistances(
        WindowState before,
        int[] distances,
        int tolerance
    )
    {
        var monitor = new MonitorBounds(0, 0, 1920, 1080);
        var work = new MonitorBounds(0, 0, 1920, 1040);
        var after = before with
        {
            Monitor = monitor,
            Work = work,
            Arranged = true,
            Frame = new(0, 0, 960, 520),
        };
        foreach (int distance in distances)
        {
            var tracker = Tracker();
            tracker.Mouse(new(0, 11, 0, before, HTCAPTION, default, 500, 0, false, true));
            tracker.MoveStart(11, 100);
            tracker.MouseReleased(new Point { X = distance, Y = 0 }, monitor, work, 0);
            var result = tracker.FinishMove(new(0, 11, 5000, after, 11, "2026-10-28"));
            Equal(distance <= tolerance, result is CompoundMoveResult);
            if (distance > tolerance)
                Equal<object?>(null, result);
        }
    }

    private static void CheckCompoundTerminal(WindowState start)
    {
        foreach (string terminal in new[] { "maximized", "left-top", "right-bottom" })
        foreach (
            string mode in new[]
            {
                "valid",
                "direction-unknown",
                "no-release",
                "injected",
                "release-injected",
                "conflict",
                "cancel",
                "process",
                "layout",
                "window",
                "foreground",
                "return",
                "interior",
                "program",
                "stop",
                "destroy",
            }
        )
            Check(
                $"compound {terminal}/{mode}",
                () =>
                {
                    var tracker = Tracker();
                    var destination = PrepareCompoundTarget(start, terminal, mode);
                    var after = destination.State;
                    BeginCompoundDrag(start, mode, tracker);
                    // Both restoration and an intermediate half belong to the pending drag.
                    UpdateCompoundDrag(start, mode, tracker, destination);
                    ReleaseCompoundDrag(terminal, mode, tracker, after);
                    InterruptCompoundDrag(mode, tracker);
                    var result = tracker.FinishMove(
                        new(
                            0,
                            mode == "window" ? 12 : 11,
                            5000,
                            after,
                            mode == "foreground" ? 12 : 11,
                            "2026-10-28"
                        )
                    );
                    AssertCompoundResult(mode, tracker, after, result);
                }
            );
    }

    private sealed record CompoundDestination(MonitorBounds Monitor, WindowState State);

    private static CompoundDestination PrepareCompoundTarget(
        WindowState start,
        string terminal,
        string mode
    )
    {
        var monitor = new MonitorBounds(0, 0, 1920, 1080);
        var work = new MonitorBounds(0, 0, 1920, 1040);
        var after = start with
        {
            Monitor = monitor,
            Work = work,
            Show = terminal == "maximized" ? SW_SHOWMAXIMIZED : SW_SHOWNORMAL,
            Arranged = terminal != "maximized",
            Frame = terminal == "left-top" ? new(0, 0, 960, 520) : new(960, 520, 960, 520),
        };
        if (mode == "direction-unknown")
            after = after with { HorizontalPair = false };
        if (mode == "process")
            after = after with { Process = 8 };
        if (mode == "layout")
            after = after with { DisplayLayout = "changed" };
        if (mode == "return")
            after = after with { Monitor = start.Monitor, Work = start.Work };
        return new(monitor, after);
    }

    private static void BeginCompoundDrag(WindowState start, string mode, CandidateTracker tracker)
    {
        if (mode != "program")
            tracker.Mouse(
                new(
                    0,
                    11,
                    0,
                    start,
                    HTCAPTION,
                    default,
                    500,
                    mode == "injected" ? LLMHF_INJECTED : 0,
                    false,
                    true
                )
            );
        tracker.MoveStart(11, 100);
    }

    private static void UpdateCompoundDrag(
        WindowState start,
        string mode,
        CandidateTracker tracker,
        CompoundDestination destination
    )
    {
        var (monitor, after) = destination;
        if (mode != "program")
            Equal<object?>(
                null,
                tracker.Complete(
                    new(
                        0,
                        11,
                        200,
                        start with
                        {
                            Show = SW_SHOWMAXIMIZED,
                        },
                        start,
                        11,
                        "2026-10-28",
                        start.Monitor
                    )
                )
            );
        if (mode != "program")
            Equal<object?>(
                null,
                tracker.Complete(
                    new(
                        0,
                        11,
                        250,
                        start,
                        after with
                        {
                            Arranged = true,
                            Frame = new(0, 0, 960, 1040),
                        },
                        11,
                        "2026-10-28",
                        monitor
                    )
                )
            );
    }

    private static void ReleaseCompoundDrag(
        string terminal,
        string mode,
        CandidateTracker tracker,
        WindowState after
    )
    {
        if (mode != "no-release")
            tracker.MouseReleased(
                new Point
                {
                    X =
                        mode == "interior" ? 500
                        : terminal == "right-bottom" ? 1919
                        : 0,
                    Y =
                        mode == "interior" ? 180
                        : terminal == "right-bottom" ? 1039
                        : 0,
                },
                after.Monitor,
                after.Work,
                mode == "release-injected" ? LLMHF_INJECTED : 0
            );
    }

    private static void InterruptCompoundDrag(string mode, CandidateTracker tracker)
    {
        if (mode is "cancel" or "conflict")
            tracker.Key(
                new(0, 11, 300, null, mode == "cancel" ? 0x1bu : VK_SHIFT, false, false, 0)
            );
        if (mode == "foreground")
            tracker.ForegroundChanged(12);
        if (mode == "stop")
            tracker.Reset(2);
        if (mode == "destroy")
            tracker.Forget(11);
    }

    private static void AssertCompoundResult(
        string mode,
        CandidateTracker tracker,
        WindowState after,
        object? result
    )
    {
        bool accepted = mode is "valid" or "direction-unknown";
        Equal(accepted, result is CompoundMoveResult);
        if (result is CompoundMoveResult compound)
        {
            var emitted = new List<object>();
            var protocol = new CandidateSink(emitted.Add);
            protocol.Start(1, 2);
            protocol.Compound(1, "2026-10-28", compound);
            Equal(1, emitted.Count);
            compoundSamples.Add(emitted[0]);
            protocol.Stop();
            protocol.Compound(1, "2026-10-28", compound);
            Equal(1, emitted.Count);
        }
        Equal<object?>(null, tracker.FinishMove(new(0, 11, 5001, after, 11, "2026-10-28")));
    }
}
