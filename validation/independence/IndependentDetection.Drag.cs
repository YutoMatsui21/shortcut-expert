using static NativeMethods;

internal static partial class IndependentDetection
{
    internal sealed record Drag(
        Identity Id,
        WindowState Before,
        WindowState After,
        Point Release,
        MonitorBounds ReleaseMonitor,
        MonitorBounds ReleaseWork,
        int Hit = HTCAPTION,
        long StartAge = 100,
        bool Released = true,
        bool Physical = true,
        bool Cancelled = false,
        nint Foreground = 11
    );

    // Common gesture admission uses the input lifetime, target, and release facts.
    private static bool Live(Drag g) =>
        PhysicalDrag(g)
        && g.Foreground == g.Id.Target
        && SameDragTarget(g)
        && ReleasedOnResultMonitor(g);

    private static bool PhysicalDrag(Drag g) =>
        g is { Physical: true, Cancelled: false, Released: true, StartAge: >= 0 and <= 1000 };

    private static bool SameDragTarget(Drag g) =>
        g.Before.Process == g.After.Process && g.Before.DisplayLayout == g.After.DisplayLayout;

    private static bool ReleasedOnResultMonitor(Drag g) =>
        g.After.Monitor == g.ReleaseMonitor && g.After.Work == g.ReleaseWork;

    private static bool Stable(Drag g) =>
        g.Before.DisplayLayout is not null
        && HasStableGeometry(g.Before)
        && HasStableGeometry(g.After);

    private static bool HasStableGeometry(WindowState state) =>
        state
            is {
                Monitor: not null,
                Work: not null,
                Dpi: > 0,
                Show: SW_SHOWNORMAL or SW_SHOWMAXIMIZED
            };

    // Each predicate has only an immutable gesture argument. No peer state/results.
    private static Part? Move(Drag g) =>
        Live(g) && Stable(g) && g.Before.Monitor != g.After.Monitor ? new(g.Id, "W02") : null;

    private static Part? Maximize(Drag g)
    {
        int? tolerance = PlacementGeometry.ReleaseTolerance(g.Before, g.After, 2);
        return Live(g) && MaximizedFromNormal(g) && TopRelease(g, tolerance)
            ? new(g.Id, "W03")
            : null;
    }

    private static bool MaximizedFromNormal(Drag g) =>
        g.Before is { Show: SW_SHOWNORMAL, Arranged: not null }
        && g.After is { Show: SW_SHOWMAXIMIZED, Arranged: false };

    private static bool TopRelease(Drag g, int? tolerance)
    {
        var w = g.ReleaseWork;
        return tolerance is { } pixels
            && g.Release.X >= w.x
            && (long)g.Release.X < (long)w.x + w.width
            && g.Release.Y >= w.y
            && (long)g.Release.Y <= (long)w.y + pixels;
    }

    private static Part? Quarter(Drag g)
    {
        var p = Live(g) && g.Hit == HTCAPTION ? ReadPlacement(g) : null;
        return p is not null && !p.shape.EndsWith("-half") ? new(g.Id, "W07") : null;
    }

    private static PlacementEvidence? ReadPlacement(Drag g) =>
        PlacementGeometry.Drag(
            g.Before,
            g.After,
            new(g.Release, g.ReleaseMonitor, g.ReleaseWork, g.StartAge, true)
        );

    private static readonly Func<Drag, Part?>[] DragDetectors = [Move, Maximize, Quarter];

    // Explicit semantic admission, separate from bundling. This is residual arbitration.
    private static bool Admit(Drag g, string[] operations)
    {
        bool moved = operations.Contains("W02");
        if (g.After.Arranged == true)
            return operations.Contains("W07") && (!moved || Stable(g));
        if (g.After.Show == SW_SHOWMAXIMIZED)
            return g.Before.Show == SW_SHOWMAXIMIZED ? moved : operations.Contains("W03");
        return moved && g.After.Show == SW_SHOWNORMAL && g.After.Arranged == false;
    }

    private static CandidateEnvelope? Compose(Drag g, Part?[] parts, bool admission)
    {
        string[] ids = Bundle(g.Id, parts);
        if (ids.Length == 0)
            return null;
        if (admission && !Admit(g, ids))
            return null;
        return Capture(wire => EmitDrag(wire, g, ids));
    }

    private static void EmitDrag(CandidateSink wire, Drag g, string[] ids)
    {
        bool moved = ids.Contains("W02");
        string? direction = MoveDirection(g);
        if (moved && ids.Length == 2)
            EmitCompound(wire, g, ids, direction);
        else if (ids.Contains("W07"))
            wire.Placement(g.Id.Generation, Date, new(g.Id.Input, "mouse", ReadPlacement(g)!));
        else
            wire.Complete(SingleDragCandidate(g, moved, direction));
    }

    private static string? MoveDirection(Drag g)
    {
        if (g.Before.Monitor == g.After.Monitor)
            return null;
        return g.After.Monitor!.x > g.Before.Monitor!.x ? "right" : "left";
    }

    private static void EmitCompound(CandidateSink wire, Drag g, string[] ids, string? direction) =>
        wire.Compound(
            g.Id.Generation,
            Date,
            new(
                g.Id.Input,
                g.Before.Monitor!,
                g.After.Monitor!,
                ids.Contains("W03") ? "maximized" : PlacementGeometry.Shape(g.After)!,
                g.StartAge,
                direction,
                true
            )
        );

    private static WindowCandidate SingleDragCandidate(Drag g, bool move, string? direction) =>
        new()
        {
            type = "candidate",
            protocolVersion = 1,
            generation = g.Id.Generation,
            sequence = 1,
            app = "ordinary-window",
            operation = move ? "monitor-move" : "maximize",
            date = Date,
            before = new(WindowShow(g.Before.Show), g.Before.Arranged),
            after = new(WindowShow(g.After.Show)),
            afterArranged = g.After.Arranged,
            origin = "mouse",
            route = move ? "caption-drag" : "caption-top-drag",
            injected = false,
            conflicted = false,
            moving = false,
            elevated = false,
            targetMatched = true,
            inputAgeMs = g.StartAge,
            monitor = g.After.Monitor,
            fromMonitor = g.Before.Monitor,
            toMonitor = g.After.Monitor,
            moveDirection = direction,
            moveConfirmed = move,
            twoDisplayLayoutConfirmed = move,
            Transaction = g.Id.Input,
        };

    private static string WindowShow(uint show) =>
        show == SW_SHOWMAXIMIZED ? "maximized" : "normal";

    private static CandidateEnvelope? Baseline(Drag g)
    {
        var tracker = new CandidateTracker();
        tracker.Reset(1);
        tracker.Mouse(
            new(
                0,
                11,
                0,
                g.Before,
                g.Hit,
                default,
                500,
                g.Physical ? 0u : LLMHF_INJECTED,
                false,
                true
            )
        );
        tracker.MoveStart(11, g.StartAge);
        // Intermediate restoration must not consume the drag transaction.
        var interim = tracker.Complete(
            new(
                0,
                11,
                150,
                g.Before,
                g.Before with
                {
                    Show = SW_SHOWNORMAL,
                },
                11,
                Date,
                g.Before.Monitor
            )
        );
        Require(interim is null, "intermediate W04 suppressed");
        if (g.Released)
            tracker.MouseReleased(g.Release, g.ReleaseMonitor, g.ReleaseWork, 0);
        if (g.Cancelled)
            tracker.Reset(1);
        object? result = tracker.FinishMove(new(0, 11, 5000, g.After, g.Foreground, Date));
        Require(tracker.FinishMove(new(0, 11, 5001, g.After, 11, Date)) is null, "no second END");
        return Capture(wire => EmitDragBaseline(wire, result));
    }

    private static void EmitDragBaseline(CandidateSink wire, object? result)
    {
        switch (result)
        {
            case CompoundMoveResult compound:
                wire.Compound(1, Date, compound);
                break;
            case PlacementResult placement:
                wire.Placement(1, Date, placement);
                break;
            case WindowCandidate window:
                wire.Complete(window);
                break;
        }
    }

    private static (string Name, Drag Gesture, string[] Expected)[] DragCases(Identity id)
    {
        var destination = Start with
        {
            Monitor = new(0, 0, 1920, 1080),
            Work = new(0, 0, 1920, 1040),
        };
        var max = destination with { Show = SW_SHOWMAXIMIZED };
        var quarter = destination with { Arranged = true, Frame = new(0, 0, 960, 520) };
        Drag G(WindowState before, WindowState after, Point point) =>
            new(id, before, after, point, after.Monitor!, after.Work!);
        return
        [
            (
                "maxA-maxB",
                G(Start with { Show = SW_SHOWMAXIMIZED }, max, new() { X = 900 }),
                ["W02"]
            ),
            ("normalA-maxB", G(Start, max, new() { X = 900 }), ["W02", "W03"]),
            (
                "normalA-maxA",
                G(Start, Start with { Show = SW_SHOWMAXIMIZED }, new() { X = -900 }),
                ["W03"]
            ),
            ("normalA-quarterB", G(Start, quarter, default), ["W02", "W07"]),
            ("return-normal", G(Start, Start, new() { X = -900, Y = 300 }), []),
            ("same-quarter", G(quarter, quarter, default), []),
            ("invalid-max-release", G(Start, max, new() { X = 900, Y = 80 }), []),
            ("invalid-quarter-release", G(Start, quarter, new() { X = 80 }), []),
            (
                "unsupported-cross-half",
                G(Start, quarter with { Frame = new(0, 0, 960, 1040) }, default),
                []
            ),
            ("no-release", G(Start, max, default) with { Released = false }, []),
            ("cancel", G(Start, max, default) with { Cancelled = true }, []),
            ("injected", G(Start, max, default) with { Physical = false }, []),
            ("late-start", G(Start, max, default) with { StartAge = 1001 }, []),
            ("foreign-foreground", G(Start, max, default) with { Foreground = 12 }, []),
            ("process-changed", G(Start, max with { Process = 8 }, default), []),
            ("layout-changed", G(Start, max with { DisplayLayout = "other" }, default), []),
            (
                "release-monitor",
                G(Start, max, default) with
                {
                    ReleaseMonitor = Start.Monitor!,
                },
                []
            ),
            ("release-work", G(Start, max, default) with { ReleaseWork = Start.Work! }, []),
        ];
    }

    private static int RunDragCases(
        List<object> rows,
        Identity id,
        Action<string, Drag, CandidateEnvelope?>? validateDrag
    )
    {
        int mismatches = 0;
        foreach (var (name, g, expected) in DragCases(id))
        {
            var parts = Evaluate(g, DragDetectors, id, "drag");
            var naive = Compose(g, parts, false);
            var composed = Compose(g, parts, true);
            var baseline = Baseline(g);
            validateDrag?.Invoke(name, g, baseline);
            // Compare complete protocol envelopes, including evidence.
            Require(
                Equals(baseline, composed),
                name
                    + " full envelope parity: "
                    + System.Text.Json.JsonSerializer.Serialize(new { baseline, composed })
            );
            if (!Equals(naive, baseline))
                mismatches++;
            rows.Add(
                new
                {
                    name,
                    expected,
                    baseline,
                    composed,
                    naive,
                    independent = Bundle(id, parts),
                    confirmedAt = 5000,
                }
            );
        }
        return mismatches;
    }
}
