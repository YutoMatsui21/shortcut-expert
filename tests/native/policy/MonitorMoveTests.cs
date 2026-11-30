using static NativeMethods;

internal static partial class Program
{
    private static readonly List<object> monitorMoveSamples = new();

    private static void CheckMonitorMoves()
    {
        var source = normal with
        {
            Monitor = new(-1920, 0, 1920, 1080),
            Work = new(-1920, 0, 1920, 1040),
            Dpi = 96,
            DisplayLayout = "stable-pair",
            HorizontalPair = true,
        };
        var to = source with { Monitor = new(0, 0, 1920, 1080), Work = new(0, 0, 1920, 1040) };
        CheckMonitorMoveCaption(source, to);
        CheckMonitorMoveReleaseEvidence(source, to);
        CheckMonitorMoveForeground(source, to);
        CheckMonitorMoveTopology(source, to);
        CheckMonitorMoveDrag(source, to);
        CheckMonitorMoveKey(source, to);
        CheckMonitorMoveHeldRepeat(source, to);
        CheckMonitorMoveTopTerminal(source, to);
    }

    private static void CheckMonitorMoveCaption(WindowState source, WindowState to)
    {
        foreach (bool inputCaption in new[] { false, true })
            Check(
                $"monitor key retains caption requirement; drag accepts captionless input/result: {inputCaption}",
                () =>
                {
                    var before = source with { HasCaption = inputCaption };
                    var after = to with { HasCaption = !inputCaption };
                    var tracker = Tracker();
                    tracker.Key(new(0, 11, 0, before, VK_RIGHT, true, false, 0, true));
                    tracker.KeyReleased(VK_RIGHT);
                    Equal(
                        false,
                        tracker.Complete(
                            new(0, 11, 200, before, after, 11, "2026-10-28", after.Monitor)
                        )
                            is WindowCandidate { origin: "mouse", targetMatched: true }
                    );
                    tracker = Tracker();
                    tracker.Mouse(new(0, 11, 0, before, HTCAPTION, default, 500, 0, false, true));
                    tracker.MoveStart(11, 100);
                    tracker.MouseReleased(default, after.Monitor, after.Work, 0);
                    Equal(
                        true,
                        tracker.FinishMove(new(0, 11, 200, after, 11, "2026-10-28"))
                            is WindowCandidate
                    );
                }
            );
    }

    private static void CheckMonitorMoveReleaseEvidence(WindowState source, WindowState to)
    {
        foreach (string operation in new[] { "move", "maximize" })
        foreach (int hit in new[] { HTCAPTION, 1, -1, 10 })
        foreach (
            string mode in new[]
            {
                "accepted",
                "no-start",
                "no-end",
                "no-down",
                "no-release",
                "released-before-start",
                "injected",
                "injected-release",
                "injected-motion",
                "modifier",
                "key",
                "right-click",
                "foreground-away",
                "unmatched",
                "other-window",
                "process",
                "expired",
                "cursor-only",
                "layout",
            }
        )
            Check(
                $"independent physical drag {operation}/{hit}/{mode}",
                () => CheckPhysicalDrag(source, to, new(operation, hit, mode))
            );
    }

    private sealed record ReleaseCase(string Operation, int Hit, string Mode);

    private static void CheckPhysicalDrag(WindowState source, WindowState to, ReleaseCase scenario)
    {
        var (operation, hit, mode) = scenario;
        var before = source with { HasCaption = false };
        var after = PhysicalDragTarget(source, to, scenario, before);
        var tracker = Tracker();
        BeginReleaseFixture(scenario, before, tracker);
        ReleaseFixture(to, scenario, after, tracker);
        if (mode == "no-end")
        {
            AssertDragWithoutCompletion(tracker, before, after);
            return;
        }
        var result = tracker.FinishMove(
            new(0, mode == "other-window" ? 12 : 11, 200, after, 11, "2026-10-28")
        );
        AssertReleaseFixture(operation, hit, mode, result);
    }

    private static WindowState PhysicalDragTarget(
        WindowState source,
        WindowState to,
        ReleaseCase scenario,
        WindowState before
    )
    {
        var (operation, _, mode) = scenario;
        var after = (operation == "move" ? to : source with { Show = SW_SHOWMAXIMIZED }) with
        {
            HasCaption = false,
        };
        if (mode == "process")
            after = after with { Process = 88 };
        if (mode == "layout")
            after = after with { DisplayLayout = "changed" };
        if (mode == "cursor-only")
            return before;
        return after;
    }

    private static void AssertDragWithoutCompletion(
        CandidateTracker tracker,
        WindowState before,
        WindowState after
    )
    {
        Equal(
            false,
            tracker.Complete(new(0, 11, 200, before, after, 11, "2026-10-28", after.Monitor))
                is WindowCandidate { origin: "mouse", targetMatched: true }
        );
    }

    private static void BeginReleaseFixture(
        ReleaseCase scenario,
        WindowState before,
        CandidateTracker tracker
    )
    {
        var (_, hit, mode) = scenario;
        if (mode != "no-down")
            tracker.Mouse(
                new(
                    0,
                    11,
                    0,
                    before,
                    hit,
                    default,
                    500,
                    mode == "injected" ? LLMHF_INJECTED : 0,
                    mode == "modifier",
                    mode != "unmatched"
                )
            );
        tracker.MouseMoved(
            new Point { X = 500, Y = 100 },
            mode == "injected-motion" ? LLMHF_INJECTED : 0
        );
        InterruptPhysicalDrag(tracker, before, mode);
        if (mode != "no-start")
            tracker.MoveStart(11, mode == "expired" ? 1001 : 100);
    }

    private static void InterruptPhysicalDrag(
        CandidateTracker tracker,
        WindowState before,
        string mode
    )
    {
        if (mode == "released-before-start")
            tracker.MouseReleased(default, before.Monitor, before.Work, 0);
        if (mode == "key")
            tracker.Key(new(0, 11, 50, before, VK_SHIFT, false, false, 0));
        if (mode == "right-click")
            tracker.MouseMessage(WM_RBUTTONDOWN);
        if (mode == "foreground-away")
        {
            tracker.ForegroundChanged(12);
            tracker.ForegroundChanged(11);
        }
    }

    private static void ReleaseFixture(
        WindowState to,
        ReleaseCase scenario,
        WindowState after,
        CandidateTracker tracker
    )
    {
        var (operation, _, mode) = scenario;
        if (mode != "no-release")
            tracker.MouseReleased(
                new Point
                {
                    X = operation == "move" ? 500 : -500,
                    Y = operation == "move" ? 400 : 0,
                },
                mode == "cursor-only" ? to.Monitor : after.Monitor,
                mode == "cursor-only" ? to.Work : after.Work,
                mode == "injected-release" ? LLMHF_INJECTED : 0
            );
    }

    private static void AssertReleaseFixture(string operation, int hit, string mode, object? result)
    {
        Equal(mode == "accepted" && hit != 10, result is WindowCandidate);
        if (result is WindowCandidate value)
        {
            Equal(operation == "move" ? "monitor-move" : "maximize", value.operation);
            Equal(true, value.targetMatched && !value.injected && !value.conflicted);
            if (operation == "move")
            {
                Equal(true, value.moveConfirmed);
                monitorMoveSamples.Add(
                    new
                    {
                        candidate = CandidateProtocol.V2(
                            value,
                            2000 + monitorMoveSamples.Count,
                            2000 + monitorMoveSamples.Count
                        ),
                        expected = "W02",
                    }
                );
            }
        }
    }

    private static void CheckMonitorMoveForeground(WindowState source, WindowState to)
    {
        foreach (
            string mode in new[]
            {
                "accepted",
                "same-monitor",
                "no-release",
                "release-monitor",
                "release-work",
                "end-state",
                "unstable",
                "injected",
                "unmatched",
                "foreground",
            }
        )
            Check(
                $"normal monitor drag diagnostics preserve decision: {mode}",
                () =>
                {
                    var after = mode switch
                    {
                        "same-monitor" => source,
                        "end-state" => to with { Arranged = null },
                        "unstable" => to with { Dpi = 0 },
                        _ => to,
                    };
                    object? Run(Action<WindowDiagnosticReason>? diagnostic)
                    {
                        var tracker = Tracker();
                        tracker.Diagnostic = diagnostic;
                        tracker.Mouse(
                            new(
                                0,
                                11,
                                0,
                                source,
                                HTCAPTION,
                                default,
                                500,
                                mode == "injected" ? LLMHF_INJECTED : 0,
                                false,
                                mode != "unmatched"
                            )
                        );
                        tracker.MoveStart(11, 100);
                        if (mode != "no-release")
                            tracker.MouseReleased(
                                default,
                                mode == "release-monitor" ? source.Monitor : after.Monitor,
                                mode == "release-work" ? source.Work : after.Work,
                                0
                            );
                        return tracker.FinishMove(
                            new(0, 11, 500, after, mode == "foreground" ? 12 : 11, "2026-10-28")
                        );
                    }
                    var reasons = new List<string>();
                    var expected = Run(null);
                    var actual = Run(r => reasons.Add(r.ToString()));
                    Equal(expected, actual);
                    Equal(mode == "accepted", actual is WindowCandidate);
                    AssertMonitorMoveReason(mode, reasons);
                }
            );
    }

    private static readonly Dictionary<string, string> monitorMoveReasons = new()
    {
        ["accepted"] = "MoveAccepted",
        ["same-monitor"] = "MoveSameMonitor",
        ["no-release"] = "DragReleaseUnknown",
        ["release-monitor"] = "MoveReleaseMonitorMismatch",
        ["release-work"] = "MoveReleaseWorkMismatch",
        ["end-state"] = "MoveEndStateInvalid",
        ["unstable"] = "MoveUnstable",
        ["foreground"] = "MoveForegroundMismatch",
    };

    private static void AssertMonitorMoveReason(string mode, List<string> reasons)
    {
        string reason = monitorMoveReasons.GetValueOrDefault(mode, "MoveInputInvalid");
        Equal(true, reasons.Contains(reason));
    }

    private static void CheckMonitorMoveTopology(WindowState source, WindowState to)
    {
        Check(
            "two-display proof excludes incomplete, overlapping and three-display layouts",
            () =>
            {
                var upper = new MonitorBounds(-1920, -1440, 2560, 1440);
                Equal(true, MonitorMovePolicy.TwoDisplays(new[] { source.Monitor!, upper }));
                Equal(
                    true,
                    MonitorMovePolicy.TwoDisplays(
                        new[] { source.Monitor!, to.Monitor! with { y = -300 } }
                    )
                );
                Equal(false, MonitorMovePolicy.TwoDisplays(new[] { source.Monitor! }));
                Equal(
                    false,
                    MonitorMovePolicy.TwoDisplays(new[] { source.Monitor!, upper, to.Monitor! })
                );
                Equal(
                    false,
                    MonitorMovePolicy.TwoDisplays(new[] { source.Monitor!, source.Monitor! })
                );
                Equal(
                    false,
                    MonitorMovePolicy.TwoDisplays(
                        new[] { source.Monitor!, source.Monitor! with { y = -100 } }
                    )
                );
                Equal(
                    false,
                    MonitorMovePolicy.TwoDisplays(
                        new[] { source.Monitor!, upper with { width = 0 } }
                    )
                );
                foreach (bool proven in new[] { false, true })
                {
                    var tracker = Tracker();
                    var before = source with { TwoDisplayPair = proven };
                    var after = to with
                    {
                        Monitor = upper,
                        Work = upper with { height = 1400 },
                        HorizontalPair = false,
                        TwoDisplayPair = true,
                    };
                    tracker.Mouse(new(0, 11, 0, before, HTCAPTION, default, 500, 0, false, true));
                    tracker.MoveStart(11, 100);
                    tracker.MouseReleased(
                        new Point { X = upper.x + 500, Y = upper.y + 400 },
                        upper,
                        after.Work,
                        0
                    );
                    var result =
                        tracker.FinishMove(new(0, 11, 500, after, 11, "2026-10-28"))
                        as WindowCandidate;
                    Equal(true, result is not null);
                    Equal(proven, result!.twoDisplayLayoutConfirmed);
                    Equal<string?>(null, result.moveDirection);
                    var wire = CandidateProtocol.V2(result, 1, 1).evidence as WindowEvidence;
                    Equal(proven, wire!.result.twoDisplayLayoutConfirmed);
                }
            }
        );
    }

    private static void CheckMonitorMoveDrag(WindowState source, WindowState to)
    {
        foreach (
            string mode in new[]
            {
                "normal",
                "maximized-start",
                "vertical",
                "unaligned",
                "mixed-dpi",
                "no-release",
                "cancel",
                "injected",
                "conflict",
                "other-target",
                "process",
                "layout",
                "unknown-layout",
                "dpi-change",
                "return",
                "half",
                "maximized-end",
                "unknown-arranged",
                "program",
                "stop",
            }
        )
            Check($"W02 terminal drag {mode}", () => CheckTerminalMove(source, to, mode));
    }

    private static void CheckTerminalMove(WindowState source, WindowState to, string mode)
    {
        var tracker = Tracker();
        var before = mode == "maximized-start" ? source with { Show = SW_SHOWMAXIMIZED } : source;
        var after = MonitorMoveTerminal(source, to, mode);
        BeginMonitorDrag(to, mode, tracker, before);
        EndMonitorDrag(mode, tracker, after);
        var result = tracker.FinishMove(
            new(0, mode == "other-target" ? 12 : 11, 5000, after, 11, "2026-10-28")
        );
        AssertMonitorDrag(mode, tracker, after, result);
    }

    private static WindowState MonitorMoveTerminal(WindowState source, WindowState to, string mode)
    {
        if (mode is "left" or "return" or "single")
            return source;
        if (mode == "dpi-change")
            return source with { Dpi = 144 };
        if (mode is "vertical" or "unaligned" or "mixed-dpi")
            return MismatchedMonitorPair(to, mode);
        return ChangeMoveTerminal(to, mode);
    }

    private static WindowState MismatchedMonitorPair(WindowState to, string mode) =>
        mode switch
        {
            "vertical" => to with
            {
                Monitor = new(-1920, -1080, 1920, 1080),
                HorizontalPair = false,
            },
            "unaligned" => to with { Monitor = new(0, -300, 1920, 1080), HorizontalPair = false },
            _ => to with { Dpi = 144, HorizontalPair = false },
        };

    private static WindowState ChangeMoveTerminal(WindowState to, string mode)
    {
        if (mode is "layout" or "unknown-layout")
            return to with { DisplayLayout = mode == "layout" ? "changed" : null };
        if (mode == "process")
            return to with { Process = 8 };
        if (mode == "unknown-dpi")
            return to with { Dpi = 0 };
        return ChangeMovePlacement(to, mode);
    }

    private static WindowState ChangeMovePlacement(WindowState to, string mode) =>
        mode switch
        {
            "half" => to with { Arranged = true },
            "maximized-end" => to with { Show = SW_SHOWMAXIMIZED },
            "unknown-arranged" => to with { Arranged = null },
            _ => to,
        };

    private static void BeginMonitorDrag(
        WindowState to,
        string mode,
        CandidateTracker tracker,
        WindowState before
    )
    {
        if (mode != "program")
            tracker.Mouse(
                new(
                    0,
                    11,
                    0,
                    before,
                    HTCAPTION,
                    default,
                    500,
                    mode == "injected" ? LLMHF_INJECTED : 0,
                    false,
                    true
                )
            );
        tracker.MoveStart(11, 100);
        Equal<object?>(
            null,
            tracker.Complete(new(0, 11, 200, before, to, 11, "2026-10-28", to.Monitor))
        );
    }

    private static void EndMonitorDrag(string mode, CandidateTracker tracker, WindowState after)
    {
        if (mode is "cancel" or "conflict")
            tracker.Key(
                new(0, 11, 300, null, mode == "cancel" ? 0x1Bu : VK_SHIFT, false, false, 0)
            );
        if (mode != "no-release")
            tracker.MouseReleased(
                new Point { X = after.Monitor!.x + 500, Y = after.Monitor.y + 400 },
                after.Monitor,
                after.Work,
                0
            );
        if (mode == "stop")
            tracker.Reset(2);
    }

    private static void AssertMonitorDrag(
        string mode,
        CandidateTracker tracker,
        WindowState after,
        object? result
    )
    {
        bool accepted =
            mode is "normal" or "maximized-start" or "vertical" or "unaligned" or "mixed-dpi";
        Equal(accepted, result is WindowCandidate);
        if (result is WindowCandidate c)
        {
            Equal("monitor-move", c.operation);
            Equal<string?>(
                mode is "vertical" or "unaligned" or "mixed-dpi" ? null : "right",
                c.moveDirection
            );
            int id = 2000 + monitorMoveSamples.Count;
            monitorMoveSamples.Add(
                new { candidate = CandidateProtocol.V2(c, id, id), expected = "W02" }
            );
        }
        Equal<object?>(null, tracker.FinishMove(new(0, 11, 5001, after, 11, "2026-10-28")));
    }

    private static void CheckMonitorMoveKey(WindowState source, WindowState to)
    {
        foreach (
            string mode in new[]
            {
                "right",
                "left",
                "vertical",
                "unaligned",
                "mixed-dpi",
                "return",
                "single",
                "layout",
                "unknown-layout",
                "unknown-dpi",
                "injected",
                "modifier",
                "foreground",
                "process",
                "program",
                "stop",
                "expired",
            }
        )
            Check($"W02 key {mode}", () => CheckMonitorMoveShortcut(source, to, mode));
    }

    private static void CheckMonitorMoveShortcut(WindowState source, WindowState to, string mode)
    {
        var tracker = Tracker();
        var before = source;
        var after = MonitorMoveTerminal(source, to, mode);
        if (mode == "left")
            before = to;
        uint key = (uint)(mode == "left" ? VK_LEFT : VK_RIGHT);
        if (mode != "program")
            tracker.Key(
                new(
                    0,
                    11,
                    0,
                    before,
                    key,
                    true,
                    false,
                    mode == "injected" ? LLKHF_INJECTED : 0,
                    Shift: true
                )
            );
        SettleMonitorKey(mode, tracker, (before, after), key);
        var result =
            tracker.Complete(
                new(
                    0,
                    11,
                    mode == "expired" ? 1001 : 100,
                    before,
                    after,
                    11,
                    "2026-10-28",
                    after.Monitor
                )
            ) as WindowCandidate;
        AssertMonitorKey(mode, tracker, after, result);
    }

    private static void SettleMonitorKey(
        string mode,
        CandidateTracker tracker,
        (WindowState Before, WindowState After) states,
        uint key
    )
    {
        var (before, after) = states;
        Equal<object?>(
            null,
            tracker.Complete(new(0, 11, 20, before, after, 11, "2026-10-28", after.Monitor))
        );
        tracker.KeyReleased(key);
        if (mode == "modifier")
            tracker.Key(new(0, 11, 10, null, VK_CONTROL, false, false, 0));
        if (mode == "foreground")
            tracker.ForegroundChanged(12);
        if (mode == "stop")
            tracker.Reset(2);
    }

    private static void AssertMonitorKey(
        string mode,
        CandidateTracker tracker,
        WindowState after,
        WindowCandidate? result
    )
    {
        bool accepted = mode is "right" or "left" or "vertical" or "unaligned" or "mixed-dpi";
        if (accepted)
            Equal(true, result is not null);
        if (result is not null)
        {
            int id = 2000 + monitorMoveSamples.Count;
            monitorMoveSamples.Add(
                new
                {
                    candidate = CandidateProtocol.V2(result, id, id),
                    expected = accepted ? "W02" : null,
                }
            );
        }
        else
            Equal(false, accepted);
        Equal<object?>(
            null,
            tracker.Complete(new(0, 11, 101, after, after, 11, "2026-10-28", after.Monitor))
        );
    }

    private static void CheckMonitorMoveHeldRepeat(WindowState source, WindowState to)
    {
        Check(
            "W02 held repeat compares the original monitor with the release result",
            () =>
            {
                var tracker = Tracker();
                tracker.Key(new(0, 11, 0, source, VK_RIGHT, true, false, 0, Shift: true));
                Equal<object?>(
                    null,
                    tracker.Complete(new(0, 11, 20, source, to, 11, "2026-10-28", to.Monitor))
                );
                tracker.Key(new(0, 11, 50, to, VK_RIGHT, true, false, 0, Shift: true));
                tracker.KeyReleased(VK_RIGHT);
                Equal<object?>(
                    null,
                    tracker.FinishKey(new(0, 11, 100, source, false, "2026-10-28"))
                );
            }
        );
    }

    private static void CheckMonitorMoveTopTerminal(WindowState source, WindowState to)
    {
        Check(
            "W02 cross-monitor top terminal is retained locally without a partial candidate",
            () =>
            {
                var tracker = Tracker();
                tracker.Mouse(new(0, 11, 0, source, HTCAPTION, default, 500, 0, false, true));
                tracker.MoveStart(11, 100);
                tracker.MouseReleased(new Point { X = 500, Y = 0 }, to.Monitor, to.Work, 0);
                var terminal =
                    tracker.FinishMove(
                        new(0, 11, 5000, to with { Show = SW_SHOWMAXIMIZED }, 11, "2026-10-28")
                    ) as CompoundMoveResult;
                Equal(true, terminal is not null);
                Equal(source.Monitor, terminal!.FromMonitor);
                Equal(to.Monitor, terminal.ToMonitor);
                Equal("maximized", terminal.Terminal);
                Equal(1, terminal.Transaction);
            }
        );
    }
}
