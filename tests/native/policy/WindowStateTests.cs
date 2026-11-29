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
        foreach (
            string route in new[]
            {
                "win-up",
                "win-down-restore",
                "win-down-minimize",
                "max-button",
                "restore-button",
                "min-button",
                "double-max",
                "double-restore",
                "top-drag",
            }
        )
            Check(
                $"captionless target records state operation: {route}",
                () =>
                {
                    var tracker = Tracker();
                    WindowState? Read(WindowState state) =>
                        WindowTargetPolicy.Allows(
                            state.Process,
                            99,
                            0,
                            0,
                            false,
                            false,
                            "fixture-root",
                            true
                        )
                            ? state with
                            {
                                HasCaption = false,
                            }
                            : null;
                    bool restore =
                        route is "win-down-restore" or "restore-button" or "double-restore";
                    var before = Read(restore ? max : start);
                    var after = Read(
                        restore ? start
                        : route is "win-down-minimize" or "min-button" ? min
                        : max
                    );
                    Equal(true, before is not null && after is not null);
                    if (route.StartsWith("win-"))
                        tracker.Key(
                            11,
                            before,
                            route == "win-up" ? (uint)VK_UP : (uint)VK_DOWN,
                            true,
                            false,
                            0,
                            0
                        );
                    else
                    {
                        int hit =
                            route.StartsWith("double-") || route == "top-drag" ? HTCAPTION
                            : route == "min-button" ? HTMINBUTTON
                            : HTMAXBUTTON;
                        tracker.Mouse(11, before!, hit, default, 0, 500, 0, false, true);
                        if (route.StartsWith("double-"))
                            tracker.Mouse(11, before!, hit, default, 100, 500, 0, false, true);
                        if (route == "top-drag")
                        {
                            tracker.MoveStart(11, 100);
                            tracker.MouseReleased(new Point { X = 900, Y = 0 }, screen, screen, 0);
                        }
                    }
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
                    Equal(
                        restore ? "restore"
                            : route is "win-down-minimize" or "min-button" ? "minimize"
                            : "maximize",
                        result!.operation
                    );
                    Equal(route.StartsWith("win-") ? "key" : "mouse", result.origin);
                    sample(result, restore || result.operation == "minimize" ? "W04" : "W03");
                }
            );
    }

    private static void CheckCaptionlessTargetRejections()
    {
        foreach (
            string mode in new[]
            {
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
            }
        )
            Check(
                $"captionless input still rejects unsafe target: {mode}",
                () =>
                {
                    Equal(
                        false,
                        WindowTargetPolicy.Allows(
                            7,
                            mode == "self" ? 7u : 99u,
                            mode == "child" ? 0x40000000 : 0,
                            mode == "tool" ? 0x80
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

    private static void CheckOrdinaryWindowEligibility()
    {
        Check(
            "general target eligibility is independent of process names and excludes nonordinary windows",
            () =>
            {
                bool Allowed(
                    uint process = 42,
                    long style = WS_CAPTION,
                    long extended = 0,
                    bool owned = false,
                    bool? cloaked = false,
                    string? windowClass = "CabinetWClass",
                    bool ordinary = true
                ) =>
                    WindowTargetPolicy.Allows(
                        process,
                        7,
                        style,
                        extended,
                        owned,
                        cloaked,
                        windowClass,
                        ordinary
                    );
                foreach (
                    string cls in new[]
                    {
                        "CabinetWClass",
                        "Notepad",
                        "Chrome_WidgetWin_1",
                        "custom-standard-caption",
                    }
                )
                    Equal(true, Allowed(windowClass: cls));
                Equal(false, Allowed(process: 0));
                Equal(false, Allowed(process: 7));
                Equal(false, Allowed(ordinary: false));
                Equal(true, Allowed(style: 0));
                Equal(false, Allowed(style: WS_CAPTION | 0x40000000));
                Equal(false, Allowed(extended: 0x80));
                Equal(false, Allowed(extended: 0x08000000));
                Equal(false, Allowed(owned: true));
                Equal(false, Allowed(cloaked: true));
                Equal(false, Allowed(cloaked: null));
                Equal(false, Allowed(windowClass: null));
                Equal(false, Allowed(windowClass: ""));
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
                    Equal(false, Allowed(windowClass: cls));
            }
        );
    }
}
