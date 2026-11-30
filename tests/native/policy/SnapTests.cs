using static NativeMethods;

internal static class SnapTests
{
    internal static List<object> Run(List<string> passed)
    {
        void Check(string name, bool success)
        {
            if (!success)
                throw new Exception(name);
            passed.Add("W08 " + name);
        }
        var dwell = new SnapDwell();
        CheckDwellThreshold(Check, dwell);
        CheckDwellRecovery(Check, dwell);
        CheckSnapKeys(Check);
        CheckSnapSettings(Check);
        CheckSnapGeometry(Check);
        return CheckSnapProtocol(Check);
    }

    private static bool Advance(SnapDwell dwell, long from, long to, nint target = 11)
    {
        bool result = false;
        for (long at = from; at < to; at += 50)
            result |= dwell.Step(target, at);
        return result | dwell.Step(target, to);
    }

    private static void CheckDwellThreshold(Action<string, bool> check, SnapDwell dwell)
    {
        check("499ms does not count", !Advance(dwell, 0, 499));
        check("500ms counts once", dwell.Step(11, 500));
        check("continued dwell does not repeat", !Advance(dwell, 550, 2000));
        dwell.Step(new(new(0, KnownExit: true), 2050));
        check("exit reentry counts", Advance(dwell, 2100, 2600));
        check("changed target counts", Advance(dwell, 2650, 3150, 12));
        foreach (bool counted in new[] { false, true })
        {
            dwell.Reset();
            Advance(dwell, 0, counted ? 500 : 450);
            dwell.Step(0, 550); // failure, button, unknown setting: no confirmed exit
            check(
                $"unknown resets pending, preserves latch {counted}",
                Advance(dwell, 600, 1100) == !counted
            );
            check($"no duplicate after failure {counted}", !Advance(dwell, 1150, 1700));
        }
        dwell.Reset();
        Advance(dwell, 0, 450);
        check("gap over 200 resets", !dwell.Step(11, 651));
        check("new 500ms required after gap", !Advance(dwell, 701, 1150));
        check("new threshold after gap", dwell.Step(11, 1151));
        check("counted gap does not rearm", !Advance(dwell, 1500, 2000));
        dwell.Reset();
        Advance(dwell, 0, 300);
        check("200ms gap allowed", dwell.Step(11, 500));
    }

    private static void CheckDwellRecovery(Action<string, bool> check, SnapDwell dwell)
    {
        dwell.Reset();
        Advance(dwell, 0, 450);
        check(
            "final settings failure cannot latch an uncounted candidate",
            !dwell.Step(new(new(11, Verified: false), 500))
        );
        check("settings recovery starts fresh pending", !Advance(dwell, 550, 1049));
        check("settings recovery can count after 500ms", dwell.Step(11, 1050));
        check("resident identifies counted target", dwell.Resident == 11);
        dwell.Step(new(new(0, KnownExit: true), 1100)); // stable other root, even a fixed-size dialog
        check("confirmed other root permits returning to same target", Advance(dwell, 1150, 1650));
        dwell.Reset();
        for (long at = 0; at <= 450; at += 50)
            dwell.Step(new(new(11, Process: 7), at));
        check(
            "reused HWND in another process discards old pending",
            !dwell.Step(new(new(11, Process: 8), 500))
        );
        for (long at = 550; at < 1000; at += 50)
            dwell.Step(new(new(11, Process: 8), at));
        check("new process requires a fresh 500ms", dwell.Step(new(new(11, Process: 8), 1000)));
        dwell.Reset();
        Advance(dwell, 0, 500);
        check(
            "button-down outside never counts",
            !dwell.Sample(new(new(0, 0, true, true), 550), new(true, true, true))
        );
        for (long at = 600; at < 1100; at += 50)
            dwell.Sample(new(new(11, 0, false, true), at), new(false, true, true));
        check(
            "confirmed exit during button-down rearms return",
            dwell.Sample(new(new(11, 0, false, true), 1100), new(false, true, true))
        );
        dwell.Sample(new(new(0, 0, false, true), 1150), new(true, true, true));
        check(
            "button on same region preserves counted latch",
            !dwell.Sample(new(new(11, 0, false, true), 1200), new(false, true, true))
        );
        dwell.Sample(new(new(0, 0, true, true), 1250), new(false, false, true));
        check("injected exit does not rearm counted latch", !Advance(dwell, 1300, 1800));
    }

    private static void CheckSnapKeys(Action<string, bool> check)
    {
        var keys = new SnapKeys();
        keys.Step(new(0x5b, true, false));
        check("startup held keys rejected", !keys.Step(new(0x5a, true, false)));
        foreach (uint win in new uint[] { 0x5b, 0x5c })
        {
            keys.ObserveNeutral(true);
            keys.Step(new(win, true, false));
            check($"Win {win} first Z", keys.Step(new(0x5a, true, false)));
            check("repeat rejected", !keys.Step(new(0x5a, true, false)));
            keys.Step(new(0x5a, false, false));
            check("Z release rearms", keys.Step(new(0x5a, true, false)));
        }
        foreach (
            uint modifier in new uint[] { 0x10, 0x11, 0x12, 0xa0, 0xa1, 0xa2, 0xa3, 0xa4, 0xa5 }
        )
        {
            keys.ObserveNeutral(true);
            keys.Step(new(0x5b, true, false));
            keys.Step(new(modifier, true, false));
            check($"extra modifier {modifier}", !keys.Step(new(0x5a, true, false)));
        }
        keys.ObserveNeutral(true);
        keys.Step(new(0x5b, true, true));
        keys.Step(new(0x5b, true, false));
        keys.ObserveNeutral(false);
        check("injection taints epoch", !keys.Step(new(0x5a, true, false)));
        keys.ObserveNeutral(true);
        keys.Step(new(0x5b, true, false));
        check("neutral recovers", keys.Step(new(0x5a, true, false)));
    }

    private static void CheckSnapSettings(Action<string, bool> check)
    {
        foreach (
            var (spi, arrangement, flyout, expected) in new (
                bool?,
                object?,
                object?,
                SnapSettings
            )[]
            {
                (true, "1", 1, new(true, true)),
                (true, "1", 0, new(true, false)),
                (false, "0", 1, new(false, false)),
                (true, "1", null, new(true, null)),
                (true, "1", "1", new(true, null)),
                (true, "1", 2, new(true, null)),
                (null, "1", 1, new(null, null)),
                (false, "1", 1, new(null, null)),
                (true, "0", 1, new(null, null)),
                (true, null, 1, new(null, null)),
                (true, 1, 1, new(null, null)),
                (true, "2", 1, new(null, null)),
            }
        )
            check(
                $"settings {spi}/{arrangement}/{flyout}",
                SnapSettings.Resolve(spi, arrangement, flyout) == expected
            );
    }

    private static void CheckSnapGeometry(Action<string, bool> check)
    {
        Rect window = new() { Right = 300, Bottom = 300 },
            min =
                new()
                {
                    Left = 100,
                    Right = 140,
                    Bottom = 30,
                },
            max =
                new()
                {
                    Left = 140,
                    Right = 180,
                    Bottom = 30,
                },
            close =
                new()
                {
                    Left = 180,
                    Right = 220,
                    Bottom = 30,
                };
        check(
            "rectangles take priority",
            SnapGeometry.Source(min, max, close, window) == "title-rect"
        );
        check(
            "all empty fallback",
            SnapGeometry.Source(default, default, default, window) == "hit-fallback"
        );
        check(
            "partial geometry rejected",
            SnapGeometry.Source(default, max, default, window) == null
        );
        check("overlap rejected", SnapGeometry.Source(min, max, max, window) == null);
        check(
            "out of range rejected",
            SnapGeometry.Source(
                min,
                max,
                new()
                {
                    Left = 180,
                    Right = 301,
                    Bottom = 30,
                },
                window
            ) == null
        );
        check(
            "inverted rectangle not empty",
            SnapGeometry.Source(new() { Left = 1 }, default, default, window) == null
        );
        check("max right edge is outside", !SnapGeometry.Contains(max, new() { X = 180, Y = 10 }));
    }

    private static List<object> CheckSnapProtocol(Action<string, bool> check)
    {
        var samples = new List<object>();
        var protocol = new CandidateSink(samples.Add);
        var tracker = new CandidateTracker();
        tracker.Reset(1);
        protocol.Start(1, 2);
        foreach (string origin in new[] { "mouse", "key" })
            protocol.Invocation(
                1,
                tracker.NextTransaction(),
                origin,
                new(
                    true,
                    true,
                    true,
                    origin == "mouse" ? "title-rect" : null,
                    origin == "mouse" ? 500 : 0,
                    0,
                    new(0, 0, 1920, 1080)
                )
            );
        protocol.Invocation(2, 3, "key", new(true, true, true, null, 0, 0, null));
        protocol.Stop();
        protocol.Invocation(1, 4, "key", new(true, true, true, null, 0, 0, null));
        bool rejectedV1 = false;
        try
        {
            protocol.Start(1, 1);
        }
        catch (ArgumentException)
        {
            rejectedV1 = true;
        }
        check("v1 start fails before emission", rejectedV1);
        check("old generation, stopped, v1 suppressed", samples.Count == 2);
        check("transaction allocator shared with legacy input", tracker.NextTransaction() == 3);
        return samples;
    }
}
