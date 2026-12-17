// HWND/PID identities are transient and never serialized. Null means an unverified target.
internal sealed record SwitchWindow(nint Handle, uint Process, bool KeyEligible = true);

internal sealed record SwitchCompletion(
    string Origin,
    SwitchWindow Target,
    long InputAgeMs,
    long SettleMs
);

namespace ShortcutExpert.Detection
{
    internal readonly record struct MouseDragThreshold(int X, int Y)
    {
        internal bool Exceeded(NativeMethods.Point start, NativeMethods.Point current) =>
            Math.Abs((long)current.X - start.X) > X || Math.Abs((long)current.Y - start.Y) > Y;
    }

    internal readonly record struct SwitchShellWindow(
        string Class,
        uint Process,
        uint ShellProcess,
        bool? Visible = null
    )
    {
        private bool ShellOwned => Process != 0 && Process == ShellProcess;
        internal bool IsStaging => ShellOwned && Class == "ForegroundStaging";
        internal bool IsVisibleSwitcher => Visible == true && IsSwitcher;
        internal bool IsHiddenSwitcher => Visible == false && IsSwitcher;
        private bool IsSwitcher =>
            ShellOwned && Class is "XamlExplorerHostIslandWindow" or "MultitaskingViewFrame";
    }
}

internal sealed class WindowSwitchPolicy
{
    internal const int MouseDeadlineMs = 1500;
    internal Action<WindowDiagnosticReason>? Diagnostic { get; set; }
    private readonly HashSet<uint> held = new();
    private bool ready,
        key,
        released,
        tab;
    private SwitchWindow? before,
        target,
        confirmed;

    private SwitchPollEvent? gap;
    private long started,
        releasedAt;
    private readonly HashSet<nint> switcherWindows = new();
    internal bool Pending => before is not null;
    internal bool CanStartMouse => ready && !Pending && held.Count == 0;
    internal SwitchWindow? InputWindow => key ? before : target;
    internal bool KeyboardInput => key;
    internal long StartedAt => started;
    internal long? ReleasedAt => released ? releasedAt : null;

    internal static bool AllowsStyle(
        long? style,
        long? extended,
        bool? cloaked,
        bool requireCaption = true
    ) =>
        style is { } s
        && extended is { } e
        && cloaked == false
        && (s & 0x40000000) == 0
        && (!requireCaption || (s & 0x00c00000) == 0x00c00000)
        && (e & (0x80 | 0x08000000)) == 0;

    internal static bool KeysReleased(IEnumerable<int> definedKeys, Func<int, bool> released) =>
        definedKeys.All(released);

    private bool AltHeld => key && !released && held.Any(Alt);

    internal void Neutral(SwitchNeutralEvent input)
    {
        // The low-level hook runs before GetAsyncKeyState reflects the press.
        // Only defer this sample during the first timer period of a live Alt.
        if (AltHeld && input.At - started is >= 0 and < 50)
            return;
        if (input.Neutral)
        {
            ready = true;
            held.Clear();
        }
    }

    internal void Cancel()
    {
        if (Pending)
            Diagnostic?.Invoke(WindowDiagnosticReason.W01Cancelled);
        gap = null;
        before = target = confirmed = null;
        key = released = tab = false;
        ready = false;
        switcherWindows.Clear();
    }

    internal static bool ShellHostUnchanged(uint captured, uint current) =>
        captured != 0 && captured == current;

    private static bool Alt(uint k) => k is 0x12 or 0xa4 or 0xa5;

    internal void Key(SwitchKeyEvent input)
    {
        bool altDown = Alt(input.Key) && input.Down;
        if (altDown)
            ReportAltDown(input.Foreground);
        bool repeat = UpdateHeldKeys(input);
        if (input.Injected || !ready)
        {
            Cancel();
            return;
        }
        bool freshAlt = altDown && !repeat;
        if (freshAlt && CanBeginKey(input.Foreground))
        {
            BeginKey(input);
            return;
        }
        ContinueKey(input);
    }

    private bool UpdateHeldKeys(SwitchKeyEvent input)
    {
        if (input.Down)
            return !held.Add(input.Key);
        held.Remove(input.Key);
        return false;
    }

    private void ReportAltDown(SwitchWindow? foreground)
    {
        Diagnostic?.Invoke(WindowDiagnosticReason.W01AltDown);
        if (!ready)
            Diagnostic?.Invoke(WindowDiagnosticReason.W01NotReady);
        if (foreground is null)
            Diagnostic?.Invoke(WindowDiagnosticReason.W01StartTargetMissing);
    }

    private bool CanBeginKey(SwitchWindow? foreground) =>
        !Pending && held.Count == 1 && foreground is not null;

    private void BeginKey(SwitchKeyEvent input)
    {
        var foreground = input.Foreground!;
        if (!foreground.KeyEligible)
        {
            Diagnostic?.Invoke(WindowDiagnosticReason.W01StartIneligible);
            Cancel();
            return;
        }
        before = foreground;
        started = input.At;
        key = true;
        Diagnostic?.Invoke(WindowDiagnosticReason.W01Started);
    }

    private void ContinueKey(SwitchKeyEvent input)
    {
        if (!Pending)
        {
            if (input.Down)
                Cancel();
            return;
        }
        if (!key || input.At - started is < 0 or > 15000)
        {
            Cancel();
            return;
        }
        if (input.Key == 0x09)
        {
            ContinueTab(input);
            return;
        }
        if (Alt(input.Key) && CanReleaseAlt(input))
        {
            ReleaseAlt(input);
            return;
        }
        CancelOtherKey(input);
    }

    private bool Selecting => AltHeld && tab;

    private void CancelOtherKey(SwitchKeyEvent input)
    {
        if (input is { Down: true, Key: 0x1b } && Selecting)
            Diagnostic?.Invoke(WindowDiagnosticReason.W01EscapeCancelled);
        // Escape, extra modifiers, mixed input and Alt re-press cannot revive a transaction.
        Cancel();
    }

    private void ContinueTab(SwitchKeyEvent input)
    {
        // Another hook may have suppressed the Alt press. The context bit on
        // each Tab-down is independent of the held-key and neutral samples.
        if (!input.Down && released)
            return;
        if (!AltHeld || input is { Down: true, AltContext: false })
        {
            Cancel();
            return;
        }
        if (!input.Down)
            return;
        tab = true;
        Diagnostic?.Invoke(WindowDiagnosticReason.W01TabDown);
    }

    private bool CanReleaseAlt(SwitchKeyEvent input) =>
        // Once Alt is up a later Shell event cannot corroborate a missing foreground.
        !input.Down && !held.Any(Alt) && tab && !released && gap is null;

    private void ReleaseAlt(SwitchKeyEvent input)
    {
        Diagnostic?.Invoke(WindowDiagnosticReason.W01Released);
        released = true;
        releasedAt = input.At;
        if (confirmed != input.Foreground)
            confirmed = null;
        target = confirmed;
    }

    internal void Mouse(SwitchMouseEvent input)
    {
        if (input.Message == 0x200 && !input.Injected)
            return;
        if (!AcceptMouseInput(input))
        {
            Cancel();
            return;
        }
        if (input.Message == 0x201)
            BeginMouse(input);
        else
            ReleaseMouse(input);
    }

    private bool AcceptMouseInput(SwitchMouseEvent input) =>
        !input.Injected && !input.Modified && CanHandleMouseMessage(input);

    private bool CanHandleMouseMessage(SwitchMouseEvent input) =>
        ready && input.Message is 0x201 or 0x202;

    private void BeginMouse(SwitchMouseEvent input)
    {
        var foreground = input.Foreground;
        var hit = input.Hit;
        if (Pending || foreground is null)
        {
            Cancel();
            return;
        }
        if (hit is null || hit.Handle == foreground.Handle)
        {
            Cancel();
            return;
        }
        before = foreground;
        target = hit;
        started = input.At;
        key = false;
        released = false;
    }

    private void ReleaseMouse(SwitchMouseEvent input)
    {
        bool matchingClick = Pending && !key && input.Hit == target;
        if (!matchingClick || input.At - started is < 0 or > MouseDeadlineMs)
        {
            Cancel();
            return;
        }
        released = true;
        releasedAt = input.At;
    }

    internal void Foreground(SwitchForegroundEvent input, long eventAt)
    {
        if (!Pending)
            return;
        if (!MatchesForeground(input, eventAt))
        {
            Diagnostic?.Invoke(WindowDiagnosticReason.W01ForegroundIgnored);
            return;
        }
        if (!ResolveGap(input))
        {
            Cancel();
            return;
        }
        Diagnostic?.Invoke(
            input.Current is null
                ? WindowDiagnosticReason.W01ForegroundUnknown
                : WindowDiagnosticReason.W01ForegroundConfirmed
        );
        if (TryHandleShellForeground(input))
            return;
        ConfirmForeground(input.Current);
    }

    private bool MatchesForeground(SwitchForegroundEvent input, long eventAt) =>
        input.Target == input.CurrentWindow && eventAt >= started && eventAt <= input.At;

    private bool IsKeyboardSwitcher => key && tab;

    internal bool AllowsHandoff(SwitchWindow source, bool knownShell) =>
        knownShell && IsSwitchSource(source);

    private bool IsSwitchSource(SwitchWindow source) =>
        Selecting && source == before && confirmed is null;

    private bool TryHandleShellForeground(SwitchForegroundEvent input)
    {
        if (!IsKeyboardSwitcher || input.Current is not null)
            return false;
        // Shell can create a different focus-staging HWND for handoff. It is never a result.
        if (input.KnownStaging)
        {
            Diagnostic?.Invoke(WindowDiagnosticReason.W01KnownStaging);
            confirmed = null;
            return true;
        }
        return input.KnownSwitcher && HandleSwitcher(input);
    }

    private bool HandleSwitcher(SwitchForegroundEvent input)
    {
        Diagnostic?.Invoke(WindowDiagnosticReason.W01KnownSwitcher);
        if (released)
        {
            if (!switcherWindows.Contains(input.CurrentWindow))
                return false;
        }
        else if (!RememberSwitcher(input))
            return true;
        confirmed = null;
        return true;
    }

    private bool RememberSwitcher(SwitchForegroundEvent input)
    {
        if (!switcherWindows.Contains(input.CurrentWindow) && switcherWindows.Count == 4)
        {
            Cancel();
            return false;
        }
        switcherWindows.Add(input.CurrentWindow);
        return true;
    }

    private void ConfirmForeground(SwitchWindow? current)
    {
        if (!ValidForegroundTarget(current))
        {
            Cancel();
            return;
        }
        if (key && released)
            target ??= current;
        confirmed = current;
    }

    private bool ValidForegroundTarget(SwitchWindow? current)
    {
        if (!key)
            return current == target;
        if (current is null)
            return false;
        return !released || target is null || current == target;
    }

    internal void NativeForeground(SwitchForegroundEvent input)
    {
        // Compare native message stamps directly, including DWORD wrap. Never subtract their
        // coarse tick lag from a high-resolution Stopwatch timestamp to infer input ordering.
        if (unchecked((int)(input.EventTick - input.InputTick)) < 0)
        {
            if (Pending)
                Diagnostic?.Invoke(WindowDiagnosticReason.W01NativeEventOld);
            return;
        }
        Foreground(input, input.At);
    }

    private bool CanStartGap(SwitchWindow source, SwitchPollEvent input) =>
        gap == null && IsSwitchSource(source) && input.Current == null;

    private bool ObserveGap(SwitchPollEvent input)
    {
        if (input.LostSource is { } source)
        {
            if (!CanStartGap(source, input))
                Cancel();
            else
                gap = input;
            return true;
        }
        if (gap is not { } gapStart)
            return false;
        if (input.Current != null || !gapStart.PromptlyFollowedBy(input))
            Cancel();
        return true;
    }

    private bool ResolveGap(SwitchForegroundEvent input)
    {
        if (gap is not { } gapStart)
            return true;
        gap = null;
        return gapStart.PromptlyFollowedBy(input)
            && input.Current == null
            && (input.KnownStaging || input.KnownSwitcher);
    }

    private readonly record struct SwitchTiming(long Age, long Settle);

    internal SwitchCompletion? Poll(SwitchPollEvent input)
    {
        var current = input.Current;
        long at = input.At;
        if (!Pending)
            return null;
        var timing = new SwitchTiming(at - started, at - releasedAt);
        if (Expired(timing))
        {
            Expire();
            return null;
        }
        if (ObserveGap(input) || !ReadyToComplete(timing))
            return null;
        SwitchCompletion? result = Complete(current, timing);
        ReportCompletion(current, result);
        Cancel();
        return result;
    }

    private bool ReadyToComplete(SwitchTiming timing) =>
        released && timing.Settle >= (key ? 300 : 50) && confirmed is not null;

    private void ReportCompletion(SwitchWindow? current, SwitchCompletion? result)
    {
        Diagnostic?.Invoke(
            result is not null ? WindowDiagnosticReason.W01Completed
            : current == before ? WindowDiagnosticReason.W01FinalSame
            : WindowDiagnosticReason.W01FinalChanged
        );
    }

    private bool Expired(SwitchTiming timing)
    {
        if (!WithinAge(timing))
            return true;
        return released && !WithinSettle(timing);
    }

    private bool WithinAge(SwitchTiming timing) =>
        timing.Age >= 0 && timing.Age <= (key ? 15000 : MouseDeadlineMs);

    private bool WithinSettle(SwitchTiming timing) =>
        timing.Settle >= 0 && timing.Settle <= (key ? 2000 : 1500);

    private void Expire()
    {
        Diagnostic?.Invoke(WindowDiagnosticReason.W01Expired);
        if (confirmed is null)
            Diagnostic?.Invoke(WindowDiagnosticReason.W01FinalUnconfirmed);
        Cancel();
    }

    private SwitchCompletion? Complete(SwitchWindow? current, SwitchTiming timing)
    {
        if (current is null || current == before)
            return null;
        if (current.Handle == before!.Handle || current != confirmed)
            return null;
        if (current != target || !EligibleResult(current))
            return null;
        return new(key ? "key" : "mouse", current, timing.Age, timing.Settle);
    }

    private bool EligibleResult(SwitchWindow current) => !key || current.KeyEligible;
}
