using System.Windows.Forms;
using static E2EWin32;
using Point = E2EWin32.Point;

internal sealed class FixtureInput(nint target, FixtureGesture gesture)
{
    private int observed;
    private bool injecting = true;
    private bool stopping;
    private bool leftPressed,
        physicalButton;
    private bool mouse => gesture.Start is not null;
    internal int MouseCount => mouse ? observed : 0;
    internal int KeyCount => mouse ? 0 : observed;
    internal bool Complete => observed == gesture.Events.Length;
    internal string? Interruption { get; private set; }

    internal void StopNewPresses() => stopping = true;

    internal void Stop() => injecting = false;

    internal bool BlockMouse(int message, MouseData input)
    {
        var unmarked = IsUnmarked(input.Extra, input.Flags & 3, 1);
        if (message == 0x200)
            return ObserveMotion(input.Point, unmarked);
        if (!unmarked)
            return ObserveOtherMouse(input);
        return ObserveButton(message, input.Point);
    }

    private bool ObserveButton(int message, Point position)
    {
        if (message == 0x202)
            leftPressed = false;
        bool release = message is 0x202 or 0x205;
        bool capture = MatchesButton(message, position, release);
        bool blocked = Observe(capture, release);
        if (blocked)
            return true;
        if (capture && message == 0x201)
            leftPressed = true;
        return false;
    }

    private bool MatchesButton(int message, Point position, bool release) =>
        mouse && Next(message) && (release || PointerHitsFixture(position));

    private bool ObserveMotion(Point points, bool unmarked)
    {
        // SetCursorPos can generate an unflagged move to the requested start point.
        if (injecting && ExpectedMotion(points, unmarked))
            return false;
        Interruption ??= "unexpected-pointer-motion";
        return false;
    }

    private bool ExpectedMotion(Point position, bool unmarked) =>
        AtStart(position) || (gesture.Drag && unmarked);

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
        if (!IsUnmarked(input.Extra, input.Flags & 0x12, 0x10))
        {
            Interruption ??= "unexpected-key-input";
            return false;
        }
        bool release = (input.Flags & 0x80) != 0;
        int key = NormalizeKey(input.Key);
        return Observe(!mouse && Next(release ? -key : key), release);
    }

    private static int NormalizeKey(uint key) =>
        key switch
        {
            0xA4 or 0xA5 => 0x12,
            0xA0 or 0xA1 => 0x10,
            _ => (int)key,
        };

    private static bool IsUnmarked(nuint extra, uint flags, uint injected) =>
        extra == 0 && flags == injected;

    private bool Next(int value) => !Complete && gesture.Events[observed] == value;

    private bool Observe(bool matches, bool release)
    {
        if (MatchesActiveInput(matches, release))
        {
            observed++;
            return false;
        }
        if (stopping && injecting)
            return !release;
        Interruption ??= "unexpected-injected-input";
        return injecting && !release;
    }

    private bool MatchesActiveInput(bool matches, bool release) =>
        injecting && matches && (release || CanPress());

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
