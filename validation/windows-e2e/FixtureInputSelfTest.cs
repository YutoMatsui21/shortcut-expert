using static E2EWin32;

internal sealed partial class FixtureInput
{
    internal static bool TestCancellation()
    {
        Func<bool>[] checks =
        [
            TestKeyStop,
            TestWrongPointer,
            TestMouseConflicts,
            TestDragStop,
            TestDragInterference,
            TestFinalRelease,
            TestDeniedKeyAfterRelease,
            TestDelayedPress,
            TestLateClicks,
            TestOtherDragButton,
            TestMissingRelease,
            FixtureButtons.TestMarker,
            TestButtonDuringKeys,
            () => TestRejectedPair(key: false),
            () => TestRejectedPair(key: true),
            () => TestDragConflict(MouseMessage.RightDown, true),
            () => TestDragConflict((MouseMessage)0x20A, true),
            () => TestDragConflict(MouseMessage.LeftDown, false),
            () => TestDragConflict(MouseMessage.LeftUp, false),
        ];
        return checks.All(check => check());
    }

    private static bool TestKeyStop()
    {
        var gesture = FixtureGesture.Keyboard(FixtureAction.Close, 0)!;
        var input = new FixtureInput(0, gesture);
        input.StopNewPresses();
        // Once a press is rejected its paired release must not reach the OS either.
        foreach (int key in gesture.Events)
        {
            var packet = new KeyData { Key = (uint)Math.Abs(key), Flags = key > 0 ? 0x10u : 0x90u };
            if (!input.BlockKey(packet))
                return false;
        }
        return input.KeyCount == 0 && input.Interruption is null;
    }

    private static bool TestMouseConflicts()
    {
        var gesture = FixtureGesture.ClickOther(new(10, 10), 0);
        var packet = new MouseData { Point = new(20, 10), Flags = 1 };
        var conflict = new FixtureInput(0, gesture);
        if (conflict.BlockMouse(MouseMessage.LeftDown, packet with { Flags = 0 }))
            return false;
        if (!conflict.BlockMouse(MouseMessage.LeftDown, packet))
            return false;
        return conflict.BlockMouse(MouseMessage.LeftUp, packet);
    }

    private static bool TestDragConflict(MouseMessage other, bool shouldRecover)
    {
        var gesture = new FixtureGesture("", [0x201, 0x202], new(2, 4), drag: true);
        var input = new FixtureInput(0, gesture);
        input.RecordPress(MouseMessage.LeftDown, new MouseData { Flags = 1 });
        bool blocked = input.BlockMouse(other, new MouseData());
        if (blocked || input.Interruption == null)
            return false;
        if (input.OwnsLeft != shouldRecover)
            return false;
        return input.BlockMouse(MouseMessage.LeftUp, new MouseData { Flags = 1 }) != shouldRecover;
    }

    private static FixtureGesture TestDrag() =>
        FixtureGesture.DragSequence(FixtureAction.DragReturn, new(4, 6), new(210, 90));

    private static FixtureInput TestDragInProgress(out MouseData packet, MouseData? press = null)
    {
        packet = press ?? new MouseData { Point = new(4, 6), Flags = 1 };
        var input = new FixtureInput(0, TestDrag()) { observed = 1 };
        input.RecordPress(MouseMessage.LeftDown, packet);
        return input;
    }

    private static bool TestDragInterference()
    {
        var gesture = TestDrag();
        var input = new FixtureInput(0, gesture);
        input.RecordPress(MouseMessage.LeftDown, new MouseData { Flags = 1 });
        var unexpected = new MouseData { Point = new(210, 90), Flags = 1 };
        // A correct coordinate at the wrong time is still an unrelated move.
        var finished = new FixtureInput(0, gesture);
        finished.Stop();
        return input.BlockMouse(MouseMessage.Move, unexpected)
            && input.Interruption == "unexpected-pointer-motion"
            && !finished.BlockMouse(MouseMessage.Move, unexpected)
            && finished.Interruption == "unexpected-pointer-motion";
    }

    private static bool RejectBoth(FixtureInput input, MouseMessage down, MouseMessage up)
    {
        var packet = new MouseData { Point = new(4, 6), Flags = 1 };
        return input.BlockMouse(down, packet) && input.BlockMouse(up, packet);
    }

    private static bool TestLateClicks()
    {
        var input = new FixtureInput(0, FixtureGesture.ClickOther(new(4, 6), 0)) { observed = 2 };
        return RejectBoth(input, MouseMessage.LeftDown, MouseMessage.LeftUp)
            && RejectBoth(input, MouseMessage.RightDown, MouseMessage.RightUp)
            && !input.RejectedClickOnly;
    }

    private static bool TestOtherDragButton()
    {
        var input = TestDragInProgress(out _, new MouseData { Flags = 1 });
        return RejectBoth(input, MouseMessage.RightDown, MouseMessage.RightUp)
            && input.OwnsLeft
            && !input.BlockMouse(MouseMessage.LeftUp, new MouseData { Flags = 1 })
            && !input.OwnsLeft;
    }

    private static bool TestMissingRelease()
    {
        var input = TestDragInProgress(out var packet);
        if (!input.BlockMouse(MouseMessage.RightDown, packet) || input.RefusalsSettled())
            return false;

        // No RightUp. Simulate our own tagged LeftUp without any OS input.
        bool ReleaseLeft() =>
            !input.BlockMouse(
                MouseMessage.LeftUp,
                packet with
                {
                    Extra = input.pressed.BeginRecovery(),
                }
            );
        bool keysChecked = false;
        bool clean = input.FinishRecovery(false, ReleaseLeft, () => keysChecked = true);
        return !clean && !input.OwnsLeft && keysChecked && input.missingRelease;
    }

    private static bool TestButtonDuringKeys()
    {
        var input = new FixtureInput(0, FixtureGesture.Keyboard(FixtureAction.Close, 0)!);
        return RejectBoth(input, MouseMessage.LeftDown, MouseMessage.LeftUp);
    }

    private static bool TestDelayedPress()
    {
        var gesture = FixtureGesture.ClickOther(new(5, 6), 0);
        var input = new FixtureInput(0, gesture);
        bool Denied(MouseData packet) =>
            input.BlockMouse(MouseMessage.LeftDown, packet)
            && input.BlockMouse(MouseMessage.LeftUp, packet);
        var early = new MouseData { Point = new(2, 4), Flags = 1 };
        return Denied(early)
            && input.RejectedClickOnly
            && Denied(early with { Point = new(40, 30) })
            && !input.RejectedClickOnly;
    }

    private static bool TestDeniedKeyAfterRelease()
    {
        var input = TestDragInProgress(out var packet);
        var key = new KeyData { Key = 0x42, Flags = 0x10 };
        return input.BlockKey(key)
            && !input.BlockMouse(MouseMessage.LeftUp, packet)
            && input.BlockKey(key with { Flags = 0x90 })
            && !input.ownership.WaitingForRejectedRelease;
    }

    private static bool TestFinalRelease()
    {
        var input = TestDragInProgress(out var packet);
        return !input.BlockMouse(MouseMessage.LeftUp, packet)
            && input.Complete
            && !input.BlockMouse(MouseMessage.Move, packet)
            && !input.BlockMouse(MouseMessage.Move, packet)
            && input.Interruption == "unexpected-pointer-motion";
    }

    private static bool TestRejectedPair(bool key)
    {
        var gesture = FixtureGesture.ClickOther(new(5, 6), 0);
        var input = new FixtureInput(0, gesture);
        var packet = new MouseData { Point = new(2, 4), Flags = 1 };
        if (!input.BlockMouse(MouseMessage.LeftDown, packet) || input.RejectedClickOnly)
            return false;
        if (!input.BlockMouse(MouseMessage.LeftUp, packet) || !input.RejectedClickOnly)
            return false;
        bool blocked = key
            ? input.BlockKey(new KeyData { Key = 0x10 })
            : input.BlockMouse(MouseMessage.Move, packet with { Flags = 0 });
        return !blocked && !input.RejectedClickOnly;
    }

    private static bool TestDragStop()
    {
        var gesture = new FixtureGesture("", [0x201, 0x202], new(2, 4), drag: true);
        var input = new FixtureInput(0, gesture);
        var motion = new MouseData { Point = new(3, 5), Flags = 1 };
        input.StopNewPresses();
        return input.BlockMouse(MouseMessage.Move, motion)
            && !input.BlockMouse(MouseMessage.Move, motion with { Flags = 0 });
    }

    private static bool TestWrongPointer()
    {
        var gesture = FixtureGesture.ClickOther(new(10, 10), 0);
        var input = new FixtureInput(0, gesture);
        var packet = new MouseData { Point = new(20, 10), Flags = 1 };
        return input.BlockMouse(MouseMessage.LeftDown, packet)
            && input.MouseCount == 0
            && input.Interruption == "fixture-pointer-position-mismatch"
            && input.BlockMouse(MouseMessage.LeftUp, packet)
            && !input.BlockMouse(MouseMessage.LeftUp, packet)
            && TestUnrelatedRelease(gesture, packet);
    }

    private static bool TestUnrelatedRelease(FixtureGesture gesture, MouseData down)
    {
        bool Allowed(MouseData up)
        {
            var input = new FixtureInput(0, gesture);
            return input.BlockMouse(MouseMessage.LeftDown, down)
                && !input.BlockMouse(MouseMessage.LeftUp, up);
        }
        MouseData[] unrelated =
        [
            down with
            {
                Flags = 0,
            },
            down with
            {
                Extra = 1,
            },
            down with
            {
                Point = new(31, 10),
            },
            down with
            {
                Time = 500,
            },
        ];
        return unrelated.All(Allowed);
    }
}
