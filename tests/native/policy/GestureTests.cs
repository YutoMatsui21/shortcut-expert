using ShortcutExpert.Detection;
using static NativeMethods;

internal static partial class Program
{
    private static WindowState GesturePlacementState() =>
        normal with
        {
            Monitor = new(0, 0, 1000, 800),
            Work = new(0, 0, 1000, 800),
            Frame = new(0, 0, 500, 800),
            Dpi = 96,
            DisplayLayout = "one",
            Arranged = true,
        };

    private static void GestureTests()
    {
        CheckGestureKeyOwnership();
        CheckPlacementGestureReuse();
        CheckGesturePointerLifecycle();
        CheckGestureDragLifecycle();
        CheckSuccessfulDrag();
        CheckGestureKeySeries();
        CheckGestureCancellation();
        CheckGestureDeadline();
    }

    private static void CheckGestureKeyOwnership()
    {
        Check(
            "unrelated source release cannot end the current physical input",
            () =>
            {
                var tracker = Tracker();
                Mouse(tracker, hit: HTCAPTION);
                var mouse = tracker.Gestures.Current!;
                tracker.KeyReleased(VK_LWIN, 10);
                Equal(GestureManager.Phase.Observing, mouse.State);
                tracker.ClearInput();
                tracker.Key(new(0, 11, 20, normal, VK_LWIN, true, false, 0));
                tracker.Key(new(0, 11, 30, normal, VK_UP, true, false, 0));
                var key = tracker.Gestures.Current!;
                ReleaseGestureMouse(tracker, 40);
                Equal(GestureManager.Phase.Observing, key.State);
            }
        );
        Check(
            "discarded maximize confirmations and injected releases retire their gesture",
            () =>
            {
                foreach (bool injected in new[] { false, true })
                {
                    var tracker = Tracker();
                    tracker.Key(new(0, 11, 10, normal, VK_UP, true, false, 0));
                    var old = tracker.Gestures.Current!;
                    if (injected)
                        tracker.FinishKey(new(0, 11, 20, maximized, true, "2026-11-11"));
                    else
                        tracker.ConfirmMaximize(
                            new(0, 11, 20, maximized with { Process = 8 }, 11, "2026-11-11")
                        );
                    Equal(GestureManager.Phase.Cancelled, old.State);
                    Equal(false, tracker.Gestures.Complete(old, new(11, new(30, maximized))));
                }
            }
        );
        Check(
            "unrelated key input retires an unowned maximize gesture",
            () =>
            {
                var tracker = Tracker();
                tracker.Key(new(0, 11, 10, normal, VK_UP, true, false, 0));
                var old = tracker.Gestures.Current!;
                tracker.Key(new(0, 11, 20, normal, 0x41, true, false, 0));
                Equal(GestureManager.Phase.Cancelled, old.State);
                Equal(false, tracker.Gestures.Complete(old, new(11, new(30, maximized))));
            }
        );
    }

    private static void CheckPlacementGestureReuse()
    {
        Check(
            "same Win Up reuses the maximize gesture when placement begins",
            () =>
            {
                var tracker = Tracker();
                var half = GesturePlacementState();
                tracker.Key(new(0, 11, 0, half, VK_LWIN, true, false, 0));
                tracker.Key(new(0, 11, 10, half, VK_UP, true, false, 0));
                var maximize = tracker.Gestures.Maximize!.Gesture;
                Equal(maximize, tracker.Gestures.Current);
                var end = half with { Show = SW_SHOWMAXIMIZED, Arranged = false };
                Equal(
                    true,
                    tracker.ConfirmMaximize(new(0, 11, 50, end, 11, "2026-11-11"))
                        is WindowCandidate
                );
                Equal(GestureManager.Phase.Completed, maximize.State);
                Equal(end, maximize.End!.State);
            }
        );
        Check(
            "maximize timeout cannot expire the ongoing Win held placement gesture",
            () =>
            {
                var tracker = Tracker();
                var half = GesturePlacementState();
                var start = half with { Arranged = false, Frame = new(100, 100, 600, 500) };
                tracker.Key(new(0, 11, 0, start, VK_LWIN, true, false, 0));
                tracker.Key(new(0, 11, 10, start, VK_LEFT, true, false, 0));
                var series = tracker.Gestures.Current!;
                tracker.KeyReleased(VK_LEFT);
                tracker.Key(new(0, 11, 30, half, VK_UP, true, false, 0));
                Equal<nint?>(null, tracker.MaximizeTarget(1031));
                Equal(GestureManager.Phase.Observing, series.State);
                tracker.KeyReleased(VK_UP);
                tracker.Key(new(0, 11, 2000, half, VK_DOWN, true, false, 0));
                Equal(series, tracker.Gestures.Current);
                tracker.KeyReleased(VK_DOWN);
                tracker.KeyReleased(VK_LWIN);
                var bottom = half with { Frame = new(0, 400, 500, 400) };
                Equal(
                    true,
                    tracker.FinishKey(new(0, 11, 2050, bottom, false, "2026-11-11"))
                        is PlacementResult
                );
                Equal(GestureManager.Phase.Completed, series.State);
                Equal(bottom, series.End!.State);
            }
        );
    }

    private static void CheckGesturePointerLifecycle()
    {
        Check(
            "other mouse messages terminate an abandoned press but movement retains drag identity",
            () =>
            {
                var tracker = Tracker();
                Mouse(
                    tracker,
                    hit: 1 /* HTCLIENT */
                );
                var old = tracker.Gestures.Current!;
                tracker.MouseMessage(0x204);
                Equal(GestureManager.Phase.Cancelled, old.State);
                tracker.MouseReleased(default, null, null, 0);
                Equal(false, tracker.Gestures.Complete(old, new(11, new(30, maximized))));
                Mouse(
                    tracker,
                    hit: 1 /* HTCLIENT */
                    ,
                    at: 40
                );
                var current = tracker.Gestures.Current!;
                tracker.MouseMoved(new Point { X = 100, Y = 100 }, 0);
                Equal(GestureManager.Phase.Observing, current.State);
                tracker.MoveStart(11, 50);
                Equal(current, tracker.Gestures.Drags[11].Gesture);
            }
        );
        Check(
            "gesture click retains timed snapshots and completes only once",
            () =>
            {
                var tracker = Tracker();
                Mouse(tracker, at: 10);
                var manager = tracker.Gestures;
                var click = manager.Current!;
                Equal(10L, click.Start.At);
                Equal(normal, click.Start.State);
                Equal("caption", click.Source);
                ReleaseGestureMouse(tracker, 20);
                Equal(GestureManager.Phase.AwaitingResult, click.State);
                Equal<long?>(20, click.ReleasedAt);
                Complete(tracker, at: 35);
                Equal(GestureManager.Phase.Completed, click.State);
                Equal(35L, click.End!.At);
                Equal(maximized, click.End.State);
                Equal(false, manager.Complete(click, new(11, new(40, maximized))));
                Equal(false, manager.Cancel(click));
                Equal(35L, click.End.At);
            }
        );
    }

    private static void CheckGestureDragLifecycle()
    {
        Check(
            "gesture drag uses the physical press through intermediate restore and release",
            () =>
            {
                var tracker = Tracker();
                Mouse(tracker, hit: HTCAPTION, at: 10);
                var drag = tracker.Gestures.Current!;
                tracker.MoveStart(11, 20);
                Equal(drag, tracker.Gestures.Current);
                Equal(drag, tracker.Gestures.Drags[11].Gesture);
                Equal(10L, drag.Start.At);
                Equal<object?>(
                    null,
                    tracker.Complete(new(0, 11, 30, normal, normal, 11, "2026-11-11", null))
                );
                Equal(GestureManager.Phase.Observing, drag.State);
                ReleaseGestureMouse(tracker, 50);
                Equal(GestureManager.Phase.AwaitingResult, drag.State);
                // A rejected operation still terminates this input; no later END can revive it.
                Equal<object?>(null, tracker.FinishMove(new(0, 11, 60, normal, 11, "2026-11-11")));
                Equal(GestureManager.Phase.Cancelled, drag.State);
                Equal(false, tracker.Gestures.Complete(drag, new(11, new(70, maximized))));
            }
        );
    }

    private static void CheckSuccessfulDrag()
    {
        Check(
            "gesture successful drag associates the terminal snapshot with the original press",
            () =>
            {
                var tracker = Tracker();
                var start = normal with
                {
                    Monitor = new(0, 0, 1000, 800),
                    Work = new(0, 0, 1000, 800),
                };
                tracker.Mouse(new(0, 11, 10, start, HTCAPTION, default, 500, 0, false, true));
                var gesture = tracker.Gestures.Current!;
                tracker.MoveStart(11, 20);
                ReleaseGestureMouse(tracker, 100, new Point { X = 500, Y = 0 }, start);
                var end = start with { Show = SW_SHOWMAXIMIZED };
                Equal(
                    true,
                    tracker.FinishMove(new(0, 11, 110, end, 11, "2026-11-11")) is WindowCandidate
                );
                Equal(GestureManager.Phase.Completed, gesture.State);
                Equal(start, gesture.Start.State);
                Equal(end, gesture.End!.State);
                Equal(110L, gesture.End.At);
            }
        );
    }

    private static void CheckGestureKeySeries()
    {
        Check(
            "gesture key series retains one start until Win release",
            () =>
            {
                var tracker = Tracker();
                var start = normal with
                {
                    Monitor = new(0, 0, 1000, 800),
                    Work = new(0, 0, 1000, 800),
                    Frame = new(100, 100, 600, 500),
                    Dpi = 96,
                    DisplayLayout = "one",
                };
                tracker.Key(new(0, 11, 1, start, VK_LWIN, true, false, 0));
                tracker.Key(new(0, 11, 10, start, VK_LEFT, true, false, 0));
                var series = tracker.Gestures.Current!;
                tracker.KeyReleased(VK_LEFT);
                var half = start with { Arranged = true, Frame = new(0, 0, 500, 800) };
                tracker.Key(new(0, 11, 30, half, VK_UP, true, false, 0));
                Equal(series, tracker.Gestures.Current);
                Equal(start, series.Start.State);
                Equal<object?>(null, tracker.FinishKey(new(0, 11, 35, half, false, "2026-11-11")));
                tracker.KeyReleased(VK_UP);
                tracker.KeyReleased(VK_LWIN);
                Equal(GestureManager.Phase.AwaitingResult, series.State);
                var quarter = half with { Frame = new(0, 0, 500, 400) };
                Equal(
                    true,
                    tracker.FinishKey(new(0, 11, 40, quarter, false, "2026-11-11"))
                        is PlacementResult
                );
                Equal(GestureManager.Phase.Completed, series.State);
                Equal(quarter, series.End!.State);
            }
        );
    }

    private static void CheckGestureCancellation()
    {
        Check(
            "gesture cancellation replacement and reset reject stale completions",
            () =>
            {
                var manager = new GestureManager();
                manager.Reset(1);
                var old = manager.Start(new(11, new(10, normal)), "caption", new(true, true, true));
                Equal(true, old.Injected);
                Equal(true, old.Modified);
                var next = manager.Start(new(12, new(20, normal)), "taskbar");
                Equal(GestureManager.Phase.Cancelled, old.State);
                Equal(false, old.Id == next.Id);
                Equal(false, manager.Complete(old, new(11, new(30, maximized))));
                Equal(false, manager.Complete(next, new(11, new(30, maximized))));
                Equal(
                    false,
                    manager.Complete(next, new(12, new(30, maximized with { Process = 8 })))
                );
                Equal(false, manager.Complete(next, new(12, new(19, maximized))));
                manager.Foreground(12);
                Equal<nint?>(12, next.Foreground);
                Equal(false, manager.Expire(next, 50, 50));
                Equal(true, manager.Expire(next, 51, 50));
                Equal(GestureManager.Phase.Expired, next.State);
                Equal(false, manager.Complete(next, new(12, new(60, maximized))));
                var pending = manager.Start(new(11, new(60, normal)), "key");
                manager.AwaitResult(pending, 70);
                manager.Reset(0);
                Equal(GestureManager.Phase.Cancelled, pending.State);
                manager.Reset(1); // even a reused protocol generation has a new lifecycle lease
                var current = manager.Start(new(11, new(80, normal)), "key");
                Equal(false, manager.Complete(pending, new(11, new(90, maximized))));
                Equal(true, manager.Complete(current, new(11, new(90, maximized))));
                Equal(false, manager.AwaitResult(pending, 100));
            }
        );
    }

    private static void CheckGestureDeadline()
    {
        Check(
            "gesture production cancellation and maximize deadline are terminal",
            () =>
            {
                var tracker = Tracker();
                Mouse(tracker);
                var old = tracker.Gestures.Current!;
                tracker.ClearInput();
                Equal(GestureManager.Phase.Cancelled, old.State);
                tracker.Key(new(0, 11, 10, normal, VK_UP, true, false, 0));
                var key = tracker.Gestures.Current!;
                Equal<nint?>(null, tracker.MaximizeTarget(1011));
                Equal(GestureManager.Phase.Expired, key.State);
                Mouse(tracker, hit: HTCAPTION, at: 1100);
                var drag = tracker.Gestures.Current!;
                tracker.MoveStart(11, 1110);
                tracker.ForegroundChanged(12);
                Equal(GestureManager.Phase.Cancelled, drag.State);
                Equal(false, tracker.HasDrag);
            }
        );
    }

    private static void ReleaseGestureMouse(
        CandidateTracker tracker,
        long at,
        Point point = default,
        WindowState? releaseWindow = null
    ) =>
        tracker.MouseReleased(
            new PointerRelease(point, 0)
            {
                Monitor = releaseWindow?.Monitor,
                Work = releaseWindow?.Work,
                At = at,
            }
        );
}
