using static NativeMethods;

internal static class TaskbarTests
{
    internal static List<object> Run(List<string> passed)
    {
        void Check(string name, bool ok)
        {
            if (!ok)
                throw new Exception(name);
            passed.Add("W12 " + name);
        }
        var layout = Layout();
        CheckTaskbarInput(Check, layout);
        CheckTaskbarConfirmation(Check, layout);
        return CheckTaskbarProtocol(Check);
    }

    private static TaskbarSnapshot Layout(int count = 10) =>
        new(
            null,
            11,
            0,
            0,
            1200,
            40,
            Enumerable
                .Range(1, count)
                .Select(i => new TaskbarItem("fixture" + i, i * 40, 0, 40, 40))
                .ToArray()
        );

    private static void CheckTaskbarInput(Action<string, bool> check, TaskbarSnapshot layout)
    {
        for (int i = 1; i <= 10; i++)
        {
            var keys = new TaskbarKeys();
            keys.Neutral(true);
            keys.Step(0x5b, true, false);
            uint digit = (uint)(i == 10 ? 0x30 : 0x30 + i);
            check("digit " + i, keys.Step(digit, true, false) == i);
            check("repeat " + i, keys.Step(digit, true, false) == 0);
            check("hit " + i, layout.Hit(new Point { X = i * 40, Y = 0 }) == i);
        }
        foreach (
            uint modifier in new uint[] { 0x10, 0x11, 0x12, 0xa0, 0xa1, 0xa2, 0xa3, 0xa4, 0xa5 }
        )
        {
            var keys = new TaskbarKeys();
            keys.Neutral(true);
            keys.Step(0x5b, true, false);
            keys.Step(modifier, true, false);
            check(
                "modifier " + modifier,
                keys.Step(0x31, true, false) == (modifier is 0x10 or 0xa0 or 0xa1 ? 1 : 0)
            );
        }
        foreach (uint injected in new uint[] { 0x5b, 0x31 })
        {
            var keys = new TaskbarKeys();
            keys.Neutral(true);
            keys.Step(0x5b, true, injected == 0x5b);
            check("injected " + injected, keys.Step(0x31, true, injected == 0x31) == 0);
            keys.Neutral(false);
            keys.Step(0x31, false, false);
            check("tainted chord", keys.Step(0x31, true, false) == 0);
            keys.Neutral(true);
            keys.Step(0x5b, true, false);
            check("neutral recovery", keys.Step(0x31, true, false) == 1);
        }
        var notArmed = new TaskbarKeys();
        notArmed.Step(0x5b, true, false);
        check("held at start", notArmed.Step(0x31, true, false) == 0);
        var noWin = new TaskbarKeys();
        noWin.Neutral(true);
        check("no Win", noWin.Step(0x31, true, false) == 0);
        check(
            "non app and thumbnail",
            layout.Hit(new Point { X = 20, Y = 10 }) == 0
                && layout.Hit(new Point { X = 40, Y = 40 }) == 0
        );
        check("unknown hit", TaskbarSnapshot.Unknown.Hit(new Point { X = 40, Y = 10 }) == 0);
    }

    private static void CheckTaskbarConfirmation(Action<string, bool> check, TaskbarSnapshot layout)
    {
        var confirmation = new TaskbarConfirmation();
        confirmation.Add(Pending(layout));
        check(
            "cannot confirm using pre-input query",
            confirmation.Confirm(layout, 99, 150).Length == 0
        );
        check("post input query confirms", confirmation.Confirm(layout, 101, 200).Length == 1);
        check("once only", confirmation.Confirm(layout, 201, 300).Length == 0);
        foreach (
            var changed in new[]
            {
                TaskbarSnapshot.Unknown,
                Layout(9),
                layout with
                {
                    Root = 12,
                },
                layout with
                {
                    Items = layout.Items.Reverse().ToArray(),
                },
                layout with
                {
                    X = 1,
                },
            }
        )
        {
            confirmation.Add(Pending(layout));
            check("layout change rejects", confirmation.Confirm(changed, 101, 200).Length == 0);
            check(
                "old candidate cannot revive",
                confirmation.Confirm(layout, 201, 300).Length == 0
            );
        }
        foreach (
            var p in new[]
            {
                Pending(layout, 0),
                Pending(layout, 11),
                Pending(layout, 1, 751),
                Pending(layout, 1, 100, 101),
            }
        )
        {
            confirmation.Add(p);
            check(
                "invalid mapping or freshness",
                confirmation.Confirm(layout, 1000, 1100).Length == 0
            );
        }
        confirmation.Add(Pending(layout));
        check("deadline", confirmation.Confirm(layout, 101, 2601).Length == 0);
        confirmation.Add(Pending(layout));
        confirmation.Clear();
        check("stop drops pending", confirmation.Confirm(layout, 101, 200).Length == 0);
        confirmation.Add(Pending(layout, 10, 750));
        check("inclusive age bounds", confirmation.Confirm(layout, 751, 3250).Length == 1);
    }

    private static TaskbarPending Pending(
        TaskbarSnapshot layout,
        int slot = 1,
        long at = 100,
        long snapshotAt = 0
    ) => new(1, "2026-10-21", "mouse", slot, at, snapshotAt, layout);

    private static List<object> CheckTaskbarProtocol(Action<string, bool> check)
    {
        var emitted = new List<object>();
        var protocol = new CandidateSink(emitted.Add);
        protocol.Start(1, 2);
        protocol.Taskbar(
            new(1, 1, "2026-10-21"),
            "mouse",
            new(10, true, 100, 200, new(0, 0, 1920, 1080))
        );
        protocol.Taskbar(
            new(1, 2, "2026-10-21"),
            "key",
            new(1, true, 100, 200, new(0, 0, 1920, 1080))
        );
        protocol.Stop();
        protocol.Taskbar(new(1, 3, "2026-10-21"), "mouse", new(1, true, 0, 0, null));
        protocol.Start(2, 2);
        protocol.Taskbar(new(1, 4, "2026-10-21"), "mouse", new(1, true, 0, 0, null));
        bool rejectedV1 = false;
        try
        {
            protocol.Start(3, 1);
        }
        catch (ArgumentException)
        {
            rejectedV1 = true;
        }
        check("v1 start fails before emission", rejectedV1);
        check("stop epoch and v1 reject", emitted.Count == 2);
        return emitted;
    }
}
