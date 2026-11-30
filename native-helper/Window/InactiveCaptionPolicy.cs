using static NativeMethods;
using Point = NativeMethods.Point;

// One physical, explicitly hit-tested inactive caption click owns its transaction.
// Identities and input coordinates remain transient; the wire carries only confirmed results.
internal sealed partial class InactiveCaptionPolicy
{
    internal nint Target { get; private set; }
    internal uint Process { get; private set; }
    internal bool Pending => Target != 0;
    internal bool Fallback { get; private set; }
    internal Action<WindowDiagnosticReason>? Diagnostic { get; set; }

    internal static bool EligiblePress(
        bool neutral,
        SwitchWindow? foreground,
        SwitchWindow? target,
        uint process
    ) =>
        neutral
        && foreground is not null
        && target is not null
        && foreground.Handle != target.Handle
        && target.Process == process;

    private WindowState? before;
    private Point press;
    private long started;
    private uint tick;
    private int hit,
        transaction;
    private long releasedAt;
    private bool released,
        switched;
    private string? terminal;

    internal void Cancel()
    {
        Target = 0;
        Process = 0;
        before = null;
        terminal = null;
        released = switched = false;
        Fallback = false;
    }

    internal readonly record struct Press(
        CaptionPressFacts Target,
        int Button,
        Point Point,
        uint Tick
    )
    {
        internal bool Fallback => Button is 1 or 0 or -1;
    }

    internal readonly record struct PressAdmission(bool Eligible, bool Physical, bool Modifiers)
    {
        internal bool Accepted => Eligible && Physical && !Modifiers;
    }

    internal readonly record struct MouseInput(
        nint Message,
        Point Point,
        uint Flags,
        bool Modifiers
    )
    {
        internal bool Accepted => Flags == 0 && !Modifiers && Message is 0x200 or WM_LBUTTONUP;
    }

    internal readonly record struct MouseTarget(nint Window, uint Process, long At);

    internal readonly record struct StateSample(WindowState? Window, long At);

    internal readonly record struct ForegroundSample(nint Window, nint Current, uint Tick);

    internal bool Start(Press input, PressAdmission admission)
    {
        Cancel();
        if (!admission.Accepted || !CanStart(input))
            return false;
        var target = input.Target;
        Target = target.Target;
        Process = target.Before.Process;
        before = target.Before;
        press = input.Point;
        started = target.At;
        tick = input.Tick;
        transaction = target.Transaction;
        hit = input.Button;
        Fallback = input.Fallback;
        return true;
    }

    private static bool CanStart(Press input)
    {
        var target = input.Target;
        if (target.Target == 0 || target.Before.Process == 0)
            return false;
        uint show = target.Before.Show;
        if (show is not (SW_SHOWNORMAL or SW_SHOWMAXIMIZED))
            return false;
        return input.Fallback || input.Button == HTMINBUTTON || IsMaximizePress(input);
    }

    private static bool IsMaximizePress(Press input) =>
        input.Button == HTMAXBUTTON && input.Target.Before.Show == SW_SHOWNORMAL;

    internal void Mouse(MouseInput input, MouseTarget root)
    {
        if (!Pending)
            return;
        if (!input.Accepted || MovedBeforeRelease(input.Point))
        {
            Diagnostic?.Invoke(WindowDiagnosticReason.CaptionMotionOrInputRejected);
            Cancel();
            return;
        }
        if (input.Message == WM_LBUTTONUP)
            Release(root);
    }

    private bool MovedBeforeRelease(Point point) => !released && OutsidePress(point);

    private bool OutsidePress(Point point) =>
        Math.Abs((long)point.X - press.X) > 4 || Math.Abs((long)point.Y - press.Y) > 4;

    private void Release(MouseTarget root)
    {
        if (!ValidRelease(root))
        {
            Diagnostic?.Invoke(WindowDiagnosticReason.CaptionReleaseRejected);
            Cancel();
            return;
        }
        released = true;
        releasedAt = root.At;
    }

    private bool ValidRelease(MouseTarget root) =>
        !released
        && root.Window == Target
        && root.Process == Process
        && root.At - started is >= 0 and <= 500;

    internal void State(StateSample sample)
    {
        if (!Pending || sample.At - started > 500)
            return;
        if (!MatchesState(sample.Window) || sample.At - started < 0)
        {
            Diagnostic?.Invoke(WindowDiagnosticReason.CaptionStateRejected);
            Cancel();
            return;
        }
        terminal = TerminalState(sample.Window!) ?? terminal;
    }

    private bool MatchesState(WindowState? after) => after is not null && after.Process == Process;

    private string? TerminalState(WindowState after) =>
        after.Show switch
        {
            SW_SHOWMINIMIZED when hit == HTMINBUTTON || Fallback => "minimized",
            SW_SHOWMAXIMIZED when CanMaximize() => "maximized",
            _ => null,
        };

    private bool CanMaximize() => hit == HTMAXBUTTON || (Fallback && before!.Show == SW_SHOWNORMAL);

    internal void Foreground(ForegroundSample sample)
    {
        if (!Pending || sample.Window != sample.Current)
            return;
        if (unchecked((int)(sample.Tick - tick)) is < 0 or > 500)
            return;
        if (sample.Window == Target)
            switched = true;
        else if (terminal != "minimized")
            Cancel();
    }

    internal CaptionPressFacts? PressFacts =>
        Pending && before is not null ? new(Target, before, started, transaction) : null;

    internal CaptionCompletionFacts? PollFacts(StateSample sample)
    {
        if (!Pending)
            return null;
        long age = sample.At - started;
        // Existing conservative click boundary: allow event reordering, never join later input.
        if (age < 0 || age > 750)
        {
            Cancel();
            return null;
        }
        if (age < 500)
        {
            State(sample);
            return null;
        }
        var facts = CompletionFacts(sample);
        if (facts?.HasResult != true)
            Diagnostic?.Invoke(WindowDiagnosticReason.CaptionNoResult);
        Cancel();
        return facts;
    }

    private CaptionCompletionFacts? CompletionFacts(StateSample sample) =>
        sample.Window is { } after && after.Process == Process && released
            ? new(PressFacts!, after, hit, switched, terminal, releasedAt, sample.At)
            : null;
}
