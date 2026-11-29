using static NativeMethods;

internal static partial class Program
{
    private static List<object> CheckWindowStates()
    {
        var samples = new List<object>();
        var fixture = new WindowStateCases();

        CheckCaptionlessStateOperations(fixture, Sample);
        CheckCaptionlessTargetRejections();
        CheckWinUpResultsWithoutCaption(fixture, Sample);
        CheckWinUpLiveCandidateRequirement(fixture);
        CheckWinUpUnsafeResults();
        CheckWinUpWithoutCachedStart(fixture, Sample);
        CheckWinUpRequeryDeadline(fixture);
        CheckWinUpUnconfirmedOperations(fixture);
        CheckWinUpRepeatAndCancellation(fixture);
        CheckTopDragStateRejections(fixture, Sample);
        CheckOsDockingThreshold(fixture);
        CheckFallbackDockingThreshold(fixture);
        CheckChangedDockingSetting(fixture);
        CheckTopReleaseDiagnostics(fixture);
        CheckChildCaptionHitResolution();
        CheckCaptionGeometryDiagnostics();
        CheckObserverDiagnostics();
        CheckOrdinaryWindowEligibility();
        CheckClientClickTransitions(fixture, Sample);
        CheckClientClickRejections(fixture, Sample);
        CheckClientStateEventBeforeRelease(fixture, Sample);
        CheckClientClickCancellation(fixture, Sample);
        CheckChildCaptionDoubleClick(fixture, Sample);
        CheckChildCaptionTopDrag(fixture, Sample);
        CheckInvalidTitleGeometryFallback(fixture, Sample);
        CheckCaptionButtonRectangles();
        CheckDirectTopMaximize(fixture, Sample);
        CheckConfirmedReductionRoutes(fixture, Sample);
        CheckSecondWinDownDeadline(fixture, Sample);
        CheckWinReleaseAndRepress(fixture);
        CheckIndependentWinDownReduction(fixture, Sample);
        CheckUnattributedReduction(fixture, Sample);

        return samples;

        void Sample(WindowCandidate candidate, string? expected) =>
            samples.Add(
                new
                {
                    candidate = CandidateProtocol.V2(
                        candidate,
                        samples.Count + 1,
                        samples.Count + 1
                    ),
                    expected,
                }
            );
    }

    private sealed class WindowStateCases
    {
        internal MonitorBounds Screen { get; } = new(0, 0, 1920, 1080);
        internal WindowState Start { get; }
        internal WindowState Maximized => Start with { Show = SW_SHOWMAXIMIZED };
        internal WindowState Minimized => Start with { Show = SW_SHOWMINIMIZED };

        internal WindowStateCases()
        {
            Start = normal with
            {
                App = WindowTargetPolicy.ApplicationCategory,
                Monitor = Screen,
                Work = Screen,
                DisplayLayout = "stable",
            };
        }
    }

    private static void CheckCaptionlessStateOperations(
        WindowStateCases fixture,
        Action<WindowCandidate, string?> sample
    )
    {
        var screen = fixture.Screen;
        var start = fixture.Start;
        var max = fixture.Maximized;
        var min = fixture.Minimized;
        var cases = new (
            string Route,
            WindowState Before,
            WindowState After,
            string Operation,
            string Origin,
            string Expected
        )[]
        {
            ("win-up", start, max, "maximize", "key", "W03"),
            ("win-down-restore", max, start, "restore", "key", "W04"),
            ("win-down-minimize", start, min, "minimize", "key", "W04"),
            ("max-button", start, max, "maximize", "mouse", "W03"),
            ("restore-button", max, start, "restore", "mouse", "W04"),
            ("min-button", start, min, "minimize", "mouse", "W04"),
            ("double-max", start, max, "maximize", "mouse", "W03"),
            ("double-restore", max, start, "restore", "mouse", "W04"),
            ("top-drag", start, max, "maximize", "mouse", "W03"),
        };
        foreach (var (route, beforeState, afterState, operation, origin, expected) in cases)
            Check(
                $"captionless target records state operation: {route}",
                () =>
                {
                    var tracker = Tracker();
                    var before = ReadCaptionlessTarget(beforeState);
                    var after = ReadCaptionlessTarget(afterState);
                    Equal(true, before is not null && after is not null);
                    ApplyCaptionlessInput(tracker, route, before!, screen);
                    var result =
                        (
                            route == "top-drag"
                                ? tracker.FinishMove(11, after, 200, 11, "2026-10-28")
                                : tracker.Complete(
                                    11,
                                    before,
                                    after!,
                                    200,
                                    11,
                                    "2026-10-28",
                                    screen
                                )
                        ) as WindowCandidate;
                    Equal(true, result is not null);
                    Equal(operation, result!.operation);
                    Equal(origin, result.origin);
                    sample(result, expected);
                }
            );
    }

    private static WindowState? ReadCaptionlessTarget(WindowState state) =>
        WindowTargetPolicy.Allows(state.Process, 99, 0, 0, false, false, "fixture-root", true)
            ? state with
            {
                HasCaption = false,
            }
            : null;

    private static void ApplyCaptionlessInput(
        CandidateTracker tracker,
        string route,
        WindowState before,
        MonitorBounds screen
    )
    {
        if (route.StartsWith("win-"))
        {
            tracker.Key(
                11,
                before,
                route == "win-up" ? (uint)VK_UP : (uint)VK_DOWN,
                true,
                false,
                0,
                0
            );
            return;
        }

        ApplyCaptionlessMouse(tracker, route, before, screen);
    }

    private static void ApplyCaptionlessMouse(
        CandidateTracker tracker,
        string route,
        WindowState before,
        MonitorBounds screen
    )
    {
        int hit = route switch
        {
            "double-max" or "double-restore" or "top-drag" => HTCAPTION,
            "min-button" => HTMINBUTTON,
            _ => HTMAXBUTTON,
        };
        tracker.Mouse(11, before, hit, default, 0, 500, 0, false, true);
        if (route.StartsWith("double-"))
            tracker.Mouse(11, before, hit, default, 100, 500, 0, false, true);
        if (route == "top-drag")
        {
            tracker.MoveStart(11, 100);
            tracker.MouseReleased(new Point { X = 900, Y = 0 }, screen, screen, 0);
        }
    }

    private sealed record WindowTargetCase
    {
        internal uint Process { get; init; } = 7;
        internal uint SelfProcess { get; init; } = 99;
        internal long? Style { get; init; } = 0;
        internal long? Extended { get; init; } = 0;
        internal bool Owned { get; init; }
        internal bool? Cloaked { get; init; } = false;
        internal string? Class { get; init; } = "fixture-root";
        internal bool Ordinary { get; init; } = true;

        internal bool Allows() =>
            WindowTargetPolicy.Allows(
                Process,
                SelfProcess,
                Style!.Value,
                Extended!.Value,
                Owned,
                Cloaked,
                Class,
                Ordinary
            );
    }

    private static (string Name, WindowTargetCase Target)[] UnsafeCaptionlessTargets() =>
        [
            ("self", new() { SelfProcess = 7 }),
            ("child", new() { Style = 0x40000000 }),
            ("owned", new() { Owned = true }),
            ("tool", new() { Extended = 0x80 }),
            ("no-activate", new() { Extended = 0x08000000 }),
            ("cloaked", new() { Cloaked = true }),
            ("unknown-cloak", new() { Cloaked = null }),
            ("unknown-class", new() { Class = null }),
            ("shell", new() { Class = "Shell_TrayWnd" }),
            ("elevated", new() { Ordinary = false }),
        ];

    private static void CheckCaptionlessTargetRejections()
    {
        foreach (var (name, target) in UnsafeCaptionlessTargets())
            Check(
                $"captionless input still rejects unsafe target: {name}",
                () => Equal(false, target.Allows())
            );
    }

    private static void CheckOrdinaryWindowEligibility()
    {
        Check(
            "general target eligibility is independent of process names and excludes nonordinary windows",
            () =>
            {
                var target = new WindowTargetCase
                {
                    Process = 42,
                    SelfProcess = 7,
                    Style = WS_CAPTION,
                    Class = "CabinetWClass",
                };
                foreach (
                    string cls in new[]
                    {
                        "CabinetWClass",
                        "Notepad",
                        "Chrome_WidgetWin_1",
                        "custom-standard-caption",
                    }
                )
                    Equal(true, (target with { Class = cls }).Allows());
                Equal(false, (target with { Process = 0 }).Allows());
                Equal(false, (target with { Process = 7 }).Allows());
                Equal(false, (target with { Ordinary = false }).Allows());
                Equal(true, (target with { Style = 0 }).Allows());
                Equal(false, (target with { Style = WS_CAPTION | 0x40000000 }).Allows());
                Equal(false, (target with { Extended = 0x80 }).Allows());
                Equal(false, (target with { Extended = 0x08000000 }).Allows());
                Equal(false, (target with { Owned = true }).Allows());
                Equal(false, (target with { Cloaked = true }).Allows());
                Equal(false, (target with { Cloaked = null }).Allows());
                Equal(false, (target with { Class = null }).Allows());
                Equal(false, (target with { Class = "" }).Allows());
                foreach (
                    string cls in new[]
                    {
                        "Shell_TrayWnd",
                        "Shell_SecondaryTrayWnd",
                        "Progman",
                        "WorkerW",
                        "XamlExplorerHostIslandWindow",
                        "MultitaskingViewFrame",
                    }
                )
                    Equal(false, (target with { Class = cls }).Allows());
            }
        );
    }
}
