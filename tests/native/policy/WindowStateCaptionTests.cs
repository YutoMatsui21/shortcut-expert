using static NativeMethods;

internal static partial class Program
{
    private static void CheckChildCaptionHitResolution()
    {
        Check(
            "child caption requires explicit HTCAPTION and same root/process; buttons retain priority",
            () =>
            {
                Equal(HTCAPTION, WindowCaption.ResolveChildCaption((1, HTCAPTION), (true, true)));
                Equal(1, WindowCaption.ResolveChildCaption((1, HTCAPTION), (false, true)));
                Equal(1, WindowCaption.ResolveChildCaption((1, HTCAPTION), (true, false)));
                foreach (int child in new[] { 1, -1, 0, HTMAXBUTTON, HTMINBUTTON, HTCLOSE })
                    Equal(1, WindowCaption.ResolveChildCaption((1, child), (true, true)));
                foreach (int root in new[] { HTCAPTION, HTMAXBUTTON, HTMINBUTTON, HTCLOSE, -1, 0 })
                    Equal(root, WindowCaption.ResolveChildCaption((root, HTCAPTION), (true, true)));
            }
        );
    }

    private static void CheckCaptionGeometryDiagnostics()
    {
        Check(
            "caption diagnostics distinguish geometry without changing hit decisions",
            () =>
            {
                var window = new Rect
                {
                    Left = 0,
                    Top = 0,
                    Right = 100,
                    Bottom = 100,
                };
                foreach (
                    var (mode, hitReason, closeReason) in new[]
                    {
                        ("fallback", "TitleGeometryFallback", CloseReason.GeometryFallback),
                        ("invalid", "TitleGeometryInvalid", CloseReason.GeometryInvalid),
                        ("valid", "TitleGeometryValid", CloseReason.GeometryValid),
                        ("disabled", "TitleButtonDisabled", CloseReason.GeometryValid),
                        ("mismatch", "TitleButtonMismatch", CloseReason.GeometryValid),
                    }
                )
                {
                    var title = CaptionGeometryFixture(mode);
                    var point = new Point { X = mode == "mismatch" ? 50 : 25, Y = 10 };
                    var reasons = new List<string>();
                    Equal(
                        WindowCaption.Hit(new(title, window, point), HTMAXBUTTON),
                        WindowCaption.Hit(
                            new(title, window, point),
                            HTMAXBUTTON,
                            r => reasons.Add(r.ToString())
                        )
                    );
                    Equal(true, reasons.Contains(hitReason));
                    CheckCloseGeometryDiagnostics(
                        title,
                        window,
                        point,
                        (closeReason, mode == "valid")
                    );
                }
            }
        );
    }

    private static void CheckChildCaptionDoubleClick(
        WindowStateCases fixture,
        Action<WindowCandidate, string?> sample
    )
    {
        var screen = fixture.Screen;
        var start = fixture.Start;
        var max = fixture.Maximized;
        foreach (bool restore in new[] { false, true })
        foreach (
            var (source, child, sameRoot, sameProcess) in new[]
            {
                ("caption", HTCAPTION, true, true),
                ("client", 1, true, true),
                ("unknown", -1, true, true),
                ("other-root", HTCAPTION, false, true),
                ("other-process", HTCAPTION, true, false),
            }
        )
            Check(
                $"child titlebar double-click: restore={restore}, {source}",
                () =>
                {
                    var tracker = Tracker();
                    var before = restore ? max : start;
                    var after = restore ? start : max;
                    int hit = WindowCaption.ResolveChildCaption(
                        (1, child),
                        (sameRoot, sameProcess)
                    );
                    tracker.Mouse(new(0, 11, 0, before, hit, default, 500, 0, false, true));
                    tracker.Mouse(new(0, 11, 100, before, hit, default, 500, 0, false, true));
                    var evidence =
                        tracker.Complete(new(0, 11, 150, before, after, 11, "2026-10-28", screen))
                        as WindowCandidate;
                    if (source == "caption")
                    {
                        Equal("mouse", evidence!.origin);
                        sample(evidence, restore ? "W04" : "W03");
                    }
                    else
                        Equal<WindowCandidate?>(null, evidence); // Unidentified clicks remain pending until physical release.
                }
            );
    }

    private static void CheckChildCaptionTopDrag(
        WindowStateCases fixture,
        Action<WindowCandidate, string?> sample
    )
    {
        var screen = fixture.Screen;
        var start = fixture.Start;
        var max = fixture.Maximized;
        Check(
            "child caption starts the same bounded top-drag transaction",
            () =>
            {
                var tracker = Tracker();
                int hit = WindowCaption.ResolveChildCaption((1, HTCAPTION), (true, true));
                tracker.Mouse(new(0, 11, 0, start, hit, default, 500, 0, false, true));
                tracker.MoveStart(11, 100);
                Equal<object?>(
                    null,
                    tracker.Complete(new(0, 11, 200, start, max, 11, "2026-10-28", screen))
                );
                tracker.MouseReleased(new Point { X = 900, Y = 0 }, screen, screen, 0);
                var evidence = (WindowCandidate)
                    tracker.FinishMove(new(0, 11, 5000, max, 11, "2026-10-28"))!;
                Equal("caption-top-drag", evidence.route);
                Equal(100L, evidence.inputAgeMs);
                sample(evidence, "W03");
            }
        );
    }

    private static void CheckInvalidTitleGeometryFallback(
        WindowStateCases fixture,
        Action<WindowCandidate, string?> sample
    )
    {
        Check(
            "invalid custom title geometry retains explicit root caption and restore hits",
            () =>
            {
                var title = new TitleInfo { State = new uint[6], Bounds = new Rect[6] };
                var window = new Rect { Right = 100, Bottom = 100 };
                title.Bounds[3] = new Rect
                {
                    Left = 20,
                    Right = 40,
                    Bottom = 20,
                };
                foreach (int hit in new[] { HTCAPTION, HTMINBUTTON, HTMAXBUTTON, HTCLOSE })
                    Equal(
                        hit,
                        WindowCaption.Hit(new(title, window, new Point { X = 25, Y = 10 }), hit)
                    );
                foreach (int hit in new[] { 1, 0, -1, 10, 12 })
                    Equal(
                        -1,
                        WindowCaption.Hit(new(title, window, new Point { X = 25, Y = 10 }), hit)
                    );
                CheckFallbackRestoreClicks(fixture, sample, title, window);
            }
        );
    }

    private static void CheckFallbackRestoreClicks(
        WindowStateCases fixture,
        Action<WindowCandidate, string?> sample,
        TitleInfo title,
        Rect window
    )
    {
        var screen = fixture.Screen;
        var start = fixture.Start;
        var max = fixture.Maximized;
        foreach (bool doubleClick in new[] { false, true })
        {
            var tracker = Tracker();
            int hit = WindowCaption.Hit(
                new(title, window, default),
                doubleClick ? HTCAPTION : HTMAXBUTTON
            );
            tracker.Mouse(new(0, 11, 0, max, hit, default, 500, 0, false, true));
            if (doubleClick)
                tracker.Mouse(new(0, 11, 100, max, hit, default, 500, 0, false, true));
            var candidate = (WindowCandidate)
                tracker.Complete(new(0, 11, 150, max, start, 11, "2026-10-28", screen))!;
            Equal("mouse", candidate.origin);
            Equal(doubleClick ? "caption-double-click" : "max-button", candidate.route);
            sample(candidate, "W04");
        }
    }

    private static void CheckCaptionButtonRectangles()
    {
        Check(
            "caption rectangles identify standard buttons even when hit test returns caption",
            () =>
            {
                var info = new TitleInfo { State = new uint[6], Bounds = new Rect[6] };
                var window = new Rect
                {
                    Left = 0,
                    Top = 0,
                    Right = 100,
                    Bottom = 100,
                };
                info.Bounds[2] = new Rect
                {
                    Left = 10,
                    Top = 0,
                    Right = 20,
                    Bottom = 20,
                };
                info.Bounds[3] = new Rect
                {
                    Left = 20,
                    Top = 0,
                    Right = 30,
                    Bottom = 20,
                };
                info.Bounds[5] = new Rect
                {
                    Left = 30,
                    Top = 0,
                    Right = 40,
                    Bottom = 20,
                };
                Equal(
                    HTMINBUTTON,
                    WindowCaption.Hit(new(info, window, new Point { X = 15, Y = 10 }), HTCAPTION)
                );
                Equal(
                    HTMAXBUTTON,
                    WindowCaption.Hit(new(info, window, new Point { X = 25, Y = 10 }), HTCAPTION)
                );
                foreach (uint flag in new uint[] { 1, 0x8000, 0x10000 })
                {
                    info.State[2] = flag;
                    Equal(
                        -1,
                        WindowCaption.Hit(
                            new(info, window, new Point { X = 15, Y = 10 }),
                            HTMINBUTTON
                        )
                    );
                }
                info.Bounds[3] = info.Bounds[2];
                Equal(-1, WindowCaption.Hit(new(info, window, new Point { X = 15, Y = 10 }), -1));
                Equal(
                    HTMINBUTTON,
                    WindowCaption.Hit(new(info, window, new Point { X = 15, Y = 10 }), HTMINBUTTON)
                );
            }
        );
    }

    private static void CheckCloseGeometryDiagnostics(
        TitleInfo title,
        Rect window,
        Point point,
        (CloseReason Reason, bool CheckOutsideAndDisabled) expected
    )
    {
        var closeReasons = new List<CloseReason>();
        Equal(
            WindowCaption.CloseButton(new(title, window, point)),
            WindowCaption.CloseButton(new(title, window, point), closeReasons.Add)
        );
        Equal(true, closeReasons.Contains(expected.Reason));
        if (!expected.CheckOutsideAndDisabled)
            return;
        Equal(true, closeReasons.Contains(CloseReason.GeometryOutside));
        title.State[5] = 1;
        closeReasons.Clear();
        Equal(
            false,
            WindowCaption.CloseButton(
                new(title, window, new Point { X = 35, Y = 10 }),
                closeReasons.Add
            )
        );
        Equal(true, closeReasons.Contains(CloseReason.GeometryDisabled));
    }

    private static TitleInfo CaptionGeometryFixture(string mode)
    {
        var title = new TitleInfo { State = new uint[6], Bounds = new Rect[6] };
        if (mode == "fallback")
            return title;
        title.Bounds[2] = new Rect
        {
            Left = 10,
            Top = 0,
            Right = 20,
            Bottom = 20,
        };
        title.Bounds[3] =
            mode == "invalid"
                ? title.Bounds[2]
                : new Rect
                {
                    Left = 20,
                    Top = 0,
                    Right = 30,
                    Bottom = 20,
                };
        title.Bounds[5] = new Rect
        {
            Left = 30,
            Top = 0,
            Right = 40,
            Bottom = 20,
        };
        if (mode == "disabled")
            title.State[3] = 1;
        return title;
    }
}
