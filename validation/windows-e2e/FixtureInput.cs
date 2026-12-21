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
    Wheel = 0x20A,
}

internal sealed partial class FixtureInput(nint target, FixtureGesture gesture)
{
    private int observed;
    private int buttons,
        keys;
    private int stoppingIndex;
    private bool injecting = true;
    private bool stopping;
    private readonly FixtureButtons pressed = new();
    private (MouseMessage Up, Point Position, uint At)? rejected;
    private bool missingRelease;
    private bool rejectedPair,
        laterInput;
    internal bool RejectedClickOnly => rejectedPair && !laterInput;
    private readonly FixtureKeys ownership = new();
    internal bool OwnsAlt => ownership.AltHeld;

    private bool mouse => gesture.Start is not null;
    private bool OwnsLeft => pressed.OwnsLeft;
    internal bool HoldingLeft => OwnsLeft && Interruption == null;
    internal int MouseCount => buttons;
    internal int KeyCount => keys;
    internal int TabCount { get; private set; }
    internal bool DragEndpointReached { get; private set; }
    internal string? Switcher { get; private set; }
    internal nint DismissingSwitcher { get; set; }
    internal nint AdmittedDismissal { get; private set; }
    internal bool RecoveringAlt { get; set; }
    private (SwitchSelection Selection, long Deadline)? selectedFixture;

    internal void ConfirmSwitchSelection(SwitchSelection selection, long deadline)
    {
        selectedFixture = (selection, deadline);
        Switcher = ShellSwitcher(selection.Window);
    }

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
        laterInput |= rejectedPair;
        gesture.StartRecovery?.Revoke();
        if (pressed.IsRecovery(message, input))
            return pressed.BlockRecovery(message);
        // WinApp sends the down/up pair of a click in one SendInput call.
        // If we rejected its press, reject only the adjacent matching release.
        if (ConsumeRejectedRelease(message, input))
            return true;
        if (message == MouseMessage.Move)
            return ObserveMotion(input);
        if (!input.UnmarkedInjection)
            return ObserveOtherMouse(message);
        if (message == MouseMessage.Wheel && gesture.WheelDelta is { } delta)
            return ObserveWheel(input, delta);
        if (!injecting)
            Interruption ??= "idle-injected-button";
        return ObserveButton(message, input);
    }

    private bool ObserveWheel(MouseData input, int expected)
    {
        bool matches =
            Next((int)MouseMessage.Wheel) && unchecked((short)(input.Data >> 16)) == expected;
        string? location = matches ? PointerProblem(input.Point) : "fixture-wheel-packet-mismatch";
        return Observe(new(location is null, false), location);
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
        // Keep guarding late presses until the CLI stops. Even a second
        // rejected pair cannot make the first one isolated again.
        rejectedPair |= matches && gesture.Events.Length == 2;
        return matches;
    }

    private bool ObserveButton(MouseMessage message, MouseData input)
    {
        if (pressed.BlockRelease(message))
            return true;
        bool release = message is MouseMessage.LeftUp or MouseMessage.RightUp;
        string? problem = ButtonProblem(message, input.Point, release);
        bool capture = problem is null;
        int before = observed;
        bool dragStart = gesture.Drag && message == MouseMessage.LeftDown && Next((int)message);
        bool blocked = Observe(new(capture, release), problem);
        if (observed > before)
        {
            buttons++;
            if (!release)
                RecordPress(message, input);
        }
        if (blocked)
            RejectClick(message, input, dragStart);
        return blocked;
    }

    private void RecordPress(MouseMessage message, MouseData input)
    {
        pressed.Press(message);
        AcceptedPressAt = input.Time;
    }

    private void RejectClick(MouseMessage message, MouseData input, bool dragStart)
    {
        // Only the planned drag separates its down/up across movement.
        // Pair every other refused click, including a different button
        // during a drag, without changing ownership of the held button.
        if (dragStart && pressed.Empty)
        {
            pressed.DenyDrag();
            return;
        }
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

    // The sender can still be alive during hook verification. Its final
    // release ends motion filtering, not key/button ownership or rejection.
    private int Position => stopping ? stoppingIndex : observed;
    private bool SendingMotion => injecting && Position < gesture.Events.Length;

    private bool ObserveMotion(MouseData motion)
    {
        if (gesture.Drag && BlockDragMotion(motion))
            return true;
        // SetCursorPos can generate an unflagged move to the requested start point.
        if (SendingMotion && ExpectedMotion(motion))
        {
            if (OwnsLeft)
                ObserveDrag(motion.Point);
            return false;
        }
        return RejectUnexpectedMotion(motion);
    }

    private bool RejectUnexpectedMotion(MouseData motion)
    {
        Interruption ??= "unexpected-pointer-motion";
        return SendingMotion && motion.UnmarkedInjection && gesture.MultiStageDrag != null;
    }

    private bool BlockDragMotion(MouseData motion) =>
        motion.UnmarkedInjection && SendingMotion && (stopping || Interruption != null);

    private void ObserveDrag(Point point)
    {
        if (gesture.Destination is { } end && Near(point, end))
            DragEndpointReached = true;
    }

    private bool ExpectedMotion(MouseData motion) =>
        gesture.MultiStageDrag is { } sequence
            ? sequence.Consume(motion, OwnsLeft)
            : AtStart(motion.Point) || (gesture.Drag && motion.UnmarkedInjection);

    private bool ObserveOtherMouse(MouseMessage message)
    {
        pressed.External(message);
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
        if (gesture.ShellTaskbarSlot?.CheckNumber() is { } slotProblem)
            return slotProblem;
        if (gesture.SearchPointCurrent is { } search)
        {
            if (gesture.Start != position)
                return "search-result-position-changed";
            if (!search())
                return "search-result-hit-changed";
        }
        return gesture.TaskbarPoint?.Problem(PointerWindow, position);
    }

    private nint PointerWindow => gesture.PointerWindow == 0 ? target : gesture.PointerWindow;

    private bool AtStart(Point position) => gesture.Start is { } start && Near(start, position);

    internal static bool Near(Point start, Point position) =>
        Math.Abs(start.X - position.X) <= 1 && Math.Abs(start.Y - position.Y) <= 1;

    internal bool BlockKey(KeyData input)
    {
        laterInput |= rejectedPair;
        if (gesture.StartRecovery?.FilterDismissal(input) is { } denied)
            return ownership.Block(input, denied);
        bool blocked = FilterKey(input);
        gesture.StartRecovery?.Observe(input, blocked);
        return blocked;
    }

    private bool FilterKey(KeyData input)
    {
        missingRelease |= rejected.HasValue;
        rejected = null;
        if (ownership.IsRecovery(input))
            return BlockRecovery(input);
        if (!input.UnmarkedInjection)
        {
            ownership.External(input);
            Interruption ??= "unexpected-key-input";
            return false;
        }
        if (!injecting)
        {
            Interruption ??= "idle-injected-key";
            return false;
        }
        return ownership.Block(input, BlockInjectedKey(input, input.OrderedCode));
    }

    private bool BlockRecovery(KeyData input)
    {
        if (input.SideKey == 0xA4 && !AltRecoverySafe())
            return true;
        return ownership.BlockRecovery(input);
    }

    private SwitchAbsence absence;
    private bool sourceRequired;

    private bool AtSource(nint foreground) =>
        gesture.Switcher && SwitchAbsence.AtSource(foreground, target);

    internal bool RecoverOnSource()
    {
        nint foreground = GetForegroundWindow();
        bool source =
            AtSource(foreground)
            && SwitchSelection.NoSwitcher(foreground, ShellSwitcher(foreground));
        if (!absence.Confirmed(source, LastInputTick(), Environment.TickCount64))
            return false;
        sourceRequired = RecoveringAlt = true;
        return true;
    }

    private bool AltRecoverySafe()
    {
        nint foreground = GetForegroundWindow();
        if (sourceRequired && !AtSource(foreground))
            return false;
        return RecoveringAlt && SwitchSelection.NoSwitcher(foreground, ShellSwitcher(foreground));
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
        if (gesture.Switcher && key == 9)
            TabCount++;
        if (gesture.CancelsSwitch && key == 0x1b)
            AdmittedDismissal = GetForegroundWindow();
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
        if (!OnlyLeftAlt() || !HasCurrentSelection(null))
            return true;
        AdmittedDismissal = DismissingSwitcher;
        return false;
    }

    private string? AltReleaseProblem()
    {
        if (RecoveringAlt)
            return AltRecoverySafe() ? null : "switch-recovery-surface-open";
        if (!gesture.Switcher)
            return null;
        if (Interruption != null || !Next(-0x12))
            return "switch-interrupted";
        return SelectionProblem();
    }

    private string? SelectionProblem()
    {
        if (gesture.CancelsSwitch)
            return GetForegroundWindow() == target ? null : "switch-cancel-unconfirmed";
        return HasCurrentSelection(true) ? null : "switch-selection-proof-expired";
    }

    private bool HasCurrentSelection(bool? highlighted)
    {
        if (selectedFixture is not { } proof || !proof.Selection.IsCurrent(proof.Deadline))
            return false;
        return highlighted == null || proof.Selection.Highlighted == highlighted;
    }

    private bool Next(int value) =>
        Position < gesture.Events.Length && gesture.Events[Position] == value;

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

    private bool CanPress() => !stopping && Interruption is null && SafeForeground();

    private bool SafeForeground()
    {
        nint window = GetForegroundWindow();
        if (gesture.Switcher && observed >= 3)
            return CanContinueSwitch(window);
        if (window != target)
            return false;
        return !gesture.Overlay || ShellSwitcher(window) == "XamlExplorerHostIslandWindow";
    }

    private bool CanContinueSwitch(nint window)
    {
        Switcher = ShellSwitcher(window);
        if (Switcher is not ("XamlExplorerHostIslandWindow" or "MultitaskingViewFrame"))
            return false;
        return OwnsAlt && HasCurrentSelection(gesture.CancelsSwitch);
    }

    internal bool RecoverRelease()
    {
        if (InputDesktopName() != "Default")
            return false;
        // Killing the CLI does not flush the low-level hook queue. Let an
        // already submitted up reach this hook before we remove it.
        bool drained = RefusalsSettled() || WaitForRelease(RefusalsSettled);
        if (InputDesktopName() != "Default")
            return false;
        return FinishRecovery(drained, ReleaseOwnedButton, RecoverKeys);
    }

    private bool RefusalsSettled() => !rejected.HasValue && !ownership.WaitingForRejectedRelease;

    private bool FinishRecovery(bool drained, Func<bool> releaseButton, Func<bool> releaseKeys)
    {
        // A missing release fails the trial. It must never strand an
        // independently owned button or modifier on the desktop.
        missingRelease |= !drained;
        bool button = releaseButton();
        bool keys = releaseKeys();
        return button && keys && !missingRelease && RefusalsSettled();
    }

    private bool RecoverKeys()
    {
        if (ownership.Empty)
            return true;
        if (OwnsAlt && !AltRecoverySafe())
            return false;
        return ownership.Release() && WaitForRelease(() => ownership.Empty);
    }

    private bool ReleaseOwnedButton() => pressed.Release() && WaitForRelease(() => pressed.Empty);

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
