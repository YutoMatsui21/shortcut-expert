using static NativeMethods;

internal static partial class Program
{
    private static void CheckChildCaptionHitResolution()
    {
        Check(
            "child caption requires explicit HTCAPTION and same root/process; buttons retain priority",
            () =>
            {
                Equal(HTCAPTION, WindowCaption.ResolveChildCaption(1, HTCAPTION, true, true));
                Equal(1, WindowCaption.ResolveChildCaption(1, HTCAPTION, false, true));
                Equal(1, WindowCaption.ResolveChildCaption(1, HTCAPTION, true, false));
                foreach (int child in new[] { 1, -1, 0, HTMAXBUTTON, HTMINBUTTON, HTCLOSE })
                    Equal(1, WindowCaption.ResolveChildCaption(1, child, true, true));
                foreach (int root in new[] { HTCAPTION, HTMAXBUTTON, HTMINBUTTON, HTCLOSE, -1, 0 })
                    Equal(root, WindowCaption.ResolveChildCaption(root, HTCAPTION, true, true));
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
                    string mode in new[] { "fallback", "invalid", "valid", "disabled", "mismatch" }
                )
                {
                    var title = new TitleInfo { State = new uint[6], Bounds = new Rect[6] };
                    if (mode != "fallback")
                    {
                        title.Bounds[2] = new Rect
                        {
                            Left = 10,
                            Top = 0,
                            Right = 20,
                            Bottom = 20,
                        };
                        title.Bounds[3] = new Rect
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
                    }
                    if (mode == "invalid")
                        title.Bounds[3] = title.Bounds[2];
                    if (mode == "disabled")
                        title.State[3] = 1;
                    var point = new Point { X = mode == "mismatch" ? 50 : 25, Y = 10 };
                    var reasons = new List<string>();
                    Equal(
                        WindowCaption.Hit(title, window, point, HTMAXBUTTON),
                        WindowCaption.Hit(
                            title,
                            window,
                            point,
                            HTMAXBUTTON,
                            r => reasons.Add(r.ToString())
                        )
                    );
                    string expected = mode switch
                    {
                        "fallback" => "TitleGeometryFallback",
                        "invalid" => "TitleGeometryInvalid",
                        "disabled" => "TitleButtonDisabled",
                        "mismatch" => "TitleButtonMismatch",
                        _ => "TitleGeometryValid",
                    };
                    Equal(true, reasons.Contains(expected));
                    var closeReasons = new List<CloseReason>();
                    Equal(
                        WindowCaption.CloseButton(title, window, point),
                        WindowCaption.CloseButton(title, window, point, closeReasons.Add)
                    );
                    Equal(
                        true,
                        closeReasons.Contains(
                            mode == "fallback" ? CloseReason.GeometryFallback
                            : mode == "invalid" ? CloseReason.GeometryInvalid
                            : CloseReason.GeometryValid
                        )
                    );
                    if (mode == "valid")
                        Equal(true, closeReasons.Contains(CloseReason.GeometryOutside));
                    title.State[5] = 1;
                    closeReasons.Clear();
                    if (mode == "valid")
                    {
                        Equal(
                            false,
                            WindowCaption.CloseButton(
                                title,
                                window,
                                new Point { X = 35, Y = 10 },
                                closeReasons.Add
                            )
                        );
                        Equal(true, closeReasons.Contains(CloseReason.GeometryDisabled));
                    }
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
            string source in new[] { "caption", "client", "unknown", "other-root", "other-process" }
        )
            Check(
                $"child titlebar double-click: restore={restore}, {source}",
                () =>
                {
                    var tracker = Tracker();
                    var before = restore ? max : start;
                    var after = restore ? start : max;
                    int child =
                        source == "client" ? 1
                        : source == "unknown" ? -1
                        : HTCAPTION;
                    int hit = WindowCaption.ResolveChildCaption(
                        1,
                        child,
                        source != "other-root",
                        source != "other-process"
                    );
                    tracker.Mouse(11, before, hit, default, 0, 500, 0, false, true);
                    tracker.Mouse(11, before, hit, default, 100, 500, 0, false, true);
                    var evidence =
                        tracker.Complete(11, before, after, 150, 11, "2026-10-28", screen)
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
                int hit = WindowCaption.ResolveChildCaption(1, HTCAPTION, true, true);
                tracker.Mouse(11, start, hit, default, 0, 500, 0, false, true);
                tracker.MoveStart(11, 100);
                Equal<object?>(
                    null,
                    tracker.Complete(11, start, max, 200, 11, "2026-10-28", screen)
                );
                tracker.MouseReleased(new Point { X = 900, Y = 0 }, screen, screen, 0);
                var evidence = (WindowCandidate)
                    tracker.FinishMove(11, max, 5000, 11, "2026-10-28")!;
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
        var screen = fixture.Screen;
        var start = fixture.Start;
        var max = fixture.Maximized;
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
                    Equal(hit, WindowCaption.Hit(title, window, new Point { X = 25, Y = 10 }, hit));
                foreach (int hit in new[] { 1, 0, -1, 10, 12 })
                    Equal(-1, WindowCaption.Hit(title, window, new Point { X = 25, Y = 10 }, hit));
                foreach (bool doubleClick in new[] { false, true })
                {
                    var tracker = Tracker();
                    int hit = WindowCaption.Hit(
                        title,
                        window,
                        default,
                        doubleClick ? HTCAPTION : HTMAXBUTTON
                    );
                    tracker.Mouse(11, max, hit, default, 0, 500, 0, false, true);
                    if (doubleClick)
                        tracker.Mouse(11, max, hit, default, 100, 500, 0, false, true);
                    var candidate = (WindowCandidate)
                        tracker.Complete(11, max, start, 150, 11, "2026-10-28", screen)!;
                    Equal("mouse", candidate.origin);
                    Equal(doubleClick ? "caption-double-click" : "max-button", candidate.route);
                    sample(candidate, "W04");
                }
            }
        );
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
                    WindowCaption.Hit(info, window, new Point { X = 15, Y = 10 }, HTCAPTION)
                );
                Equal(
                    HTMAXBUTTON,
                    WindowCaption.Hit(info, window, new Point { X = 25, Y = 10 }, HTCAPTION)
                );
                foreach (uint flag in new uint[] { 1, 0x8000, 0x10000 })
                {
                    info.State[2] = flag;
                    Equal(
                        -1,
                        WindowCaption.Hit(info, window, new Point { X = 15, Y = 10 }, HTMINBUTTON)
                    );
                }
                info.Bounds[3] = info.Bounds[2];
                Equal(-1, WindowCaption.Hit(info, window, new Point { X = 15, Y = 10 }, -1));
                Equal(
                    HTMINBUTTON,
                    WindowCaption.Hit(info, window, new Point { X = 15, Y = 10 }, HTMINBUTTON)
                );
            }
        );
    }
}
