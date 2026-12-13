using System.Windows.Forms;
using static E2EWin32;
using Point = E2EWin32.Point;

internal enum MouseMessage
{
    Move = 0x200,
    LeftDown = 0x201,
    LeftUp = 0x202,
    RightUp = 0x205,
}

internal sealed class FixtureInput(nint target, FixtureGesture gesture)
{
    private int observed;
    private int stoppingIndex;
    private bool injecting = true;
    private bool stopping;
    private bool leftPressed,
        physicalButton;
    private bool mouse => gesture.Start is not null;
    internal int MouseCount => mouse ? observed : 0;
    internal int KeyCount => mouse ? 0 : observed;
    internal bool Complete => observed == gesture.Events.Length;
    internal string? Interruption { get; private set; }

    internal void StopNewPresses()
    {
        if (stopping)
            return;
        stopping = true;
        stoppingIndex = observed;
    }

    internal void Stop() => injecting = false;

    internal bool BlockMouse(MouseMessage message, MouseData input)
    {
        if (message == MouseMessage.Move)
            return ObserveMotion(input);
        if (!input.UnmarkedInjection)
            return ObserveOtherMouse(input);
        return ObserveButton(message, input.Point);
    }

    private bool ObserveButton(MouseMessage message, Point position)
    {
        if (message == MouseMessage.LeftUp)
            leftPressed = false;
        bool release = message is MouseMessage.LeftUp or MouseMessage.RightUp;
        bool capture = MatchesButton(message, position, release);
        bool blocked = Observe(new(capture, release));
        if (blocked)
            return true;
        if (capture && message == MouseMessage.LeftDown)
            leftPressed = true;
        return false;
    }

    private bool MatchesButton(MouseMessage message, Point position, bool release) =>
        mouse && Next((int)message) && (release || PointerHitsFixture(position));

    private bool ObserveMotion(MouseData motion)
    {
        // SetCursorPos can generate an unflagged move to the requested start point.
        if (injecting && ExpectedMotion(motion))
            return false;
        Interruption ??= "unexpected-pointer-motion";
        return false;
    }

    private bool ExpectedMotion(MouseData motion) =>
        AtStart(motion.Point) || (gesture.Drag && motion.UnmarkedInjection);

    private bool ObserveOtherMouse(MouseData input)
    {
        physicalButton |= (input.Flags & 1) == 0;
        Interruption ??= "unexpected-mouse-input";
        return false;
    }

    private bool PointerHitsFixture(Point position) =>
        AtStart(position) && GetAncestor(WindowFromPhysicalPoint(position), 2) == target;

    private bool AtStart(Point position) =>
        gesture.Start is { } start
        && Math.Abs(start.X - position.X) <= 1
        && Math.Abs(start.Y - position.Y) <= 1;

    internal bool BlockKey(KeyData input)
    {
        if (!input.UnmarkedInjection)
        {
            Interruption ??= "unexpected-key-input";
            return false;
        }
        return Observe(new(!mouse && Next(input.OrderedCode), input.Released));
    }

    private bool Next(int value)
    {
        int index = stopping ? stoppingIndex : observed;
        return index < gesture.Events.Length && gesture.Events[index] == value;
    }

    private bool Observe(InputEvidence evidence)
    {
        if (ExpectedDuringStop(evidence))
        {
            stoppingIndex++;
            return !evidence.Release;
        }
        if (MatchesActiveInput(evidence))
        {
            observed++;
            return false;
        }
        Interruption ??= "unexpected-injected-input";
        return injecting && !evidence.Release;
    }

    private bool MatchesActiveInput(InputEvidence evidence) =>
        injecting && evidence.Matches && (evidence.Release || CanPress());

    private bool ExpectedDuringStop(InputEvidence evidence) =>
        stopping && injecting && evidence.Matches;

    private readonly record struct InputEvidence(bool Matches, bool Release);

    internal static bool TestCancellation()
    {
        var gesture = FixtureGesture.Keyboard(FixtureAction.Close, 0)!;
        var input = new FixtureInput(0, gesture);
        input.StopNewPresses();
        // Feed the remaining chord after canceling before the first press.
        foreach (int key in gesture.Events)
        {
            var packet = new KeyData { Key = (uint)Math.Abs(key), Flags = key > 0 ? 0x10u : 0x90u };
            if (input.BlockKey(packet) != (key > 0))
                return false;
        }
        return input.KeyCount == 0 && input.Interruption is null;
    }

    private bool CanPress() => !stopping && Interruption is null && GetForegroundWindow() == target;

    internal bool RecoverRelease()
    {
        if (InputDesktopName() != "Default")
            return false;
        if (!leftPressed || GetAsyncKeyState(1) >= 0)
            return true;
        if (physicalButton)
            return false;
        if (!ReleaseLeftButton())
            return false;
        return WaitForRelease();
    }

    private static bool WaitForRelease()
    {
        // Only on the emergency release path after the CLI has exited.
        var deadline = Environment.TickCount64 + 150;
        while (GetAsyncKeyState(1) < 0 && Environment.TickCount64 < deadline)
        {
            Application.DoEvents();
            Thread.Sleep(5);
        }
        return InputDesktopName() == "Default" && GetAsyncKeyState(1) >= 0;
    }
}
