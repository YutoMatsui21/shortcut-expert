using System.Runtime.InteropServices;
using ShortcutExpert.Detection;
using static NativeMethods;
using Point = NativeMethods.Point;

namespace ShortcutExpert.Tests;

internal static partial class Program
{
    private static partial class ShellTaskbarFixtures
    {
        private const nint AppWindow = 723;
        private const string AppId = "Fictional.Package_123456789abcd!App";

        [LibraryImport(Library)]
        private static partial void FixtureNewAppWindow(int ready);

        [LibraryImport(Library)]
        private static partial void FixtureShift(int pressed);

        internal static void Run()
        {
            var app = new LaunchIdentity(AppId, true, AppId);
            try
            {
                FixtureNewAppWindow(1);
                Equal<bool?>(true, LaunchIdentityWindow.Matches(AppWindow, app));
                Equal<bool?>(false, LaunchIdentityWindow.Matches(SearchSurface, app));
                Equal<bool?>(false, LaunchIdentityWindow.Matches(713, app));
                Equal<bool?>(false, LaunchIdentityWindow.Matches(721, app));
                foreach (
                    var route in new[]
                    {
                        StandardAppLaunchRoute.TaskbarClick,
                        StandardAppLaunchRoute.DesktopShortcut,
                        (StandardAppLaunchRoute)999,
                    }
                )
                    RejectUnconfirmedRoute(app, route);
                ConfirmButtonRoute(app, IndependentTaskbarRoute.StartClick);
                ConfirmButtonRoute(app, IndependentTaskbarRoute.TaskbarShiftClick);
                ShiftButtonEvidence(app);
                DirectPinResolution();
                GroupedPinResolution();
                Observe(app, existing: true, eligibleBefore: true, changedPin: false);
                Observe(app, existing: false, eligibleBefore: true, changedPin: false);
                Observe(app, existing: false, eligibleBefore: true, changedPin: true);
                Observe(app, existing: false, eligibleBefore: false, changedPin: false);
                HiddenWindowActivation(app);
                GroupSampleCannotSurviveWindowRecreation(app);
                StartScrollDoesNotWaitForSupersededReads(app);
                SupplementalStartLayout(app);
                SupplementalStartUsesOnlyMatchingTarget(app);
                SupplementalWarmupDoesNotPublishAView();
            }
            finally
            {
                FixtureNewAppWindow(0);
            }
        }

        private static TaskbarLaunchLayout PinnedLayout(LaunchIdentity app)
        {
            var button = new TaskbarItem("Appid: " + app.AppId, 0, 0, 40, 40);
            var snapshot = new TaskbarSnapshot(null, TaskbarSurface, 0, 0, 100, 40, [button]);
            return new(snapshot, 100, 1, 2, null);
        }

        private static void RejectUnconfirmedRoute(LaunchIdentity app, StandardAppLaunchRoute route)
        {
            var capture = LaunchCapture();
            FixtureNewAppWindow(1);
            FixturePointer(10, 10);
            FixtureTargets(ExplorerTarget, TaskbarSurface, TaskbarSurface);
            var item = new ShellLaunchItem(TaskbarSurface, 2, 0, 0, 40, 40, null, route, false)
            {
                Identity = app,
            };
            var layout = PinnedLayout(app);
            using var detector = new ShellMouseLaunchObserver(
                capture.Session,
                capture.Sink,
                _ =>
                    Task.FromResult<ShellLaunchHit?>(
                        new(item, ShellContextSource.None, ShellReadStage.VerifiedItem)
                    ),
                () => 100,
                taskbarLaunch: new(
                    () => layout,
                    () => 100,
                    () => Task.FromResult<TaskbarPinInventory?>(new([]))
                )
            );
            detector.Start(1);
            detector.Poll();
            detector.Poll();
            var input = new MouseData
            {
                Point = new() { X = 10, Y = 10 },
                Time = 100,
            };
            Equal(false, detector.Mouse(WM_LBUTTONDOWN, input));
            Equal(false, detector.Mouse(WM_LBUTTONUP, input with { Time = 110 }));
            Equal(false, detector.Waiting);
            Equal(0, capture.Output.Count);
        }

        private static void ConfirmButtonRoute(LaunchIdentity app, IndependentTaskbarRoute expected)
        {
            var capture = LaunchCapture();
            bool shift = expected == IndependentTaskbarRoute.TaskbarShiftClick;
            var surface = shift ? TaskbarSurface : StartSurface;
            FixtureNewAppWindow(0);
            FixturePointer(10, 10);
            FixtureTargets(surface, surface, surface);
            var item = new ShellLaunchItem(
                StartSurface,
                714,
                0,
                0,
                40,
                40,
                null,
                StandardAppLaunchRoute.StartClick,
                false
            )
            {
                Identity = app,
            };
            var layout = PinnedLayout(app);
            long clock = 100;
            using var detector = new ShellMouseLaunchObserver(
                capture.Session,
                capture.Sink,
                now: () => clock,
                readStart: _ => Task.FromResult<StartMenuLaunchView?>(new(StartSurface, [item])),
                taskbarLaunch: new(
                    () => layout,
                    () => clock,
                    () => Task.FromResult<TaskbarPinInventory?>(new([]))
                ),
                shiftOnly: () => shift
            );
            detector.Start(1);
            clock = 200;
            detector.Poll();
            detector.Poll();
            var input = new MouseData
            {
                Point = new() { X = 10, Y = 10 },
                Time = 200,
            };
            FixtureShift(shift ? 1 : 0);
            try
            {
                Equal(true, detector.Mouse(WM_LBUTTONDOWN, input));
                clock = 220;
                Equal(true, detector.Mouse(WM_LBUTTONUP, input with { Time = 220 }));
            }
            finally
            {
                FixtureShift(0);
            }
            FixtureNewAppWindow(1);
            detector.WindowEvent(new(EVENT_OBJECT_CREATE, AppWindow, (0, 0), (1, 225)));
            FixtureTargets(AppWindow, AppWindow, AppWindow);
            detector.WindowEvent(new(EVENT_SYSTEM_FOREGROUND, AppWindow, (0, 0), (1, 230)));
            clock = 500;
            layout = layout with { ObservedAt = 490 };
            detector.Poll();
            detector.Poll();
            VerifyProof(capture.Output, true, false, expected);
        }

        private static void ShiftButtonEvidence(LaunchIdentity app)
        {
            var button = new TaskbarItem("Appid: " + app.AppId, 0, 0, 40, 40);
            var snapshot = new TaskbarSnapshot(null, TaskbarSurface, 0, 0, 100, 40, [button]);
            var layout = new TaskbarLaunchLayout(snapshot, 100, 1, 719, null);
            long now = 100;
            using var observer = new ShellTaskbarLaunchObserver(
                () => layout,
                () => now,
                () => Task.FromResult<TaskbarPinInventory?>(new([]))
            );
            var point = new Point { X = 10, Y = 10 };
            Equal(true, observer.OverButton(TaskbarSurface, point));
            Equal(false, observer.OverButton(SearchSurface, point));
            Equal<ShellLaunchItem?>(null, observer.ShiftItem(TaskbarSurface, point));
            observer.PollPins(true);
            observer.PollPins(true);
            foreach (
                var unsupported in new[]
                {
                    IndependentTaskbarRoute.TaskbarClick,
                    IndependentTaskbarRoute.WinDigit,
                    IndependentTaskbarRoute.WinShiftDigit,
                    (IndependentTaskbarRoute)999,
                }
            )
                Equal<ShellTaskbarLaunch?>(
                    null,
                    observer.Begin(app, unsupported, 100, "2026-12-31")
                );
            var hit = observer.ShiftItem(TaskbarSurface, point)!;
            Equal<LaunchIdentity?>(app with { Value = app.Value.ToUpperInvariant() }, hit.Identity);
            Equal(StandardAppLaunchRoute.TaskbarClick, hit.Route);
            Equal(true, hit.Contains(point));
            Equal<ShellLaunchItem?>(null, observer.ShiftItem(SearchSurface, point));
            Equal<ShellLaunchItem?>(null, observer.ShiftItem(TaskbarSurface, new Point { X = 41 }));
            now = 851;
            Equal<ShellLaunchItem?>(null, observer.ShiftItem(TaskbarSurface, point));
            layout = layout with { ObservedAt = now };
            Equal<ShellLaunchItem?>(null, observer.ShiftItem(TaskbarSurface, point));
        }

        private static void DirectPinResolution()
        {
            var button = new TaskbarItem("Appid: fixture.desktop", 0, 0, 40, 40);
            var pin = new TaskbarPinEntry("fixture.desktop", @"C:\Fixture\App.exe", true);
            var valid = new TaskbarPinInventory([pin]);
            Equal<LaunchIdentity?>(
                new LaunchIdentity(pin.Image!.ToUpperInvariant(), false, "fixture.desktop"),
                valid.Resolve(button)
            );
            Equal<LaunchIdentity?>(null, valid.Resolve(button with { Id = "unknown" }));
            Equal<LaunchIdentity?>(
                null,
                valid.Resolve(button with { Id = "Appid: Microsoft.Windows.Explorer" })
            );
            TaskbarPinEntry[][] invalid =
            [
                [],
                [pin, pin],
                [pin with { ArgumentFree = false }],
                [pin with { CustomRelaunch = true }],
                [pin with { Image = null }],
                [pin with { Image = "relative.exe" }],
                [pin with { Image = @"C:\Fixture\doc.txt" }],
            ];
            foreach (var entries in invalid)
                Equal<LaunchIdentity?>(null, new TaskbarPinInventory(entries).Resolve(button));
        }

        private static void GroupedPinResolution()
        {
            var owner = TaskbarLaunchWindows.Identity(AppWindow)!.Value;
            var image = StandardAppWindow.Image(AppWindow)!;
            var button = new TaskbarItem("Appid: fixture.group", 0, 0, 40, 40);
            var pin = new TaskbarPinEntry(null, image, true);
            var group = new TaskbarWindowGroup(new(owner), "fixture.group") { Presented = true };
            var pins = new TaskbarPinInventory([pin])
            {
                PresentedGroupsComplete = true,
                WindowGroups = [group],
            };
            Equal<LaunchIdentity?>(
                new LaunchIdentity(image.ToUpperInvariant(), false, group.AppId),
                pins.Resolve(button)
            );
            Equal<LaunchIdentity?>(null, (pins with { WindowGroups = [] }).Resolve(button));
            Equal<LaunchIdentity?>(
                null,
                (pins with { PresentedGroupsComplete = false }).Resolve(button)
            );
            var stale = group with { Key = new(owner with { Thread = owner.Thread + 1 }) };
            Equal<LaunchIdentity?>(null, (pins with { WindowGroups = [stale] }).Resolve(button));
        }

        private static void SupplementalStartUsesOnlyMatchingTarget(LaunchIdentity app)
        {
            var target = new StartMenuActionStamp("target", new(120, 0, 160, 40));
            var moved = new StartMenuActionStamp("viewport-change", new(160, 0, 200, 40));
            var standard = StartView() with { Layout = "first-layout", Actions = [target, moved] };
            var observation = new StartMenuLaunchView(
                StartSurface,
                [
                    new(
                        StartSurface,
                        714,
                        120,
                        0,
                        160,
                        40,
                        null,
                        StandardAppLaunchRoute.StartClick,
                        false
                    )
                    {
                        Identity = app,
                    },
                ]
            )
            {
                Layout = "second-layout",
                Actions = [target, moved],
            };
            long clock = 0;
            var menu = new StartMenuLaunchObserver(
                _ => Task.FromResult<StartMenuLaunchView?>(standard),
                () => clock,
                null,
                _ => Task.FromResult<StartMenuLaunchView?>(observation)
            );
            menu.Start();
            try
            {
                menu.Open(StartSurface);
                clock = 100;
                menu.Poll();
                menu.Poll();
                var point = new Point { X = 130, Y = 10 };
                Equal<LaunchIdentity?>(app, menu.Hit(StartSurface, point)?.Item?.Identity);

                observation = observation with
                {
                    Actions = [target with { Fingerprint = "different-item" }, moved],
                };
                menu.Invalidate();
                clock = 200;
                menu.Poll();
                menu.Poll();
                Equal<ShellLaunchHit?>(null, menu.Hit(StartSurface, point));

                observation = observation with
                {
                    Actions = [target, moved],
                    Overlaps = [target.Bounds],
                };
                menu.Invalidate();
                clock = 300;
                menu.Poll();
                menu.Poll();
                Equal<ShellLaunchHit?>(null, menu.Hit(StartSurface, point));
            }
            finally
            {
                menu.Stop();
            }
        }

        private static void StartScrollDoesNotWaitForSupersededReads(LaunchIdentity app)
        {
            var reads = new Queue<TaskCompletionSource<StartMenuLaunchView?>>();
            var samples = new Queue<TaskCompletionSource<StartMenuLaunchView?>>();
            long clock = 0;
            var menu = new StartMenuLaunchObserver(
                _ => QueueStartRead(reads),
                () => clock,
                null,
                _ => QueueStartRead(samples)
            );
            menu.Start();
            try
            {
                menu.Open(StartSurface);
                clock = 100;
                menu.Poll();
                var oldRead = reads.Dequeue();
                var oldSample = samples.Dequeue();
                menu.Scroll();
                clock = 200;
                menu.Poll();
                Equal(1, reads.Count);
                Equal(1, samples.Count);

                oldRead.SetResult(StartView());
                oldSample.SetResult(StartView());
                var point = new Point { X = 130, Y = 10 };
                menu.Poll();
                Equal<ShellLaunchHit?>(null, menu.Hit(StartSurface, point));
                var view = StartView() with { Layout = "scroll-layout" };
                var item = new ShellLaunchItem(
                    StartSurface,
                    714,
                    120,
                    0,
                    160,
                    40,
                    null,
                    StandardAppLaunchRoute.StartClick,
                    false
                )
                {
                    Identity = app,
                };
                reads.Dequeue().SetResult(view);
                samples.Dequeue().SetResult(view with { Items = [item] });
                menu.Poll();
                Equal<LaunchIdentity?>(app, menu.Hit(StartSurface, point)?.Item?.Identity);
            }
            finally
            {
                menu.Stop();
            }
        }

        private static Task<StartMenuLaunchView?> QueueStartRead(
            Queue<TaskCompletionSource<StartMenuLaunchView?>> reads
        )
        {
            var response = new TaskCompletionSource<StartMenuLaunchView?>();
            reads.Enqueue(response);
            return response.Task;
        }

        private static void GroupSampleCannotSurviveWindowRecreation(LaunchIdentity app)
        {
            FixtureNewAppWindow(1);
            var owner = TaskbarLaunchWindows.Identity(AppWindow)!.Value;
            var observed = new TaskbarPinInventory([])
            {
                WindowGroups = [new(new(owner), app.AppId)],
                PresentedGroupsComplete = true,
            };
            long clock = 100;
            using var observer = new ShellTaskbarLaunchObserver(
                () => null,
                () => clock,
                () => Task.FromResult<TaskbarPinInventory?>(observed)
            );
            observer.PollPins(active: true);
            observer.PollPins(active: true);
            Equal(app.AppId, observer.Group(AppWindow));

            clock = 200;
            observer.WindowChanged(new(EVENT_OBJECT_DESTROY, AppWindow, (0, 0), (1, 200)));
            observer.WindowChanged(new(EVENT_OBJECT_CREATE, AppWindow, (0, 0), (1, 201)));
            Equal<string?>(null, observer.Group(AppWindow));

            clock = 500;
            observer.PollPins(active: true);
            observer.PollPins(active: true);
            Equal(app.AppId, observer.Group(AppWindow));
            Equal<string?>(null, observer.Group(AppWindow, after: 500));
        }

        private static void HiddenWindowActivation(LaunchIdentity app)
        {
            var hidden = new TaskbarWindow(AppWindow, (uint)AppWindow, 1);
            var other = hidden with { Handle = 724 };
            Equal(
                ShellTaskbarResult.ExistingWindow,
                ClassifyHiddenActivation(app, hidden, hidden, true)
            );
            Equal<ShellTaskbarResult?>(null, ClassifyHiddenActivation(app, hidden, hidden, false));
            Equal<ShellTaskbarResult?>(null, ClassifyHiddenActivation(app, hidden, other, true));
        }

        private static ShellTaskbarResult? ClassifyHiddenActivation(
            LaunchIdentity app,
            TaskbarWindow hidden,
            TaskbarWindow active,
            bool pinConfirmed
        )
        {
            var snapshot = new TaskbarSnapshot(
                null,
                TaskbarSurface,
                0,
                0,
                100,
                40,
                [new("Appid: " + app.AppId, 0, 0, 40, 40)]
            );
            var layout = new TaskbarLaunchLayout(snapshot, 100, 1, 2, null);
            var slot = ShellTaskbarSlot.Bind(layout, app.AppId, at: 200)!;
            var baseline = new TaskbarWindowBaseline(StartSurface, []) { Hidden = [hidden] };
            var launch = new ShellTaskbarLaunch(
                app,
                slot,
                baseline,
                200,
                "2026-01-01",
                IndependentTaskbarRoute.StartClick
            );
            launch.Release(210, 210);
            if (active != hidden)
                launch.Created(active, 220);
            launch.Foreground(active, 230);
            launch.Visibility(active, true, 230);
            return launch
                .Confirm(active, layout with { ObservedAt = 240 }, 250, pinConfirmed)
                ?.result;
        }

        private static void SupplementalWarmupDoesNotPublishAView()
        {
            var warmup = new TaskCompletionSource<StartMenuLaunchView?>();
            var view = StartView();
            var commands = new List<string>();
            using var supplemental = new SupplementalLaunchView<StartMenuLaunchView>(command =>
            {
                commands.Add(command);
                return command == "ready"
                    ? warmup.Task
                    : Task.FromResult<StartMenuLaunchView?>(view);
            });
            supplemental.Warm("ready");
            supplemental.Poll(1, () => "menu");
            Equal(1, commands.Count);
            Equal<StartMenuLaunchView?>(null, supplemental.AtRevision(1));
            warmup.SetResult(view);
            Equal<StartMenuLaunchView?>(null, supplemental.AtRevision(1));
            supplemental.Poll(1, () => "menu");
            Equal(2, commands.Count);
            Equal("menu", commands[1]);
            Equal<StartMenuLaunchView?>(view, supplemental.AtRevision(1));
        }

        private static void SupplementalStartLayout(LaunchIdentity app)
        {
            var item = new ShellLaunchItem(
                StartSurface,
                714,
                120,
                0,
                160,
                40,
                null,
                StandardAppLaunchRoute.StartClick,
                false
            )
            {
                Identity = app,
            };
            var standard = StartView() with { Layout = "layout-1" };
            var supplemental = new StartMenuLaunchView(StartSurface, [item])
            {
                Layout = "layout-1",
            };
            long clock = 100;
            var menu = new StartMenuLaunchObserver(
                _ => Task.FromResult<StartMenuLaunchView?>(standard),
                () => clock,
                null,
                _ => Task.FromResult<StartMenuLaunchView?>(supplemental)
            );
            try
            {
                menu.Start();
                menu.Open(StartSurface);
                clock += 100;
                menu.Poll();
                menu.Poll();
                var point = new Point { X = 130, Y = 10 };
                Equal<LaunchIdentity?>(app, menu.Hit(StartSurface, point)?.Item?.Identity);
                menu.Invalidate();
                standard = standard with { Layout = "layout-2" };
                clock += 100;
                menu.Poll();
                menu.Poll();
                Equal<ShellLaunchHit?>(null, menu.Hit(StartSurface, point));
            }
            finally
            {
                menu.Stop();
            }
        }

        private static void Observe(
            LaunchIdentity app,
            bool existing,
            bool eligibleBefore,
            bool changedPin
        )
        {
            var capture = LaunchCapture();
            var view = new ShellSearchView(
                SearchSurface,
                715,
                [new(new(0, 0, 40, 40), null, Identity: app)]
            );
            var layout = PinnedLayout(app);
            var goodPins = new TaskbarPinInventory([]);
            var wrongPins = new TaskbarPinInventory([new(AppId, null, false)]);
            var pins = eligibleBefore ? goodPins : wrongPins;
            long clock = 100;
            FixtureNewAppWindow(existing ? 1 : 0);
            FixtureTargets(SearchSurface, SearchSurface, SearchSurface);
            using var detector = new ShellMouseLaunchObserver(
                capture.Session,
                capture.Sink,
                now: () => clock,
                readSearch: _ => Task.FromResult<ShellSearchView?>(view),
                taskbarLaunch: new(
                    () => layout,
                    () => clock,
                    () => Task.FromResult<TaskbarPinInventory?>(pins)
                )
            );
            detector.Start(1);
            clock = 200;
            detector.Poll();
            detector.Poll();
            var input = new MouseData
            {
                Point = new() { X = 10, Y = 10 },
                Time = 200,
            };
            Equal(eligibleBefore, detector.Mouse(WM_LBUTTONDOWN, input));
            clock = 220;
            detector.Mouse(WM_LBUTTONUP, input with { Time = 220 });

            pins = changedPin ? wrongPins : goodPins;
            FixtureNewAppWindow(1);
            if (!existing)
                detector.WindowEvent(new(EVENT_OBJECT_CREATE, AppWindow, (0, 0), (1, 225)));
            FixtureTargets(AppWindow, AppWindow, AppWindow);
            detector.WindowEvent(new(EVENT_SYSTEM_FOREGROUND, AppWindow, (0, 0), (1, 230)));
            Equal(0, capture.Output.Count); // The slot observation predates the click.

            clock = 500;
            layout = layout with { ObservedAt = 490 };
            detector.Poll();
            detector.Poll();
            VerifyProof(
                capture.Output,
                eligibleBefore && !changedPin,
                existing,
                IndependentTaskbarRoute.SearchClick
            );
        }

        private static void VerifyProof(
            List<object> output,
            bool expected,
            bool existing,
            IndependentTaskbarRoute route
        )
        {
            if (!expected)
            {
                Equal(0, output.Count);
                return;
            }
            var evidence = (IndependentResultsEvidence)
                ((CandidateEnvelope)output.Single()).evidence;
            var proof = (IndependentTaskbarProof)evidence.results.Single();
            Equal(route, proof.route);
            Equal(1, proof.slot);
            Equal<ShellTaskbarResult?>(
                existing ? ShellTaskbarResult.ExistingWindow : ShellTaskbarResult.NewWindow,
                proof.result
            );
        }
    }
}
