using ShortcutExpert.Detection;
using static NativeMethods;

internal static partial class Program
{
    private const string ShellAppId = "fixture-app";

    private static void ShellTaskbarTests()
    {
        Check(
            "Shift digit without window change",
            () => new TaskbarReplay("key", "shift").ReplayInput()
        );
        Check("shell launches validate the press-time taskbar number", ShellTaskbarMapping);
        Check(
            "shell launches distinguish cold, existing, and additional windows",
            ShellTaskbarOutcomes
        );
        Check("taskbar input can compete before a W12 proof is possible", UnconfirmedTaskbarInput);
        Check("known Start and Search buttons do not imply another app launch", TaskbarMenuOpeners);
        Check(
            "successive pending openers preserve press evidence without a leftover block",
            SuccessiveOpeners
        );
    }

    private static void SuccessiveOpeners()
    {
        var replay = new TaskbarReplay("mouse", "unknown");
        var snapshot = replay.Layout with
        {
            MenuOpeners = [new("StartButton", 50, 0, 20, 40), new("SearchButton", 70, 0, 20, 40)],
        };
        replay.Detector.Complete(replay.Detector.BeginQuery(replay.At), snapshot, 7, null);
        foreach (int x in new[] { 55, 75 })
        {
            replay.At += 50;
            replay.Detector.Mouse(
                new(WM_LBUTTONUP, new() { X = x, Y = 10 }, 11, false, false)
                {
                    TaskbarSurface = true,
                }
            );
        }
        var before = replay.Detector.ShellLayoutAtPress();
        Equal(true, before is not null);
        Equal<TaskbarLaunchLayout?>(null, replay.Detector.ShellLayout());
        replay.At += 50;
        replay.Detector.Complete(replay.Detector.BeginQuery(replay.At), snapshot, 7, null);
        Equal(before?.Revision, replay.Detector.ShellLayout()?.Revision);
    }

    private static void TaskbarMenuOpeners()
    {
        foreach (
            var (blocked, age, root, x, moved) in new (bool, int, nint, int, bool)[]
            {
                (false, 100, 11, 55, false), // Start
                (false, 100, 11, 75, false), // Search
                (true, 751, 11, 55, false), // stale opener location
                (true, 100, 19, 55, false), // secondary taskbar
                (true, 100, 11, 10, false), // app button
                (true, 100, 11, 55, true), // app moved to the prior opener location
            }
        )
        {
            var replay = new TaskbarReplay("mouse", "unknown");
            var snapshot = replay.Layout with
            {
                MenuOpeners =
                [
                    new("StartButton", 50, 0, 20, 40),
                    new("SearchButton", 70, 0, 20, 40),
                ],
            };
            replay.Detector.Complete(replay.Detector.BeginQuery(replay.At), snapshot, 7, null);
            replay.At += age;
            replay.Detector.Mouse(
                new(WM_LBUTTONUP, new() { X = x, Y = 10 }, root, false, false)
                {
                    TaskbarSurface = true,
                }
            );
            Equal<TaskbarLaunchLayout?>(null, replay.Detector.ShellLayout());
            replay.At += 50;
            var after = moved
                ? snapshot with
                {
                    Items = [snapshot.Items[0] with { X = 50 }],
                }
                : snapshot;
            replay.Detector.Complete(replay.Detector.BeginQuery(replay.At), after, 7, null);
            Equal(blocked, replay.Detector.ShellLayout() is null);
        }
    }

    private static void UnconfirmedTaskbarInput()
    {
        foreach (var origin in new[] { "key", "mouse", "unmatched-shift" })
        {
            var replay = new TaskbarReplay(origin, "unknown");
            if (origin == "key")
                replay.Detector.Key(new(0x31, true, false, false) { WinDown = true });
            else
                replay.Detector.Mouse(
                    new(WM_LBUTTONUP, new(), 11, false, false)
                    {
                        TaskbarSurface = true,
                        Shift = origin == "unmatched-shift",
                    }
                );
            replay.At += 100;
            replay.Detector.Complete(replay.Detector.BeginQuery(replay.At), replay.Layout, 7, null);
            Equal<TaskbarLaunchLayout?>(null, replay.Detector.ShellLayout());
            Equal(0, replay.Output.Count);
            replay.At += LaunchWindowResult.ResultDeadlineMs;
            replay.Detector.Complete(replay.Detector.BeginQuery(replay.At), replay.Layout, 7, null);
            Equal(true, replay.Detector.ShellLayout() is not null);
        }
    }

    private static TaskbarLaunchLayout ShellLayout()
    {
        var items = Enumerable
            .Range(1, 10)
            .Select(slot => new TaskbarItem(
                "Appid: " + (slot == 10 ? ShellAppId : $"other-{slot}"),
                slot * 40,
                0,
                40,
                40
            ))
            .ToArray();
        return new(new(null, 11, 0, 0, 500, 40, items), 100, 2, 7, null);
    }

    private static void ShellTaskbarMapping()
    {
        var layout = ShellLayout();
        var slot = ShellTaskbarSlot.Bind(layout, ShellAppId, 200)!;
        Equal(10, slot.Slot);
        Equal<ShellTaskbarSlot?>(null, ShellTaskbarSlot.Bind(layout, "absent", 200));
        Equal<ShellTaskbarSlot?>(null, ShellTaskbarSlot.Bind(layout, ShellAppId, 851));
        var reordered = layout.Snapshot with { Items = layout.Snapshot.Items.Reverse().ToArray() };
        var duplicate = layout.Snapshot with
        {
            Items = [.. layout.Snapshot.Items, layout.Snapshot.Items[9]],
        };
        Equal<ShellTaskbarSlot?>(
            null,
            ShellTaskbarSlot.Bind(layout with { Snapshot = duplicate }, ShellAppId, 200)
        );
        foreach (
            var after in new[]
            {
                layout with
                {
                    ObservedAt = 220,
                },
                layout with
                {
                    ObservedAt = 230,
                    Snapshot = reordered,
                },
                layout with
                {
                    ObservedAt = 230,
                    Revision = 4,
                },
                layout with
                {
                    ObservedAt = 230,
                    Process = 8,
                },
            }
        )
            Equal<IndependentTaskbarProof?>(
                null,
                slot.Confirm(
                    after,
                    (220, 250),
                    IndependentTaskbarRoute.StartClick,
                    ShellTaskbarResult.NewWindow
                )
            );
    }

    private static void ShellTaskbarOutcomes()
    {
        var target = new TaskbarWindow(31, 17, 14);
        var old = new TaskbarWindow(32, 17, 14);
        var cases = new (
            TaskbarWindow[] Seen,
            uint? CreatedAt,
            bool Direct,
            bool Match,
            bool Released,
            bool Destroyed,
            ShellTaskbarResult? Result
        )[]
        {
            ([], 225, true, true, true, false, ShellTaskbarResult.NewWindow),
            ([target], null, false, true, true, false, ShellTaskbarResult.ExistingWindow),
            ([old], 225, true, true, true, false, ShellTaskbarResult.AdditionalWindow),
            ([old], 225, false, true, true, false, null),
            ([old], 210, true, true, true, false, null),
            (
                [old, new TaskbarWindow(33, 17, 14)],
                225,
                true,
                true,
                true,
                false,
                ShellTaskbarResult.AdditionalWindow
            ),
            ([old], null, true, true, true, false, null),
            ([target, old], null, true, true, true, false, null),
            ([], 225, false, true, true, false, null),
            ([], null, true, true, true, false, null),
            ([], 225, true, false, true, false, null),
            ([], 225, true, true, false, false, null),
            ([target], null, true, true, true, true, null),
        };
        foreach (var item in cases)
        {
            var layout = ShellLayout();
            var launch = new ShellTaskbarLaunch(
                new("fixture.exe", false, ShellAppId),
                ShellTaskbarSlot.Bind(layout, ShellAppId, 200)!,
                new(11, item.Seen.ToHashSet())
                {
                    Hidden =
                        item.Seen.Length == 1 && item.Seen[0] == old
                            ? [new TaskbarWindow(44, 17, 14)]
                            : [],
                },
                200,
                "2026-12-21",
                IndependentTaskbarRoute.SearchClick
            )
            {
                VerifiedAtPress = true,
            };
            if (item.CreatedAt is { } createdAt)
                launch.Created(target, createdAt);
            if (item.Released)
                launch.Release(220, 220);
            launch.Foreground(target, 230);
            launch.Visibility(target, item.Match, 245);
            if (item.Destroyed)
                launch.Destroyed(target.Handle, 246);
            var result = launch.Confirm(target, layout with { ObservedAt = 240 }, 250, item.Direct);
            Equal(item.Result, result?.result);
        }
    }
}
