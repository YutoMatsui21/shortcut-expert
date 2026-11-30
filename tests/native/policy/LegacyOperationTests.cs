using System.Text.Json;
using ShortcutExpert.Detection;
using static NativeMethods;

internal static partial class Program
{
    private static WindowState LeftMonitorWindow() =>
        normal with
        {
            Monitor = new MonitorBounds(-1920, 0, 1920, 1080),
            HorizontalPair = true,
            Work = new(-1920, 0, 1920, 1040),
            Dpi = 96,
            DisplayLayout = "stable",
        };

    private static void CheckLegacyOperations()
    {
        var left = LeftMonitorWindow();
        var right = left with { Monitor = new MonitorBounds(0, 0, 1920, 1080) };
        var minimized = left with { Show = SW_SHOWMINIMIZED };
        foreach (bool key in new[] { false, true })
        {
            Check(
                $"minimize {key} keeps original target after foreground changes",
                () =>
                {
                    var tracker = Tracker();
                    if (key)
                        tracker.Key(new(0, 11, 0, left, VK_DOWN, true, false, 0));
                    else
                        tracker.Mouse(
                            new(0, 11, 0, left, HTMINBUTTON, default, 500, 0, false, true)
                        );
                    var result = Complete(tracker, foreground: 12, states: (left, minimized));
                    Equal("minimize", result.GetProperty("operation").GetString());
                    Equal(true, result.GetProperty("targetMatched").GetBoolean());
                    samples.Add(result);
                    Equal<object?>(
                        null,
                        tracker.Complete(
                            new(0, 11, 136, minimized, minimized, 12, "2026-10-11", null)
                        )
                    );
                }
            );
            Check(
                $"restore {key}",
                () =>
                {
                    var tracker = Tracker();
                    var before = left with { Show = SW_SHOWMAXIMIZED };
                    if (key)
                        tracker.Key(new(0, 11, 0, before, VK_DOWN, true, false, 0));
                    else
                        tracker.Mouse(
                            new(0, 11, 0, before, HTMAXBUTTON, default, 500, 0, false, true)
                        );
                    var result = Complete(tracker, states: (before, left));
                    Equal("restore", result.GetProperty("operation").GetString());
                    samples.Add(result);
                }
            );
            CheckLegacyClose(key, left);
            CheckMonitorMoveResult(key, left, right);
        }
        CheckRejectedDrags(left, right);
        CheckIntermediateMonitorMoveRestore(left, right);
        CheckCloseCancellation(left);
    }

    private static void CheckLegacyClose(bool key, WindowState left)
    {
        Check(
            $"close {key} captures original screen and consumes input",
            () =>
            {
                var tracker = Tracker();
                if (key)
                    tracker.Key(new(0, 11, 0, left, VK_F4, false, false, 0, Alt: true));
                else
                    tracker.Mouse(new(0, 11, 0, left, HTCLOSE, default, 500, 0, false, true));
                var result = JsonSerializer.SerializeToElement(
                    tracker.Close(11, left, 135, "2026-10-11")
                );
                Equal("close", result.GetProperty("operation").GetString());
                Equal(-1920, result.GetProperty("monitor").GetProperty("x").GetInt32());
                samples.Add(result);
                Equal<object?>(null, tracker.Close(11, left, 136, "2026-10-11"));
            }
        );
    }

    private static void CheckMonitorMoveResult(bool key, WindowState left, WindowState right)
    {
        Check(
            $"monitor move {key}",
            () =>
            {
                var tracker = Tracker();
                JsonElement result;
                if (key)
                {
                    tracker.Key(new(0, 11, 0, left, VK_RIGHT, true, false, 0, Shift: true));
                    tracker.KeyReleased(VK_RIGHT);
                    result = Complete(tracker, states: (left, right));
                }
                else
                {
                    tracker.Mouse(new(0, 11, 0, left, HTCAPTION, default, 500, 0, false, true));
                    tracker.MoveStart(11, 100);
                    tracker.Complete(
                        new(
                            0,
                            11,
                            200,
                            left,
                            left with
                            {
                                Show = SW_SHOWMAXIMIZED,
                            },
                            11,
                            "2026-10-11",
                            null
                        )
                    );
                    tracker.MouseReleased(
                        new Point { X = 500, Y = 400 },
                        right.Monitor,
                        right.Work,
                        0
                    );
                    result = JsonSerializer.SerializeToElement(
                        tracker.FinishMove(new(0, 11, 5000, right, 11, "2026-10-11"))
                    );
                }
                Equal("monitor-move", result.GetProperty("operation").GetString());
                Equal("right", result.GetProperty("moveDirection").GetString());
                Equal(false, result.GetProperty("moving").GetBoolean());
                samples.Add(result);
            }
        );
    }

    private static void CheckRejectedDrags(WindowState left, WindowState right)
    {
        Check(
            "drag returns to original screen without an observation",
            () =>
            {
                var tracker = Tracker();
                tracker.Mouse(new(0, 11, 0, left, HTCAPTION, default, 500, 0, false, true));
                tracker.MoveStart(11, 100);
                tracker.Complete(new(0, 11, 300, left, right, 11, "2026-10-11", null));
                Equal<object?>(null, tracker.FinishMove(new(0, 11, 5000, left, 11, "2026-10-11")));
            }
        );
        foreach (
            string reason in new[]
            {
                "expired",
                "key",
                "read-failure",
                "process",
                "no-end",
                "display-change",
            }
        )
            Check(
                $"drag rejects {reason}",
                () =>
                {
                    var tracker = Tracker();
                    tracker.Mouse(new(0, 11, 0, left, HTCAPTION, default, 500, 0, false, true));
                    tracker.MoveStart(11, reason == "expired" ? 1001 : 100);
                    InterruptDrag(tracker, reason);
                    var after = reason switch
                    {
                        "process" => right with { Process = 8 },
                        "display-change" => right with { DisplayLayout = "changed" },
                        _ => right,
                    };
                    Equal<object?>(
                        null,
                        tracker.FinishMove(new(0, 11, 5000, after, 11, "2026-10-11"))
                    );
                }
            );
    }

    private static void InterruptDrag(CandidateTracker tracker, string reason)
    {
        if (reason == "key")
            tracker.Key(new(0, 11, 200, null, VK_SHIFT, false, false, 0));
        if (reason == "read-failure")
            tracker.ClearInput();
        if (reason == "no-end")
        {
            tracker.Reset(2);
        }
    }

    private static void CheckIntermediateMonitorMoveRestore(WindowState left, WindowState right)
    {
        Check(
            "key movement does not separately count its intermediate restore",
            () =>
            {
                var tracker = Tracker();
                var before = left with { Show = SW_SHOWMAXIMIZED };
                tracker.Key(new(0, 11, 0, before, VK_RIGHT, true, false, 0, Shift: true));
                Equal<object?>(
                    null,
                    tracker.Complete(new(0, 11, 30, before, left, 11, "2026-10-11", null))
                );
                tracker.KeyReleased(VK_RIGHT);
                var result = Complete(tracker, states: (left, right));
                Equal("monitor-move", result.GetProperty("operation").GetString());
            }
        );
    }

    private static void CheckCloseCancellation(WindowState left)
    {
        Check(
            "close cancellation has no result; unrelated destruction cannot close target",
            () =>
            {
                var tracker = Tracker();
                tracker.Mouse(new(0, 11, 0, left, HTCLOSE, default, 500, 0, false, true));
                Equal<object?>(
                    null,
                    tracker.Complete(new(0, 11, 100, left, left, 11, "2026-10-11", null))
                );
                Equal<object?>(null, tracker.Close(12, left, 135, "2026-10-11"));
                Equal(
                    "unknown",
                    JsonSerializer
                        .SerializeToElement(tracker.Close(11, left, 1001, "2026-10-11"))
                        .GetProperty("origin")
                        .GetString()
                );
            }
        );
        Check(
            "destroy with a reused process rejects old close input",
            () =>
            {
                var tracker = Tracker();
                tracker.Mouse(new(0, 11, 0, left, HTCLOSE, default, 500, 0, false, true));
                Equal<object?>(
                    null,
                    tracker.Close(11, left with { Process = 8 }, 135, "2026-10-11")
                );
            }
        );
        Check(
            "only supported exact key combinations create routes",
            () =>
            {
                Equal<string?>(
                    null,
                    new KeyChord(VK_DOWN, (true, true, false, false)).ResolveRoute()
                );
                Equal<string?>(
                    null,
                    new KeyChord(VK_F4, (true, false, true, false)).ResolveRoute()
                );
                Equal<string?>(
                    null,
                    new KeyChord(VK_RIGHT, (true, true, false, true)).ResolveRoute()
                );
                Equal(
                    "win-shift-left",
                    new KeyChord(VK_LEFT, (true, true, false, false)).ResolveRoute()
                );
            }
        );
    }
}
