using static NativeMethods;

internal static partial class Program
{
    private static List<object> CheckPlacement()
    {
        var output = new List<object>();
        var monitor = new MonitorBounds(-1921, -1200, 1921, 1200);
        var work = new MonitorBounds(-1921, -1160, 1921, 1120);
        var start = normal with
        {
            Monitor = monitor,
            Work = work,
            Dpi = 144,
            DisplayLayout = "stable",
            Frame = new(-1700, -1000, 600, 600),
        };
        CheckPlacementCaption(start, monitor, work);
        CheckPlacementDockSettings();
        CheckPlacementDockPreview(start, work);
        CheckPlacementNaturalEdge(start, work);
        CheckPlacementDiagnostics(start, monitor, work);
        CheckPlacementPhysicalUnits(start, monitor, work);
        CheckPlacementKeyAndDrag(start, output);
        CheckPlacementConsecutiveKeys(start, output);
        CheckPlacementUnknownStart(start);
        CheckPlacementBothWinKeys(start, output);
        CheckPlacementInjectedRepeat(start);
        CheckPlacementArrangedMaximize(start, monitor, output);
        CheckPlacementRepeatedMonitorMoves(start);
        CheckPlacementNonstandardMaximize(start, monitor);
        CheckPlacementMaximizeSeries(start, output);
        CheckPlacementRejectedKeys(start, monitor, work);
        CheckPlacementRejectedDrags(start, monitor, work);
        return output;
    }

    private static WindowState Placed(WindowState start, string side, string vertical) =>
        start with
        {
            Arranged = true,
            Frame = new(
                start.Work!.x + (side == "left" ? 0 : start.Work!.width / 2),
                start.Work!.y + (vertical == "bottom" ? start.Work!.height / 2 : 0),
                side == "left" ? start.Work!.width / 2 : start.Work!.width - start.Work!.width / 2,
                vertical == "half" ? start.Work!.height : start.Work!.height / 2
            ),
        };

    private static void PlacementSample(
        List<object> output,
        PlacementResult result,
        string? expected
    )
    {
        int id = 1000 + output.Count;
        output.Add(
            new
            {
                candidate = new CandidateEnvelope(
                    "candidate",
                    2,
                    1,
                    id,
                    id,
                    "2026-10-28",
                    result.Origin,
                    result.Origin == "mouse" ? "caption-edge-drag" : "win-held-arrows",
                    false,
                    false,
                    result.Evidence
                ),
                expected,
            }
        );
    }

    private static void CheckPlacementCaption(
        WindowState start,
        MonitorBounds monitor,
        MonitorBounds work
    )
    {
        foreach (bool inputCaption in new[] { false, true })
            Check(
                $"placement retains caption requirement on input/result: {inputCaption}",
                () =>
                {
                    var before = start with { HasCaption = inputCaption };
                    var after = Placed(start, "left", "half") with { HasCaption = !inputCaption };
                    var tracker = Tracker();
                    tracker.Key(new(0, 11, 0, before, VK_LEFT, true, false, 0));
                    Equal<object?>(
                        null,
                        tracker.FinishKey(new(0, 11, 100, after, false, "2026-10-28"))
                    );
                    tracker = Tracker();
                    tracker.Mouse(new(0, 11, 0, before, HTCAPTION, default, 500, 0, false, true));
                    tracker.MoveStart(11, 100);
                    tracker.MouseReleased(
                        new Point { X = work.x, Y = work.y + work.height / 2 },
                        monitor,
                        work,
                        0
                    );
                    Equal<object?>(
                        null,
                        tracker.FinishMove(new(0, 11, 200, after, 11, "2026-10-28"))
                    );
                }
            );
    }

    private static void CheckPlacementDockSettings()
    {
        Check(
            "dock settings reads are isolated and restore DPI context even on failure",
            () =>
            {
                foreach (int? value in new int?[] { null, -1, 0, 1, 8, 64, 256, 257, int.MaxValue })
                {
                    var calls = new List<nint>();
                    var read = WindowDockSettings.Read(
                        context =>
                        {
                            calls.Add(context);
                            return -4;
                        },
                        () => value
                    );
                    Equal(value is >= 1 and <= 256 ? value : null, read);
                    Equal(2, calls.Count);
                    Equal((nint)(-2), calls[0]);
                    Equal((nint)(-4), calls[1]);
                }
                int queries = 0;
                Equal<int?>(
                    null,
                    WindowDockSettings.Read(
                        _ => 0,
                        () =>
                        {
                            queries++;
                            return 64;
                        }
                    )
                );
                Equal(0, queries);
                var restored = new List<nint>();
                bool threw = false;
                try
                {
                    WindowDockSettings.Read(
                        context =>
                        {
                            restored.Add(context);
                            return -4;
                        },
                        () => throw new InvalidOperationException("fixture")
                    );
                }
                catch (InvalidOperationException)
                {
                    threw = true;
                }
                Equal(true, threw);
                Equal(2, restored.Count);
                Equal((nint)(-4), restored[1]);
            }
        );
    }

    private sealed record PlacementStates(WindowState Before, WindowState After);

    private sealed record PlacementEdge(PlacementStates States, string Side, int Y)
    {
        internal Point At(int distance)
        {
            var work = States.Before.Work!;
            int x = Side == "left" ? work.x + distance : work.x + work.width - 1 - distance;
            return new() { X = x, Y = Y };
        }

        internal PlacementEvidence? Drag(
            int distance,
            (WindowState Before, WindowState After) states,
            long age = 100,
            bool matched = true
        ) =>
            PlacementGeometry.Drag(
                states.Before,
                states.After,
                new(At(distance), States.Before.Monitor!, States.Before.Work!, age, matched)
            );
    }

    private static void CheckPlacementDockPreview(WindowState start, MonitorBounds work)
    {
        Check(
            "OS docking threshold admits early side/corner previews while rejecting its outside",
            () =>
            {
                foreach (string side in new[] { "left", "right" })
                foreach (string vertical in new[] { "half", "top", "bottom" })
                {
                    var before = start with { MouseDockThresholdPx = 64 };
                    var after = Placed(start, side, vertical) with { MouseDockThresholdPx = 64 };
                    int y = vertical == "bottom" ? work.y + work.height - 1 : work.y;
                    CheckDockDistances(new(new(before, after), side, y));
                }
            }
        );
    }

    private static void CheckDockDistances(PlacementEdge edge)
    {
        var (before, after) = edge.States;
        foreach (int distance in new[] { 8, 33, 64, 65, 500 })
            Equal(distance <= 64, edge.Drag(distance, (before, after)) is not null);
        foreach (int? raw in new int?[] { null, 0, -1, 257, int.MaxValue })
            Equal<PlacementEvidence?>(
                null,
                edge.Drag(
                    60,
                    (
                        before with
                        {
                            MouseDockThresholdPx = raw,
                        },
                        after with
                        {
                            MouseDockThresholdPx = raw,
                        }
                    )
                )
            );
        Equal<PlacementEvidence?>(
            null,
            edge.Drag(0, (before, after with { MouseDockThresholdPx = 8 }))
        );
        Equal<PlacementEvidence?>(null, edge.Drag(60, (before with { Arranged = true }, after)));
        Equal<PlacementEvidence?>(null, edge.Drag(60, (before, after), matched: false));
        Equal<PlacementEvidence?>(null, edge.Drag(60, (before, after), age: 1001));
    }

    private static void CheckPlacementNaturalEdge(WindowState start, MonitorBounds work)
    {
        Check(
            "natural direct side-edge release accepts observed 3..8px while preserving interior/start guards",
            () =>
            {
                foreach (string side in new[] { "left", "right" })
                foreach (string vertical in new[] { "half", "top", "bottom" })
                {
                    int y = vertical == "bottom" ? work.y + work.height / 2 : work.y;
                    CheckNaturalEdgeDistances(
                        new(new(start, Placed(start, side, vertical)), side, y),
                        side + "-" + vertical
                    );
                }
            }
        );
    }

    private static void CheckNaturalEdgeDistances(PlacementEdge edge, string shape)
    {
        var (before, after) = edge.States;
        foreach (int distance in new[] { 3, 8, 9, 100 })
        {
            var evidence = edge.Drag(distance, (before, after));
            Equal(distance <= 8, evidence is not null);
            if (evidence is not null)
                Equal(shape, evidence.shape);
        }
        Equal<PlacementEvidence?>(null, edge.Drag(8, (before with { Arranged = true }, after)));
        Equal<PlacementEvidence?>(null, edge.Drag(8, (before with { Arranged = null }, after)));
        Equal<PlacementEvidence?>(null, edge.Drag(8, (before, after), matched: false));
        Equal<PlacementEvidence?>(null, edge.Drag(8, (before, after), age: 1001));
    }

    private static void CheckPlacementDiagnostics(
        WindowState start,
        MonitorBounds monitor,
        MonitorBounds work
    )
    {
        Check(
            "placement diagnostics preserve outcomes and categorize bounded rejection reasons",
            () =>
            {
                CheckPlacementDiagnosticModes(start, monitor, work);
                CheckPlacementDiagnosticCancel(start);
            }
        );
    }

    private sealed record PlacementDiagnosticCase(
        WindowDiagnosticReason Reason,
        int Offset = 0,
        bool OutsideY = false,
        bool BadShape = false,
        long Age = 100,
        bool Matched = true
    );

    private static void CheckPlacementDiagnosticModes(
        WindowState start,
        MonitorBounds monitor,
        MonitorBounds work
    )
    {
        PlacementDiagnosticCase[] cases =
        [
            new(WindowDiagnosticReason.PlacementAccepted),
            new(WindowDiagnosticReason.PlacementSide3To8, 3),
            new(WindowDiagnosticReason.PlacementSide9To32, 12),
            new(WindowDiagnosticReason.PlacementSideAbove32, 64),
            new(WindowDiagnosticReason.PlacementYOutside, OutsideY: true),
            new(WindowDiagnosticReason.PlacementShapeUnknown, BadShape: true),
            new(WindowDiagnosticReason.PlacementStartAgeInvalid, Age: 1001),
            new(WindowDiagnosticReason.PlacementInputUnmatched, Matched: false),
        ];
        foreach (var scenario in cases)
            AssertPlacementDiagnostic(start, monitor, work, scenario);
    }

    private static void AssertPlacementDiagnostic(
        WindowState start,
        MonitorBounds monitor,
        MonitorBounds work,
        PlacementDiagnosticCase scenario
    )
    {
        var after = Placed(start, "left", "top");
        var point = new Point
        {
            X = work.x + scenario.Offset,
            Y = scenario.OutsideY ? work.y - 1 : work.y,
        };
        if (scenario.BadShape)
            after = after with { Frame = after.Frame! with { x = after.Frame!.x + 3 } };
        long age = scenario.Age;
        bool matched = scenario.Matched;
        var expected = PlacementGeometry.Drag(
            start,
            after,
            new(point, monitor, work, age, matched)
        );
        var reasons = new List<WindowDiagnosticReason>();
        var actual = PlacementGeometry.Drag(
            start,
            after,
            new(point, monitor, work, age, matched),
            reasons.Add
        );
        Equal(expected, actual);
        Equal(true, reasons.Count > 0);
        Equal(true, reasons.Contains(scenario.Reason));
    }

    private static void CheckPlacementDiagnosticCancel(WindowState start)
    {
        foreach (bool foreground in new[] { true, false })
        {
            var tracker = Tracker();
            var reasons = new List<WindowDiagnosticReason>();
            tracker.Diagnostic = reasons.Add;
            tracker.Mouse(new(0, 11, 0, start, HTCAPTION, default, 500, 0, false, true));
            tracker.MoveStart(11, 100);
            if (foreground)
                tracker.ForegroundChanged(12);
            else
                tracker.ClearInput();
            Equal<object?>(
                null,
                tracker.FinishMove(new(0, 11, 300, Placed(start, "left", "top"), 11, "2026-10-28"))
            );
            Equal(
                true,
                reasons.Contains(
                    foreground
                        ? WindowDiagnosticReason.DragForegroundCancelled
                        : WindowDiagnosticReason.DragInputCancelled
                )
            );
            Equal(true, reasons.Contains(WindowDiagnosticReason.DragNoSource));
        }
    }

    private static void CheckPlacementPhysicalUnits(
        WindowState start,
        MonitorBounds monitor,
        MonitorBounds work
    )
    {
        foreach (uint dpi in new uint[] { 96, 144, 192 })
        foreach (uint show in new uint[] { SW_SHOWNORMAL, SW_SHOWMAXIMIZED })
            Check(
                $"placement geometry physical units/start {show}/DPI {dpi}",
                () =>
                {
                    var after = Placed(start, "right", "top") with { Dpi = dpi };
                    var before = start with { Show = show, Dpi = dpi };
                    Equal("right-top", PlacementGeometry.Shape(after));
                    Equal(
                        true,
                        PlacementGeometry.Drag(
                            before,
                            after,
                            new(
                                new Point { X = work.x + work.width - 1, Y = work.y },
                                monitor,
                                work,
                                100,
                                true
                            )
                        )
                            is not null
                    );
                    Equal<string?>(
                        null,
                        PlacementGeometry.Shape(
                            after with
                            {
                                Frame = after.Frame! with { x = after.Frame!.x + 3 },
                            }
                        )
                    );
                    Equal<string?>(null, PlacementGeometry.Shape(after with { Arranged = false }));
                    Equal<string?>(null, PlacementGeometry.Shape(after with { Dpi = 0 }));
                }
            );
    }

    private sealed record PlacementShape(string Side, string Vertical)
    {
        internal string Operation => Vertical == "half" ? "W06" : "W07";
        internal uint Horizontal => (uint)(Side == "left" ? VK_LEFT : VK_RIGHT);
        internal uint Direction => (uint)(Vertical == "top" ? VK_UP : VK_DOWN);

        internal Point Release(MonitorBounds work) =>
            new()
            {
                X = Side == "left" ? work.x : work.x + work.width - 1,
                Y = Vertical == "bottom" ? work.y + work.height - 1 : work.y,
            };
    }

    private static void CheckPlacementKeyAndDrag(WindowState start, List<object> output)
    {
        foreach (string side in new[] { "left", "right" })
        foreach (string vertical in new[] { "half", "top", "bottom" })
        {
            var shape = new PlacementShape(side, vertical);
            Check(
                $"placement key sequence {side}-{vertical}: only terminal result",
                () => CheckPlacementKeySequence(start, shape, output)
            );
            Check(
                $"placement direct drag {side}-{vertical}",
                () => CheckDirectPlacementDrag(start, shape, output)
            );
        }
    }

    private static void CheckPlacementKeySequence(
        WindowState start,
        PlacementShape shape,
        List<object> output
    )
    {
        var after = Placed(start, shape.Side, shape.Vertical);
        var monitor = start.Monitor!;
        uint horizontal = shape.Horizontal;
        uint direction = shape.Direction;
        var tracker = Tracker();
        tracker.Key(new(0, 11, 0, start, horizontal, true, false, 0));
        var half = Placed(start, shape.Side, "half");
        Equal<object?>(
            null,
            tracker.Complete(new(0, 11, 20, start, half, 11, "2026-10-28", monitor))
        );
        // Held-key repeat is ignored, including its timestamp.
        tracker.Key(new(0, 11, 30, half, horizontal, true, false, 0));
        tracker.KeyReleased(horizontal);
        if (shape.Vertical != "half")
        {
            tracker.Key(new(0, 11, 50, half, direction, true, false, 0));
            Equal<object?>(
                null,
                tracker.Complete(new(0, 11, 70, half, after, 11, "2026-10-28", monitor))
            );
            tracker.KeyReleased(direction);
        }
        var result = tracker.Placement.Finish(11, after, 100, false);
        Equal(true, result is not null);
        PlacementSample(output, result!, shape.Operation);
        Equal<PlacementResult?>(null, tracker.Placement.Finish(11, after, 101, false));
    }

    private static void CheckDirectPlacementDrag(
        WindowState start,
        PlacementShape shape,
        List<object> output
    )
    {
        var after = Placed(start, shape.Side, shape.Vertical);
        var monitor = start.Monitor!;
        var work = start.Work!;
        var tracker = Tracker();
        tracker.Mouse(new(0, 11, 0, start, HTCAPTION, default, 500, 0, false, true));
        tracker.MoveStart(11, 100);
        Equal<object?>(
            null,
            tracker.Complete(new(0, 11, 200, start, after, 11, "2026-10-28", monitor))
        );
        tracker.MouseReleased(shape.Release(work), monitor, work, 0);
        var result = tracker.FinishMove(new(0, 11, 5000, after, 11, "2026-10-28"));
        Equal(true, result is PlacementResult);
        PlacementSample(output, (PlacementResult)result!, shape.Operation);
        Equal<object?>(null, tracker.FinishMove(new(0, 11, 5001, after, 11, "2026-10-28")));
    }

    private static void CheckPlacementConsecutiveKeys(WindowState start, List<object> output)
    {
        Check(
            "completed W06 then a new Win-held W07 are independent",
            () =>
            {
                var tracker = Tracker();
                var half = Placed(start, "left", "half");
                var quarter = Placed(start, "left", "top");
                tracker.Key(new(0, 11, 0, start, VK_LEFT, true, false, 0));
                tracker.KeyReleased(VK_LEFT);
                PlacementSample(output, tracker.Placement.Finish(11, half, 50, false)!, "W06");
                tracker.Key(new(0, 11, 100, null, VK_LWIN, false, false, 1));
                tracker.Key(new(0, 11, 110, half, VK_UP, true, false, 0));
                tracker.KeyReleased(VK_UP);
                PlacementSample(output, tracker.Placement.Finish(11, quarter, 150, false)!, "W07");
            }
        );
    }

    private static void CheckPlacementUnknownStart(WindowState start)
    {
        foreach (
            var before in new[] { start with { Arranged = null }, start with { Arranged = true } }
        )
            Check(
                "unknown initial placement cannot restart from its intermediate half",
                () =>
                {
                    var tracker = Tracker();
                    tracker.Key(new(0, 11, 0, before, VK_LEFT, true, false, 0));
                    tracker.KeyReleased(VK_LEFT);
                    tracker.Key(
                        new(0, 11, 50, Placed(start, "left", "half"), VK_UP, true, false, 0)
                    );
                    Equal<PlacementResult?>(
                        null,
                        tracker.Placement.Finish(11, Placed(start, "left", "top"), 100, false)
                    );
                }
            );
    }

    private static void CheckPlacementBothWinKeys(WindowState start, List<object> output)
    {
        Check(
            "both physical Win keys must be released before finishing one series",
            () =>
            {
                var tracker = Tracker();
                var half = Placed(start, "left", "half");
                var quarter = Placed(start, "left", "top");
                tracker.Key(new(0, 11, 0, null, VK_LWIN, false, false, 1));
                tracker.Key(new(0, 11, 10, start, VK_LEFT, true, false, 0));
                tracker.KeyReleased(VK_LEFT);
                tracker.Key(new(0, 11, 30, null, VK_RWIN, false, false, 1));
                tracker.KeyReleased(VK_LWIN);
                Equal<object?>(null, tracker.FinishKey(new(0, 11, 50, half, false, "2026-10-28")));
                tracker.Key(new(0, 11, 60, half, VK_UP, true, false, 0));
                tracker.KeyReleased(VK_UP);
                tracker.KeyReleased(VK_RWIN);
                var result = tracker.FinishKey(new(0, 11, 100, quarter, false, "2026-10-28"));
                Equal(true, result is PlacementResult);
                PlacementSample(output, (PlacementResult)result!, "W07");
            }
        );
    }

    private static void CheckPlacementInjectedRepeat(WindowState start)
    {
        foreach (uint flags in new[] { LLKHF_INJECTED, LLKHF_LOWER_IL_INJECTED })
            Check(
                $"injected Up repeat cancels an existing placement series: {flags}",
                () =>
                {
                    var tracker = Tracker();
                    var half = Placed(start, "left", "half");
                    var quarter = Placed(start, "left", "top");
                    tracker.Key(new(0, 11, 0, start, VK_LWIN, false, false, 0));
                    tracker.Key(new(0, 11, 10, start, VK_LEFT, true, false, 0));
                    tracker.KeyReleased(VK_LEFT);
                    tracker.Key(new(0, 11, 20, half, VK_UP, true, false, 0));
                    tracker.Key(new(0, 11, 30, quarter, VK_UP, true, false, flags));
                    tracker.KeyReleased(VK_UP);
                    tracker.Key(new(0, 11, 40, quarter, VK_UP, true, false, 0));
                    Equal<WindowCandidate?>(
                        null,
                        tracker.ConfirmMaximize(
                            new(0, 11, 45, start with { Show = SW_SHOWMAXIMIZED }, 11, "2026-10-28")
                        )
                    );
                    tracker.KeyReleased(VK_UP);
                    tracker.KeyReleased(VK_LWIN);
                    Equal<object?>(
                        null,
                        tracker.FinishKey(new(0, 11, 50, quarter, false, "2026-10-28"))
                    );
                }
            );
    }

    private static void CheckPlacementArrangedMaximize(
        WindowState start,
        MonitorBounds monitor,
        List<object> output
    )
    {
        Check(
            "arranged Win+Up maximize still records W03 without claiming an equivalent key",
            () =>
            {
                var tracker = Tracker();
                var before = Placed(start, "left", "top");
                var after = start with { Show = SW_SHOWMAXIMIZED };
                tracker.Key(new(0, 11, 0, before, VK_UP, true, false, 0));
                var result = tracker.Complete(
                    new(0, 11, 20, before, after, 11, "2026-10-28", monitor)
                );
                tracker.KeyReleased(VK_UP);
                Equal<object?>(
                    null,
                    tracker.FinishKey(new(0, 11, 100, after, false, "2026-10-28"))
                );
                Equal(true, result is WindowCandidate);
                var c = (WindowCandidate)result!;
                int id = 1000 + output.Count;
                output.Add(new { candidate = CandidateProtocol.V2(c, id, id), expected = "W03" });
            }
        );
    }

    private static void CheckPlacementRepeatedMonitorMoves(WindowState start)
    {
        Check(
            "Win+Shift repeated physical moves retain the existing W02 route",
            () =>
            {
                var tracker = Tracker();
                var moved = start with { Monitor = new(0, -1200, 1921, 1200) };
                for (int i = 0; i < 2; i++)
                {
                    var before = i == 0 ? start : moved;
                    var after = i == 0 ? moved : start;
                    tracker.Key(new(0, 11, i * 200, before, VK_RIGHT, true, false, 0, Shift: true));
                    tracker.KeyReleased(VK_RIGHT);
                    var c =
                        tracker.Complete(
                            new(0, 11, i * 200 + 50, before, after, 11, "2026-10-28", after.Monitor)
                        ) as WindowCandidate;
                    Equal(true, c is not null);
                    Equal("key", c!.origin);
                    Equal("win-shift-right", c.route);
                    tracker.KeyReleased(VK_RIGHT);
                }
            }
        );
    }

    private static void CheckPlacementNonstandardMaximize(WindowState start, MonitorBounds monitor)
    {
        Check(
            "nonstandard arranged window retains standalone W03",
            () =>
            {
                var tracker = Tracker();
                var before = start with { Arranged = true };
                tracker.Key(new(0, 11, 0, before, VK_UP, true, false, 0));
                var c =
                    tracker.Complete(
                        new(
                            0,
                            11,
                            50,
                            before,
                            start with
                            {
                                Show = SW_SHOWMAXIMIZED,
                            },
                            11,
                            "2026-10-28",
                            monitor
                        )
                    ) as WindowCandidate;
                Equal(true, c is not null);
                Equal("key", c!.origin);
                Equal("win-up", c.route);
            }
        );
    }

    private static void CheckPlacementMaximizeSeries(WindowState start, List<object> output)
    {
        Check(
            "normal to half to quarter to maximized ends in W03",
            () =>
            {
                var tracker = Tracker();
                var half = Placed(start, "left", "half");
                var quarter = Placed(start, "left", "top");
                tracker.Key(new(0, 11, 0, start, VK_LEFT, true, false, 0));
                tracker.KeyReleased(VK_LEFT);
                tracker.Key(new(0, 11, 50, half, VK_UP, true, false, 0));
                tracker.KeyReleased(VK_UP);
                tracker.Key(new(0, 11, 100, quarter, VK_UP, true, false, 0));
                tracker.KeyReleased(VK_UP);
                var c =
                    tracker.FinishKey(
                        new(0, 11, 150, start with { Show = SW_SHOWMAXIMIZED }, false, "2026-10-28")
                    ) as WindowCandidate;
                Equal(true, c is not null);
                Equal(true, c!.before.arranged);
                int id = 1000 + output.Count;
                output.Add(new { candidate = CandidateProtocol.V2(c, id, id), expected = "W03" });
            }
        );
    }

    private static void CheckPlacementRejectedKeys(
        WindowState start,
        MonitorBounds monitor,
        MonitorBounds work
    )
    {
        foreach (
            string mode in new[]
            {
                "cancel",
                "click",
                "modifier",
                "injected",
                "release-injected",
                "repeat-expired",
                "timeout",
                "clock",
                "window",
                "foreground",
                "process",
                "layout",
                "work",
                "dpi",
                "monitor",
                "unknown-arranged",
                "maximized",
                "size-limit",
                "free-ratio",
                "stop",
                "destroy",
            }
        )
            Check(
                $"placement key rejects {mode}",
                () =>
                {
                    var tracker = Tracker();
                    var after = Placed(start, "right", "bottom");
                    tracker.Key(
                        new(
                            0,
                            11,
                            0,
                            start,
                            VK_RIGHT,
                            true,
                            false,
                            mode == "injected" ? LLKHF_INJECTED : 0
                        )
                    );
                    tracker.KeyReleased(VK_RIGHT);
                    tracker.Key(
                        new(0, 11, 50, Placed(start, "right", "half"), VK_DOWN, true, false, 0)
                    );
                    InterruptPlacementKey(mode, tracker, after);
                    PlacementTerminalState(work, mode, ref after);
                    FinishRejectedPlacementKey(mode, tracker, after);
                }
            );
    }

    private static void InterruptPlacementKey(
        string mode,
        CandidateTracker tracker,
        WindowState after
    )
    {
        if (mode == "cancel")
            tracker.Key(new(0, 11, 60, after, 0x1b, false, false, 0));
        if (mode == "click")
            tracker.Mouse(new(0, 11, 60, after, HTCAPTION, default, 500, 0, false, true));
        if (mode == "modifier")
            tracker.Key(new(0, 11, 60, null, VK_SHIFT, false, false, 0));
        if (mode == "foreground")
            tracker.ForegroundChanged(12);
        if (mode == "repeat-expired")
            tracker.Key(new(0, 11, 1100, after, VK_DOWN, true, false, 0));
        if (mode == "stop")
            tracker.Reset(2);
        if (mode == "destroy")
            tracker.Forget(11);
    }

    private static void PlacementTerminalState(
        MonitorBounds work,
        string mode,
        ref WindowState after
    )
    {
        after = mode switch
        {
            "work" => after with { Work = work with { height = 1000 } },
            "monitor" => after with { Monitor = new(0, 0, 1921, 1200) },
            "unknown-arranged" => after with { Arranged = null },
            "maximized" => after with { Show = SW_SHOWMAXIMIZED },
            _ => ChangePlacementFrame(mode, after),
        };
    }

    private static WindowState ChangePlacementFrame(string mode, WindowState after) =>
        mode switch
        {
            "size-limit" => after with { Frame = after.Frame! with { width = 1300 } },
            "free-ratio" => after with { Frame = after.Frame! with { height = 550 } },
            "process" => after with { Process = 8 },
            "layout" => after with { DisplayLayout = "new" },
            "dpi" => after with { Dpi = 192 },
            _ => after,
        };

    private static void FinishRejectedPlacementKey(
        string mode,
        CandidateTracker tracker,
        WindowState after
    )
    {
        long time =
            mode == "timeout" ? 15001
            : mode == "repeat-expired" ? 1101
            : mode == "clock" ? -1
            : 100;
        Equal<PlacementResult?>(
            null,
            tracker.Placement.Finish(
                mode == "window" ? 12 : 11,
                after,
                time,
                mode == "release-injected"
            )
        );
    }

    private static void CheckPlacementRejectedDrags(
        WindowState start,
        MonitorBounds monitor,
        MonitorBounds work
    )
    {
        foreach (
            string mode in new[]
            {
                "layout-selection",
                "resize",
                "no-start",
                "no-release",
                "cancel",
                "other-window",
                "injected",
                "program",
                "cross-half",
                "cross-quarter",
            }
        )
            Check(
                $"placement drag boundary {mode}",
                () =>
                {
                    var tracker = Tracker();
                    var after = Placed(start, "left", mode == "cross-half" ? "half" : "top");
                    BeginRejectedPlacementDrag(start, mode, tracker);
                    var destination = mode.StartsWith("cross-")
                        ? new MonitorBounds(0, 0, 1921, 1200)
                        : monitor;
                    var destinationWork = mode.StartsWith("cross-")
                        ? new MonitorBounds(0, 40, 1921, 1120)
                        : work;
                    if (mode.StartsWith("cross-"))
                        after = after with
                        {
                            Monitor = destination,
                            Work = destinationWork,
                            Frame = new(0, 40, 960, mode == "cross-half" ? 1120 : 560),
                        };
                    EndRejectedPlacementDrag(start, mode, tracker, (destination, destinationWork));
                    var result = tracker.FinishMove(
                        new(0, 11, 5000, after, mode == "other-window" ? 12 : 11, "2026-10-28")
                    );
                    AssertRejectedPlacementDrag(mode, result);
                }
            );
    }

    private static void BeginRejectedPlacementDrag(
        WindowState start,
        string mode,
        CandidateTracker tracker
    )
    {
        if (mode != "program")
            tracker.Mouse(
                new(
                    0,
                    11,
                    0,
                    start,
                    mode == "resize" ? 10 : HTCAPTION,
                    default,
                    500,
                    0,
                    false,
                    true
                )
            );
        if (mode != "no-start")
            tracker.MoveStart(11, 100);
    }

    private static void EndRejectedPlacementDrag(
        WindowState start,
        string mode,
        CandidateTracker tracker,
        (MonitorBounds Monitor, MonitorBounds Work) display
    )
    {
        var (destination, destinationWork) = display;
        var work = start.Work!;
        if (mode != "no-release")
            tracker.MouseReleased(
                new Point
                {
                    X = mode == "layout-selection" ? work.x + 500 : destinationWork.x,
                    Y = destinationWork.y,
                },
                destination,
                destinationWork,
                mode == "injected" ? LLMHF_INJECTED : 0
            );
        if (mode == "cancel")
            tracker.Key(new(0, 11, 200, start, 0x1b, false, false, 0));
    }

    private static void AssertRejectedPlacementDrag(string mode, object? result)
    {
        if (mode == "cross-quarter")
            Equal(true, result is CompoundMoveResult);
        else
            Equal<object?>(null, result);
    }
}
