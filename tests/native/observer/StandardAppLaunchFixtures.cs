using System.Runtime.InteropServices;
using ShortcutExpert.Detection;
using static NativeMethods;
using Point = NativeMethods.Point;

namespace ShortcutExpert.Tests;

internal static partial class Program
{
    private const nint ExplorerTarget = 710;
    private const nint SettingsTarget = 711;
    private const nint TaskManagerTarget = 712;
    private const nint StartSurface = 714;
    private const nint SearchSurface = 715;
    private const nint TaskbarSurface = 719;

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf16)]
    private static partial void FixtureStandardWindows(string? directory);

    private static void StandardAppLaunchFixtures()
    {
        FixtureStandardWindows(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        try
        {
            StandardWindowIdentity();
            StandardWindowBaseline();
            DedicatedKeyEmission();
            ShellMouseEmission();
            StartLaunchAfterStationaryHover();
            StartLaunchAfterPointerMove();
            StartViewInvalidation();
            StartViewDeadlineAndIdentity();
            SearchViewLaunch();
            RecentSearchPressDuringRefresh();
            RecentSearchPressRejectsStaleItem();
            RecentSearchPressWaitsForReply(0, 75);
            RecentSearchPressWaitsForReply(950, 50);
            RecentSearchPressWaitsForReply(1000, 0);
            RecentSearchPressWaitsForReply(0, 75, elapsed: 76);
            RecentSearchPressReplacesSupersededRead(75, 45, 75);
            RecentSearchPressReplacesSupersededRead(990, 10, 10);
            RecentSearchPressTimesOut();
            RecentSearchChangeBetweenPressAndRelease();
            SearchViewInvalidation();
            SearchViewRetriesAreBounded();
            StaleAndCompetingInput();
            TaskbarLaunchObservation();
        }
        finally
        {
            FixtureStandardWindows(null);
            FixtureTargets(Root, Root, Root);
            FixtureState(SW_SHOWNORMAL, 0);
            FixturePointer(10, 10);
        }
    }

    private static void StandardWindowIdentity()
    {
        FixtureState(SW_SHOWNORMAL, 0);
        Equal<StandardApp?>(StandardApp.Explorer, StandardAppWindow.Identify(ExplorerTarget));
        Equal<StandardApp?>(StandardApp.Settings, StandardAppWindow.Identify(SettingsTarget));
        Equal<StandardApp?>(StandardApp.Settings, StandardAppWindow.Identify(713));
        Equal<StandardApp?>(StandardApp.TaskManager, StandardAppWindow.Identify(TaskManagerTarget));
        foreach (nint window in new nint[] { 0, Child, 716, 717, 718, 720, 721, 722 })
            Equal<StandardApp?>(null, StandardAppWindow.Identify(window));
        FixtureState(SW_SHOWMINIMIZED, 0);
        Equal<StandardApp?>(null, StandardAppWindow.Identify(ExplorerTarget));
        FixtureState(SW_SHOWNORMAL, 0);
        Equal(true, StandardAppWindow.ShellLaunchSurface(StartSurface));
        Equal(true, StandardAppWindow.ShellLaunchSurface(SearchSurface));
        Equal(true, StandardAppWindow.ShellLaunchSurface(TaskbarSurface));
        Equal(false, StandardAppWindow.ShellLaunchSurface(ExplorerTarget));
        Equal(false, StandardAppWindow.ShellLaunchSurface(0));
    }

    private static void StandardWindowBaseline()
    {
        FixtureTargets(0, 0, 0);
        Equal<TaskbarWindowBaseline?>(null, TaskbarLaunchWindows.Capture());
        FixtureTargets(ExplorerTarget, ExplorerTarget, ExplorerTarget);
        var capture = TaskbarLaunchWindows.Capture()!;
        Equal(ExplorerTarget, capture.Foreground);
        Equal(true, capture.Windows.Contains(new(ExplorerTarget, 710, 1)));
        Equal(true, capture.Windows.Contains(new(720, 720, 1)));
        Equal(true, capture.Hidden.Contains(new(716, 716, 1)));
        Equal(true, capture.Hidden.Contains(new(718, 718, 1)));
        Equal<TaskbarWindow?>(null, TaskbarLaunchWindows.Identity(717));
        FixtureState(SW_SHOWMINIMIZED, 0);
        Equal(true, TaskbarLaunchWindows.Capture()!.Windows.Contains(new(718, 718, 1)));
        FixtureState(SW_SHOWNORMAL, 0);
    }

    private static (
        DetectionSession Session,
        CandidateSink Sink,
        List<object> Output
    ) LaunchCapture()
    {
        var output = new List<object>();
        var session = new DetectionSession();
        session.Start(1);
        var sink = new CandidateSink(output.Add);
        sink.Start(1, 2);
        return (session, sink, output);
    }

    private static void DedicatedKeyEmission()
    {
        var capture = LaunchCapture();
        var confirmed = new List<StandardApp>();
        var detector = new StandardAppLaunchObserver(capture.Session, capture.Sink, confirmed.Add);
        FixtureTargets(ExplorerTarget, ExplorerTarget, ExplorerTarget);
        uint at = unchecked((uint)Environment.TickCount);
        detector.Key(1, new() { Key = VK_LWIN, Time = at }, true);
        FixtureState(SW_SHOWNORMAL, 1);
        Equal<StandardApp?>(
            StandardApp.Settings,
            detector.Key(1, new() { Key = 0x49, Time = at }, true)
        );
        detector.Foreground(1, SettingsTarget, at);
        Equal(0, capture.Output.Count);
        FixtureTargets(SettingsTarget, SettingsTarget, SettingsTarget);
        detector.Shown(1, SettingsTarget, at);
        Equal(0, capture.Output.Count);
        detector.Key(1, new() { Key = 0x49, Time = at }, false);
        Equal(StandardAppLaunchRoute.WinI, LaunchProof(capture.Output).route);
        Equal(StandardApp.Settings, confirmed.Single());
        detector.Reset();
        detector.Mouse(0x200, default, false);
        detector.Mouse(WM_RBUTTONDOWN, default, false);
        FixtureTargets(StartSurface, StartSurface, StartSurface);
        detector.Key(1, new() { Key = 0x0D, Time = at }, true);
        detector.Mouse(WM_LBUTTONUP, new() { Time = at }, true);
        detector.Key(1, new() { Key = VK_LWIN, Time = at }, true);
        Equal<StandardApp?>(null, detector.Key(1, new() { Key = 0x49, Time = at }, true));
        Equal(1, capture.Output.Count);
        FixtureState(SW_SHOWNORMAL, 0);
    }

    private static StandardAppLaunchProof LaunchProof(List<object> output) =>
        (StandardAppLaunchProof)
            (
                (IndependentResultsEvidence)((CandidateEnvelope)output.Single()).evidence
            ).results.Single();

    private static void ShellMouseEmission()
    {
        var capture = LaunchCapture();
        var diagnostics = new List<WindowDiagnosticReason>();
        long clock = 100;
        var item = new ShellLaunchItem(
            StartSurface,
            714,
            0,
            0,
            40,
            40,
            StandardApp.Settings,
            StandardAppLaunchRoute.StartContextClick,
            false
        );
        ShellLaunchHit answer = new(null, ShellContextSource.StartButton);
        using var detector = new ShellMouseLaunchObserver(
            capture.Session,
            capture.Sink,
            _ => Task.FromResult<ShellLaunchHit?>(answer),
            () => clock
        )
        {
            Diagnostic = diagnostics.Add,
        };
        detector.Start(1);
        FixturePointer(10, 10);
        FixtureTargets(ExplorerTarget, TaskbarSurface, TaskbarSurface);
        clock = 100;
        detector.Poll();
        clock = 110;
        detector.Poll();
        uint at = (uint)clock;
        var data = new MouseData
        {
            Point = new() { X = 10, Y = 10 },
            Time = at,
        };
        Equal(false, detector.Mouse(WM_RBUTTONDOWN, data));
        Equal(false, detector.Mouse(0x205, data));
        Equal(true, diagnostics.Contains(WindowDiagnosticReason.ShellLaunchContextOpened));
        FixtureTargets(StartSurface, StartSurface, StartSurface);
        answer = new(item, ShellContextSource.None, ShellReadStage.VerifiedItem);
        clock = 120;
        detector.Poll();
        clock = 130;
        detector.Poll();
        Equal(true, detector.Mouse(WM_LBUTTONDOWN, data));
        Equal(true, detector.Mouse(WM_LBUTTONUP, data));
        detector.ConfirmActive();
        Equal(0, capture.Output.Count);
        FixtureTargets(SettingsTarget, SettingsTarget, SettingsTarget);
        detector.ConfirmActive();
        Equal(StandardAppLaunchRoute.StartContextClick, LaunchProof(capture.Output).route);
        Equal(true, diagnostics.Contains(WindowDiagnosticReason.ShellLaunchInputReleased));
        Equal(true, diagnostics.Contains(WindowDiagnosticReason.ShellLaunchResultMatched));
        detector.ConfirmActive();
        Equal(1, capture.Output.Count);
        detector.Stop();
        Equal(false, detector.Mouse(WM_LBUTTONDOWN, data));
    }

    private static void StaleAndCompetingInput()
    {
        var capture = LaunchCapture();
        long clock = 100;
        var reply = new TaskCompletionSource<ShellLaunchHit?>();
        var item = new ShellLaunchItem(
            SearchSurface,
            715,
            0,
            0,
            40,
            40,
            StandardApp.Settings,
            StandardAppLaunchRoute.SearchClick,
            false
        );
        using var detector = new ShellMouseLaunchObserver(
            capture.Session,
            capture.Sink,
            _ => reply.Task,
            () => clock
        );
        detector.Start(1);
        FixtureTargets(SearchSurface, SearchSurface, SearchSurface);
        var data = new MouseData
        {
            Point = new() { X = 10, Y = 10 },
        };
        clock = 100;
        detector.Poll();
        detector.Key(true, 0);
        reply.SetResult(new(item, ShellContextSource.None, ShellReadStage.VerifiedItem));
        clock = 110;
        detector.Poll();
        Equal(false, detector.Mouse(WM_LBUTTONDOWN, data));
        clock = 120;
        detector.Poll();
        Equal(false, detector.Mouse(WM_LBUTTONDOWN, data with { Flags = LLMHF_INJECTED }));
        clock = 130;
        detector.Poll();
        clock = 140;
        detector.Poll();
        clock = 150;
        detector.Poll();
        detector.Mouse(
            0x200,
            data with
            {
                Point = new() { X = 50, Y = 10 },
            }
        );
        Equal(false, detector.Mouse(WM_LBUTTONDOWN, data));
        Equal(0, capture.Output.Count);
    }

    private static ShellSearchView SearchView(StandardApp? app = StandardApp.Settings) =>
        new(SearchSurface, 715, [new(new(0, 0, 40, 40), app)]);

    private static void SearchViewLaunch()
    {
        var capture = LaunchCapture();
        long clock = 100;
        int reads = 0;
        FixtureTargets(SearchSurface, SearchSurface, SearchSurface);
        using var detector = new ShellMouseLaunchObserver(
            capture.Session,
            capture.Sink,
            now: () => clock,
            readSearch: _ =>
            {
                reads++;
                return Task.FromResult<ShellSearchView?>(SearchView());
            }
        );
        detector.Start(1);
        clock += 100;
        detector.Poll();
        clock += 6000;
        var input = new MouseData
        {
            Point = new() { X = 10, Y = 10 },
            Time = (uint)clock,
        };
        Equal(
            false,
            detector.Mouse(
                0x200,
                input with
                {
                    Point = new() { X = 65, Y = 20 },
                }
            )
        );
        Equal(false, detector.Mouse(0x200, input));
        Equal(false, detector.Mouse(WM_LBUTTONDOWN, input with { Flags = LLMHF_INJECTED }));
        clock += 100;
        detector.Poll();
        detector.Poll();
        input.Time = (uint)clock;
        Equal(true, detector.Mouse(WM_LBUTTONDOWN, input));
        Equal(true, detector.Mouse(WM_LBUTTONUP, input));
        clock += 4000;
        FixtureTargets(SettingsTarget, SettingsTarget, SettingsTarget);
        detector.WindowEvent(new(EVENT_SYSTEM_FOREGROUND, SettingsTarget, (0, 0), (0, input.Time)));
        detector.ConfirmActive();
        Equal(StandardAppLaunchRoute.SearchClick, LaunchProof(capture.Output).route);
        Equal(1, capture.Output.Count);
        // The injected input cancels the cached view, so exactly one replacement
        // was read. Pointer movement and stationary time do not require a read.
        Equal(2, reads);
    }

    private static void SearchViewInvalidation()
    {
        long clock = 100;
        var first = new TaskCompletionSource<ShellSearchView?>();
        var second = new TaskCompletionSource<ShellSearchView?>();
        int reads = 0;
        using var cache = new ShellSearchLaunchObserver(
            () => clock,
            _ => ++reads == 1 ? first.Task : second.Task
        );
        cache.Foreground(SearchSurface);
        clock += 90;
        cache.Poll();
        cache.WindowEvent(new(EVENT_OBJECT_VALUECHANGE, SearchSurface, (-4, 1), (0, 0)));
        first.SetResult(SearchView());
        clock += 90;
        cache.Poll();
        var point = new Point { X = 10, Y = 10 };
        Equal<ShellLaunchHit?>(null, cache.Hit(SearchSurface, point));
        second.SetResult(SearchView(StandardApp.Explorer));
        Equal(StandardApp.Explorer, cache.Hit(SearchSurface, point)?.Item?.App);
        cache.WindowEvent(new(EVENT_OBJECT_CONTENTSCROLLED, SearchSurface, (-4, 1), (0, 0)));
        Equal<ShellLaunchHit?>(null, cache.Hit(SearchSurface, point));
        cache.Foreground(0);
        cache.Foreground(SearchSurface);
        Equal<ShellLaunchHit?>(null, cache.Hit(SearchSurface, point));
        var overlapping = new ShellSearchView(
            SearchSurface,
            715,
            [new(new(0, 0, 20, 20), StandardApp.Settings), new(new(0, 0, 30, 30), null)]
        );
        Equal<ShellLaunchItem?>(null, overlapping.At(point));
    }

    private static void RecentSearchPressDuringRefresh()
    {
        foreach (var app in Enum.GetValues<StandardApp>())
        {
            var capture = LaunchCapture();
            long clock = 100;
            var bounds = new Rectangle(0, 0, 40, 40);
            ShellSearchView recent = new(
                SearchSurface,
                715,
                [new(bounds, app, new(bounds, ShellSearchSection.Recent))]
            );
            FixtureTargets(SearchSurface, SearchSurface, SearchSurface);
            using var detector = new ShellMouseLaunchObserver(
                capture.Session,
                capture.Sink,
                now: () => clock,
                readSearch: _ => Task.FromResult<ShellSearchView?>(recent)
            );
            detector.Start(1);
            clock += 100;
            detector.Poll();
            detector.Poll();
            detector.WindowEvent(new(EVENT_OBJECT_LOCATIONCHANGE, SearchSurface, (-4, 1), (0, 0)));
            clock += 75;
            var input = new MouseData
            {
                Point = new() { X = 10, Y = 10 },
                Time = (uint)clock,
            };
            Equal(true, detector.Mouse(WM_LBUTTONDOWN, input));
            Equal(true, detector.Mouse(WM_LBUTTONUP, input));
            nint target = app switch
            {
                StandardApp.Explorer => ExplorerTarget,
                StandardApp.Settings => SettingsTarget,
                _ => TaskManagerTarget,
            };
            clock += 100;
            FixtureTargets(target, target, target);
            detector.WindowEvent(new(EVENT_SYSTEM_FOREGROUND, target, (0, 0), (0, (uint)clock)));
            Equal(StandardAppLaunchRoute.SearchClick, LaunchProof(capture.Output).route);
            Equal(1, capture.Output.Count);
        }
    }

    private static void RecentSearchPressRejectsStaleItem()
    {
        var bounds = new Rectangle(0, 0, 40, 40);
        ShellSearchRow row = new(
            bounds,
            StandardApp.Settings,
            new(bounds, ShellSearchSection.Recent)
        );
        ShellSearchView previous = new(SearchSurface, 715, [row]);
        ShellSearchView changed = new(SearchSurface, 715, [row, new(bounds, null)]);
        long clock = 100;
        int reads = 0;
        FixtureTargets(SearchSurface, SearchSurface, SearchSurface);
        using var cache = new ShellSearchLaunchObserver(
            () => clock,
            _ => Task.FromResult<ShellSearchView?>(++reads == 1 ? previous : changed)
        );
        cache.Foreground(SearchSurface);
        clock += 100;
        cache.Poll();
        var point = new Point { X = 10, Y = 10 };
        Equal(StandardApp.Settings, cache.Hit(SearchSurface, point)?.Item?.App);
        cache.WindowEvent(new(EVENT_OBJECT_LOCATIONCHANGE, SearchSurface, (-4, 1), (0, 0)));
        Equal<ShellLaunchHit?>(null, cache.Hit(SearchSurface, point, pressing: true));
        Equal(1, reads);
        clock += 75;
        Equal<ShellLaunchHit?>(null, cache.Hit(SearchSurface, point, pressing: true));
        Equal(2, reads);
    }

    private static void RecentSearchPressWaitsForReply(int age, int expectedBudget, int elapsed = 0)
    {
        long clock = 100;
        int waitBudget = 0;
        var pending = new TaskCompletionSource<ShellSearchView?>();
        FixtureTargets(SearchSurface, SearchSurface, SearchSurface);
        using var cache = new ShellSearchLaunchObserver(
            () => clock,
            _ => pending.Task,
            waitForRead: (task, budget) =>
            {
                Equal(false, task.IsCompleted);
                waitBudget = budget;
                clock += elapsed;
                pending.SetResult(RecentSearchView(StandardApp.Explorer));
            }
        );
        cache.Foreground(SearchSurface);
        clock += 75;
        cache.Poll();
        clock += age;
        var point = new Point { X = 10, Y = 10 };
        var hit = cache.Hit(SearchSurface, point, pressing: true);
        Equal<StandardApp?>(expectedBudget > elapsed ? StandardApp.Explorer : null, hit?.Item?.App);
        Equal(expectedBudget, waitBudget);
    }

    private static void RecentSearchPressReplacesSupersededRead(
        int age,
        int elapsed,
        int firstBudget
    )
    {
        long clock = 100;
        var old = new TaskCompletionSource<ShellSearchView?>();
        var current = new TaskCompletionSource<ShellSearchView?>();
        int reads = 0;
        var budgets = new List<int>();
        FixtureTargets(SearchSurface, SearchSurface, SearchSurface);
        using var cache = new ShellSearchLaunchObserver(
            () => clock,
            _ => ++reads == 1 ? old.Task : current.Task,
            waitForRead: (_, budget) =>
            {
                budgets.Add(budget);
                if (reads == 1)
                {
                    clock += elapsed;
                    old.SetResult(RecentSearchView(StandardApp.Settings));
                }
                else
                    current.SetResult(RecentSearchView(StandardApp.Explorer));
            }
        );
        cache.Foreground(SearchSurface);
        clock += 75;
        cache.Poll();
        cache.WindowEvent(new(EVENT_OBJECT_LOCATIONCHANGE, SearchSurface, (-4, 1), (0, 0)));
        clock += age;
        var point = new Point { X = 10, Y = 10 };
        Equal(StandardApp.Explorer, cache.Hit(SearchSurface, point, pressing: true)?.Item?.App);
        Equal(true, budgets.SequenceEqual([firstBudget, 75 - elapsed]));
        Equal(2, reads);
    }

    private static ShellSearchView RecentSearchView(StandardApp app)
    {
        var bounds = new Rectangle(0, 0, 40, 40);
        return new(SearchSurface, 715, [new(bounds, app, new(bounds, ShellSearchSection.Recent))]);
    }

    private static void RecentSearchPressTimesOut()
    {
        var capture = LaunchCapture();
        long clock = 100;
        var pending = new TaskCompletionSource<ShellSearchView?>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        FixtureTargets(SearchSurface, SearchSurface, SearchSurface);
        using var detector = new ShellMouseLaunchObserver(
            capture.Session,
            capture.Sink,
            now: () => clock,
            readSearch: _ => pending.Task
        );
        detector.Start(1);
        clock += 75;
        detector.Poll();
        var input = new MouseData
        {
            Point = new() { X = 10, Y = 10 },
            Time = (uint)clock,
        };
        Equal(false, detector.Mouse(WM_LBUTTONDOWN, input));
        var bounds = new Rectangle(0, 0, 40, 40);
        pending.SetResult(
            new(
                SearchSurface,
                715,
                [new(bounds, StandardApp.Settings, new(bounds, ShellSearchSection.Recent))]
            )
        );
        Equal(false, detector.Mouse(WM_LBUTTONUP, input));
        Equal(false, detector.Waiting);
    }

    private static void RecentSearchChangeBetweenPressAndRelease()
    {
        var capture = LaunchCapture();
        long clock = 100;
        var bounds = new Rectangle(0, 0, 40, 40);
        ShellSearchRow row = new(
            bounds,
            StandardApp.Settings,
            new(bounds, ShellSearchSection.Recent)
        );
        FixtureTargets(SearchSurface, SearchSurface, SearchSurface);
        using var detector = new ShellMouseLaunchObserver(
            capture.Session,
            capture.Sink,
            now: () => clock,
            readSearch: _ => Task.FromResult<ShellSearchView?>(new(SearchSurface, 715, [row]))
        );
        detector.Start(1);
        clock += 75;
        var input = new MouseData
        {
            Point = new() { X = 10, Y = 10 },
            Time = (uint)clock,
        };
        Equal(true, detector.Mouse(WM_LBUTTONDOWN, input));
        detector.WindowEvent(new(EVENT_OBJECT_LOCATIONCHANGE, SearchSurface, (-4, 1), (0, 0)));
        clock += 75;
        detector.Poll();
        Equal(true, detector.Mouse(WM_LBUTTONUP, input with { Time = (uint)clock }));
        Equal(false, detector.Waiting);
    }

    private static void SearchViewRetriesAreBounded()
    {
        long clock = 100;
        int reads = 0;
        using var cache = new ShellSearchLaunchObserver(
            () => clock,
            _ => Task.FromResult(++reads > 4 ? SearchView() : null)
        );
        cache.Foreground(SearchSurface);
        for (var n = 0; n < 12; n++)
        {
            clock += 1000;
            cache.Poll();
        }
        var point = new Point { X = 10, Y = 10 };
        Equal(4, reads);
        Equal<ShellLaunchHit?>(null, cache.Hit(SearchSurface, point));

        cache.WindowEvent(new(EVENT_OBJECT_VALUECHANGE, SearchSurface, (-4, 1), (0, 0)));
        clock += 100;
        cache.Poll();
        Equal(StandardApp.Settings, cache.Hit(SearchSurface, point)?.Item?.App);
        clock += 6000;
        cache.Poll();
        Equal(5, reads);
    }

    private static void StartLaunchAfterStationaryHover()
    {
        var capture = LaunchCapture();
        long clock = 100;
        int reads = 0;
        using var detector = new ShellMouseLaunchObserver(
            capture.Session,
            capture.Sink,
            now: () => clock,
            readStart: _ =>
            {
                reads++;
                return Task.FromResult<StartMenuLaunchView?>(StartView());
            }
        );
        FixturePointer(10, 10);
        FixtureTargets(StartSurface, StartSurface, StartSurface);
        detector.Start(1);
        clock += 100;
        detector.Poll();
        clock++;
        detector.Poll();
        clock += 5000;
        detector.Mouse(
            0x200,
            new()
            {
                Point = new() { X = 12, Y = 12 },
            }
        );
        detector.Poll();
        var click = new MouseData
        {
            Point = new() { X = 10, Y = 10 },
            Time = (uint)clock,
        };
        Equal(true, detector.Mouse(WM_LBUTTONDOWN, click));
        Equal(true, detector.Mouse(WM_LBUTTONUP, click));
        FixtureTargets(SettingsTarget, SettingsTarget, SettingsTarget);
        detector.ConfirmActive();
        Equal(StandardAppLaunchRoute.StartClick, LaunchProof(capture.Output).route);
        Equal(1, reads);
    }

    private static StartMenuLaunchView StartView() =>
        new(
            StartSurface,
            [
                new(
                    StartSurface,
                    714,
                    0,
                    0,
                    40,
                    40,
                    StandardApp.Settings,
                    StandardAppLaunchRoute.StartClick,
                    false
                ),
                new(
                    StartSurface,
                    714,
                    40,
                    0,
                    80,
                    40,
                    StandardApp.Explorer,
                    StandardAppLaunchRoute.StartClick,
                    false
                ),
                new(
                    StartSurface,
                    714,
                    80,
                    0,
                    120,
                    40,
                    StandardApp.TaskManager,
                    StandardAppLaunchRoute.StartClick,
                    false
                ),
            ]
        );

    private static void StartLaunchAfterPointerMove()
    {
        var capture = LaunchCapture();
        long clock = 100;
        using var detector = new ShellMouseLaunchObserver(
            capture.Session,
            capture.Sink,
            now: () => clock,
            readStart: _ => Task.FromResult<StartMenuLaunchView?>(StartView())
        );
        FixturePointer(10, 10);
        FixtureTargets(StartSurface, StartSurface, StartSurface);
        detector.Start(1);
        clock += 100;
        detector.Poll();
        detector.Poll();
        var click = new MouseData
        {
            Point = new() { X = 90, Y = 10 },
            Time = (uint)clock,
        };
        detector.Mouse(0x200, click);
        Equal(true, detector.Mouse(WM_LBUTTONDOWN, click));
        Equal(true, detector.Mouse(WM_LBUTTONUP, click));
        detector.WindowEvent(
            new(EVENT_OBJECT_HIDE, StartSurface, (OBJID_WINDOW, CHILDID_SELF), default)
        );
        Equal(false, detector.Mouse(WM_LBUTTONUP, click));
        FixtureTargets(TaskManagerTarget, TaskManagerTarget, TaskManagerTarget);
        detector.WindowEvent(
            new(EVENT_SYSTEM_FOREGROUND, TaskManagerTarget, (OBJID_WINDOW, CHILDID_SELF), default)
        );
        Equal(StandardApp.TaskManager, LaunchProof(capture.Output).app);
    }

    private static void StartViewInvalidation()
    {
        var capture = LaunchCapture();
        long clock = 100;
        var replies = new Queue<TaskCompletionSource<StartMenuLaunchView?>>();
        using var detector = new ShellMouseLaunchObserver(
            capture.Session,
            capture.Sink,
            now: () => clock,
            readStart: _ =>
            {
                var response = new TaskCompletionSource<StartMenuLaunchView?>();
                replies.Enqueue(response);
                return response.Task;
            }
        );
        FixtureTargets(StartSurface, StartSurface, StartSurface);
        FixturePointer(10, 10);
        detector.Start(1);
        clock += 100;
        detector.Poll();
        var first = replies.Dequeue();
        detector.WindowEvent(
            new(EVENT_OBJECT_REORDER, StartSurface, (OBJID_WINDOW, CHILDID_SELF), default)
        );
        first.SetResult(StartView());
        clock += 100;
        detector.Poll();
        var data = new MouseData
        {
            Point = new() { X = 10, Y = 10 },
            Time = (uint)clock,
        };
        var second = replies.Dequeue();
        Equal(false, detector.Mouse(WM_LBUTTONDOWN, data));
        second.SetResult(StartView());
        clock += 100;
        detector.Poll();
        var third = replies.Dequeue();
        third.SetResult(StartView());
        detector.Poll();
        Equal(true, detector.Mouse(WM_LBUTTONDOWN, data));
        detector.Mouse(WM_MOUSEWHEEL, data);
        Equal(false, detector.Mouse(WM_LBUTTONUP, data));
        FixtureTargets(SettingsTarget, SettingsTarget, SettingsTarget);
        detector.ConfirmActive();
        Equal(0, capture.Output.Count);
        detector.WindowEvent(
            new(EVENT_OBJECT_HIDE, StartSurface, (OBJID_WINDOW, CHILDID_SELF), default)
        );
        clock += 100;
        detector.Poll();
        Equal(0, replies.Count);
    }

    private static void StartViewDeadlineAndIdentity()
    {
        long clock = 0;
        var source = new TaskCompletionSource<StartMenuLaunchView?>();
        var observer = new StartMenuLaunchObserver(_ => source.Task, () => clock, null);
        var point = new Point { X = 10, Y = 10 };
        observer.Open(StartSurface);
        clock = 100;
        observer.Poll();
        source.SetResult(StartView());
        clock += 1001;
        observer.Poll();
        Equal<ShellLaunchHit?>(null, observer.Hit(StartSurface, point));

        source = new();
        clock += 100;
        observer.Poll();
        observer.Close();
        observer.Open(StartSurface);
        source.SetResult(StartView());
        clock += 100;
        observer.Poll();
        Equal<ShellLaunchHit?>(null, observer.Hit(StartSurface, point));

        var catalog = ShellLaunchCatalog.BuildStartCatalog(
            new() { ["設定"] = null, ["エクスプローラー"] = "Microsoft.Windows.Explorer" },
            _ => StandardApp.Settings
        );
        Equal(false, catalog.ContainsKey("設定"));
        Equal(StandardApp.Settings, catalog["Settings"]);
        var view = ShellStartMenuInspection.BuildView(
            StartSurface,
            714,
            [
                new("", "Settings", new System.Windows.Rect(0, 0, 20, 20)),
                new("", "Other", new System.Windows.Rect(10, 10, 20, 20)),
                new("", "Settings", new System.Windows.Rect(40, 0, 20, 20)),
            ],
            catalog
        );
        Equal<ShellLaunchItem?>(null, view.At(point));
        Equal<StandardApp?>(StandardApp.Settings, view.At(new() { X = 5, Y = 5 })?.App);
        Equal<StandardApp?>(StandardApp.Settings, view.At(new() { X = 50, Y = 10 })?.App);
    }

    private static void TaskbarLaunchObservation()
    {
        var capture = LaunchCapture();
        long clock = 10;
        var detector = new TaskbarDetector(
            capture.Session,
            capture.Sink,
            () => clock,
            () => "fixture",
            captureLaunch: TaskbarLaunchWindows.Capture,
            foreground: GetForegroundWindow
        );
        int snapshots = 0;
        var snapshot = new TaskbarSnapshot(
            null,
            TaskbarSurface,
            0,
            0,
            100,
            40,
            [
                new(
                    "Appid: Microsoft.AutoGenerated.{97880E4E-9653-3DA7-99DC-D2454E1F6F2E}",
                    0,
                    0,
                    30,
                    40
                ),
            ]
        );
        int pinReads = 0;
        using var observer = new TaskbarInputObserver(
            detector,
            () => clock,
            () =>
            {
                snapshots++;
                return Task.FromResult(snapshot);
            },
            () =>
            {
                pinReads++;
                return Task.FromResult(0);
            }
        );
        observer.Start(1);
        FixtureTargets(ExplorerTarget, TaskbarSurface, TaskbarSurface);
        observer.Poll();
        ++clock;
        observer.Poll();
        ++clock;
        observer.Poll();
        Equal(1, snapshots);
        Equal(1, pinReads);
        var point = new Point { X = 10, Y = 10 };
        uint at = unchecked((uint)Environment.TickCount);
        observer.Mouse(WM_LBUTTONDOWN, point, 0, at);
        ++clock;
        observer.Mouse(WM_LBUTTONUP, point, 0, at);
        observer.WindowEvent(EVENT_OBJECT_CREATE, SettingsTarget, at);
        observer.WindowEvent(EVENT_OBJECT_DESTROY, SettingsTarget, at);
        observer.WindowEvent(EVENT_OBJECT_SHOW, SettingsTarget, at);
        FixtureTargets(TaskManagerTarget, TaskbarSurface, TaskbarSurface);
        observer.WindowEvent(EVENT_SYSTEM_FOREGROUND, TaskManagerTarget, at);
        ++clock;
        observer.Poll();
        ++clock;
        observer.Poll();
        var envelope = (CandidateEnvelope)capture.Output.Single();
        Equal(
            true,
            ((IndependentResultsEvidence)envelope.evidence).results.Single()
                is IndependentTaskbarProof
        );
        observer.Stop();
        observer.Poll();
        Equal(2, snapshots);
    }
}
