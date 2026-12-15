using System.Windows.Forms;
using static E2EWin32;
using Point = E2EWin32.Point;

internal enum MouseMessage
{
    Move = 0x200,
    LeftDown = 0x201,
    LeftUp = 0x202,
    RightDown = 0x204,
    RightUp = 0x205,
}

internal sealed class FixtureInput(nint target, FixtureGesture gesture)
{
    private int observed;
    private int buttons,
        keys;
    private int stoppingIndex;
    private bool injecting = true;
    private bool stopping;
    private bool leftPressed,
        physicalButton;
    private (MouseMessage Up, Point Position, uint At)? rejected;
    private bool missingRelease;

    private bool mouse => gesture.Start is not null;
    internal bool HoldingLeft => leftPressed && !physicalButton && Interruption == null;
    internal int MouseCount => buttons;
    internal int KeyCount => keys;
    internal bool DragEndpointReached { get; private set; }
    internal string? Switcher { get; private set; }
    internal nint DismissingSwitcher { get; set; }
    internal nint AdmittedDismissal { get; private set; }
    internal bool RecoveringAlt { get; set; }
    internal (SwitchSelection Selection, long Deadline)? SelectedFixture { get; set; }
    internal uint AcceptedPressAt { get; private set; }
    private uint? downPressedAt;
    internal uint? DownRepressedAt { get; private set; }
    internal bool RepressedAfterRestore { get; private set; }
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
        // WinApp sends the down/up pair of a click in one SendInput call.
        // If we rejected its press, reject only the adjacent matching release.
        if (ConsumeRejectedRelease(message, input))
            return true;
        if (message == MouseMessage.Move)
            return ObserveMotion(input);
        if (!input.UnmarkedInjection)
            return ObserveOtherMouse(input);
        if (!injecting)
            Interruption ??= "idle-injected-button";
        return ObserveButton(message, input);
    }

    private bool ConsumeRejectedRelease(MouseMessage message, MouseData input)
    {
        if (rejected is not { } click)
            return false;
        rejected = null;
        bool matches =
            message == click.Up
            && input.UnmarkedInjection
            && input.Point == click.Position
            && unchecked(input.Time - click.At) <= 150;
        missingRelease |= !matches;
        return matches;
    }

    private bool ObserveButton(MouseMessage message, MouseData input)
    {
        if (message == MouseMessage.LeftUp)
            leftPressed = false;
        bool release = message is MouseMessage.LeftUp or MouseMessage.RightUp;
        string? problem = ButtonProblem(message, input.Point, release);
        bool capture = problem is null;
        int before = observed;
        bool expected = Next((int)message);
        bool blocked = Observe(new(capture, release), problem);
        if (observed > before)
            buttons++;
        if (blocked)
        {
            if (expected && !physicalButton)
                RejectClick(message, input);
            return true;
        }
        if (capture && message == MouseMessage.LeftDown)
            RecordPress(input);
        return false;
    }

    private void RecordPress(MouseData input)
    {
        leftPressed = true;
        AcceptedPressAt = input.Time;
    }

    private void RejectClick(MouseMessage message, MouseData input)
    {
        if (gesture.Drag || leftPressed)
            return;
        if (!mouse)
            return;
        rejected = message switch
        {
            MouseMessage.LeftDown => (MouseMessage.LeftUp, input.Point, input.Time),
            MouseMessage.RightDown => (MouseMessage.RightUp, input.Point, input.Time),
            _ => null,
        };
    }

    private string? ButtonProblem(MouseMessage message, Point position, bool release)
    {
        if (!mouse || !Next((int)message))
            return "fixture-mouse-sequence-mismatch";
        return release ? null : PointerProblem(position);
    }

    private bool ObserveMotion(MouseData motion)
    {
        // SetCursorPos can generate an unflagged move to the requested start point.
        if (injecting && ExpectedMotion(motion))
        {
            if (leftPressed)
                ObserveDrag(motion.Point);
            return false;
        }
        Interruption ??= "unexpected-pointer-motion";
        return false;
    }

    private void ObserveDrag(Point point)
    {
        if (gesture.Destination is { } end && Near(point, end))
            DragEndpointReached = true;
    }

    private bool ExpectedMotion(MouseData motion) =>
        AtStart(motion.Point) || (gesture.Drag && motion.UnmarkedInjection);

    private bool ObserveOtherMouse(MouseData input)
    {
        physicalButton |= (input.Flags & 1) == 0;
        Interruption ??= "unexpected-mouse-input";
        return false;
    }

    private string? PointerProblem(Point position)
    {
        if (!AtStart(position))
            return "fixture-pointer-position-mismatch";
        if (GetAncestor(WindowFromPhysicalPoint(position), 2) != PointerWindow)
            return "fixture-pointer-recipient-changed";
        if (
            gesture.Button is { } button
            && !CaptionSurface.CaptionButtonMatches(PointerWindow, position, button)
        )
            return "fixture-caption-button-changed";
        if (gesture.Browser?.Matches(position) == false)
            return "browser-hit-changed";
        return gesture.TaskbarPoint?.Problem(PointerWindow, position);
    }

    private nint PointerWindow => gesture.PointerWindow == 0 ? target : gesture.PointerWindow;

    private bool AtStart(Point position) => gesture.Start is { } start && Near(start, position);

    private static bool Near(Point start, Point position) =>
        Math.Abs(start.X - position.X) <= 1 && Math.Abs(start.Y - position.Y) <= 1;

    internal bool BlockKey(KeyData input)
    {
        missingRelease |= rejected.HasValue;
        rejected = null;
        if (!input.UnmarkedInjection)
        {
            Interruption ??= "unexpected-key-input";
            return false;
        }
        if (!injecting)
            Interruption ??= "idle-injected-key";
        return BlockInjectedKey(input, input.OrderedCode);
    }

    private bool BlockInjectedKey(KeyData input, int key)
    {
        if (DismissingSwitcher != 0 && Math.Abs(key) == 0x1b)
            return BlockDismissal(key);
        if (key == -0x12 && AltReleaseProblem() is { } problem)
        {
            Interruption ??= problem;
            return true;
        }
        return ObserveKey(input, key);
    }

    private bool StartsTaskbarChord(int key) =>
        key is (0x5b or >= 0x30 and <= 0x39) && Next(key) && CanPress();

    private bool ObserveKey(KeyData input, int key)
    {
        int before = observed;
        string? numberProblem = StartsTaskbarChord(key)
            ? gesture.TaskbarPoint?.CheckNumber()
            : null;
        bool blocked = Observe(
            new(numberProblem == null && Next(key), input.Released),
            numberProblem
        );
        if (observed > before)
            RecordKey(key, input.Time);
        return blocked;
    }

    private void RecordKey(int key, uint tick)
    {
        keys++;
        if (key == 0x28)
            ObserveDown(tick);
    }

    private void ObserveDown(uint tick)
    {
        if (downPressedAt is { } first && unchecked(tick - first) is > 0 and <= 1000)
        {
            DownRepressedAt = tick;
            RepressedAfterRestore =
                GetForegroundWindow() == target && !IsIconic(target) && !IsZoomed(target);
        }
        downPressedAt = tick;
    }

    private bool BlockDismissal(int key)
    {
        if (key < 0)
            return false;
        if (GetForegroundWindow() != DismissingSwitcher)
            return true;
        AdmittedDismissal = DismissingSwitcher;
        return false;
    }

    private string? AltReleaseProblem()
    {
        if (RecoveringAlt)
            return ShellSwitcher(GetForegroundWindow()) is null
                ? null
                : "switch-recovery-surface-open";
        return
            gesture.SwitchSelection is not null
            && (Interruption is not null || !Next(-0x12) || !HasCurrentSelection())
            ? "switch-selection-proof-expired"
            : null;
    }

    private bool HasCurrentSelection() =>
        SelectedFixture is { } proof && proof.Selection.IsCurrent(proof.Deadline);

    private bool Next(int value)
    {
        int index = stopping ? stoppingIndex : observed;
        return index < gesture.Events.Length && gesture.Events[index] == value;
    }

    private bool Observe(InputEvidence evidence, string? problem = null)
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
        Interruption ??= problem ?? InputProblem(evidence);
        return injecting && !evidence.Release;
    }

    private string InputProblem(InputEvidence evidence) =>
        injecting && evidence.Matches && !evidence.Release
            ? "fixture-foreground-changed-before-press"
            : "unexpected-injected-input";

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
        return input.KeyCount == 0 && input.Interruption is null && TestWrongPointer();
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

    private bool CanPress() => !stopping && Interruption is null && SafeForeground();

    private bool SafeForeground()
    {
        nint window = GetForegroundWindow();
        if (window == target)
            return true;
        if (!gesture.Switcher)
            return false;
        Switcher = E2EWin32.ShellSwitcher(window);
        return Switcher is not null;
    }

    internal bool RecoverRelease()
    {
        if (InputDesktopName() != "Default")
            return false;
        // Killing the CLI does not flush the low-level hook queue. Let an
        // already submitted up reach this hook before we remove it.
        if (rejected.HasValue && !WaitForRelease(() => !rejected.HasValue))
            return false;
        return ReleaseOwnedButton() && !missingRelease;
    }

    private bool ReleaseOwnedButton()
    {
        if (!leftPressed || GetAsyncKeyState(1) >= 0)
            return true;
        if (physicalButton)
            return false;
        if (!ReleaseLeftButton())
            return false;
        return WaitForRelease(() => GetAsyncKeyState(1) >= 0);
    }

    private static bool WaitForRelease(Func<bool> released)
    {
        // Only after the CLI has exited, with new presses already blocked.
        var deadline = Environment.TickCount64 + 150;
        while (!released() && Environment.TickCount64 < deadline)
        {
            Application.DoEvents();
            Thread.Sleep(5);
        }
        return InputDesktopName() == "Default" && released();
    }
}
