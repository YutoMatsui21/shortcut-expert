internal sealed class WinAppInvocation(EventWaitHandle? scope, Observations observations)
{
    private readonly DesktopProcess child = new();
    private EventWaitHandle? overlayPermit;
    private long deadline;
    private long? exitObservedAt;
    private string? cancellation;
    private HeldKeys? heldKeys;
    private SwitchPreview? switchSelection;
    private Task<SwitchSelection>? selectionRead;
    private SwitchSelection? before;
    private Task<uint>? drag;
    private readonly CancellationTokenSource dragCancellation = new();
    private bool? childStopped;
    private StartRecovery? start;
    private nint originalSwitcher;
    private Task<SwitchSelection>? recoveryRead;

    internal bool Start(string executable, nint window, FixtureGesture gesture)
    {
        deadline = Environment.TickCount64 + (gesture.CycleToSource ? 11000 : 4000);
        if (!Prepare(window, gesture))
            return false;
        start = gesture.StartRecovery;
        scope?.Set();
        if (heldKeys != null)
            return true;
        if (gesture.ShiftClick && gesture.Start is { } point)
        {
            drag = Task.Run(() => SendShiftClick(point, window, dragCancellation.Token));
            return true;
        }
        if (gesture.WheelDelta is { } delta)
        {
            var token = dragCancellation.Token;
            drag = Task.Run(() => SendWheel(gesture, window, delta, token));
            return true;
        }
        if (gesture.MultiStageDrag is { } sequence)
        {
            drag = Task.Run(() => sequence.Send(dragCancellation.Token));
            return true;
        }
        return child.Start(executable, $"ui {gesture.Arguments} -w {window} --json", hide: true);
    }

    private static uint SendShiftClick(E2EWin32.Point point, nint window, CancellationToken token)
    {
        bool Current() =>
            !token.IsCancellationRequested && E2EWin32.GetForegroundWindow() == window;
        if (!Current() || !E2EWin32.SetCursorPos(point.X, point.Y))
            return 1;
        if (!Current() || E2EWin32.SendKeySequence([0x10]) != 1)
            return 1;
        try
        {
            if (!Current())
                return 1;
            if (!E2EWin32.GetCursorPos(out var cursor) || cursor != point)
                return 1;
            if (!E2EWin32.SendPointer(null, 2))
                return 1;
            return E2EWin32.SendPointer(null, 4) ? 0u : 1u;
        }
        finally
        {
            E2EWin32.SendKeySequence([-0x10]);
        }
    }

    private static uint SendWheel(
        FixtureGesture gesture,
        nint window,
        int delta,
        CancellationToken token
    )
    {
        bool Current() =>
            !token.IsCancellationRequested && E2EWin32.GetForegroundWindow() == window;
        if (
            !Current()
            || gesture.Start is not { } point
            || !E2EWin32.SetCursorPos(point.X, point.Y)
        )
            return 1;
        return
            Current()
            && E2EWin32.GetCursorPos(out var cursor)
            && cursor == point
            && E2EWin32.SendPointer(null, 0x800, delta)
            ? 0u
            : 1u;
    }

    private bool Prepare(nint window, FixtureGesture gesture)
    {
        if (gesture.KeyBatches is { } batches)
            heldKeys = new(gesture, batches);
        if (gesture.Switcher)
        {
            switchSelection = gesture.SwitchSelection;
            return heldKeys != null && switchSelection != null;
        }
        if (!gesture.Overlay)
            return true;
        if (scope == null || E2EWin32.GetForegroundWindow() != window)
            return false;
        overlayPermit = OverlayPermit.Issue(window, gesture.Events);
        return overlayPermit != null;
    }

    internal void Cancel(string reason)
    {
        cancellation ??= reason;
        PreventPresses();
    }

    private void PreventPresses()
    {
        dragCancellation.Cancel();
        scope?.Reset();
        overlayPermit?.Dispose();
        overlayPermit = null;
        observations.StopNewPresses();
    }

    internal (string State, uint? ExitCode)? Poll()
    {
        // Cancellation goes straight to Stop, including a live CLI drag.
        if (cancellation is not null)
            return (cancellation, null);
        if (heldKeys is { } keys)
            return PollKeys(keys);
        return PollExit(ExitCode());
    }

    private (string State, uint? ExitCode)? PollKeys(HeldKeys keys)
    {
        RememberSwitcher();
        long now = Environment.TickCount64;
        if (switchSelection is not null && keys.NeedsPreview(now))
            return PollSelection(keys, now);
        return PollExit(keys.Poll(now));
    }

    private bool RememberSwitcher()
    {
        if (!observations.HasSwitchedWithTab || originalSwitcher != 0)
            return true;
        nint current = E2EWin32.GetForegroundWindow();
        if (!observations.OwnsAlt || !SwitchSelection.IsSwitcher(current))
            return false;
        originalSwitcher = current;
        // The opening animation starts when the shell becomes visible,
        // sometimes after the settling time for the first Tab has elapsed.
        heldKeys?.Settle(Environment.TickCount64);
        return true;
    }

    private (string State, uint? ExitCode)? PollSelection(HeldKeys keys, long now)
    {
        if (now >= deadline)
            return CancelSelection("switch-selection-timeout");
        // The shell may still be staging or have foregrounded an invisible
        // host. Only a visible, bound switcher is eligible for preview reads.
        if (originalSwitcher == 0)
            return WaitForHost() ? null : CancelSelection("switch-host-unconfirmed");
        selectionRead ??= SwitchSelection.Read(originalSwitcher, switchSelection!, before);
        if (!selectionRead.IsCompleted)
            return null;
        if (AcceptSelection(keys, selectionRead.Result) is { } problem)
            return CancelSelection(problem);
        return PollExit(keys.Poll(now));
    }

    internal static bool InitialStaging(nint host, string? shell) =>
        host == 0
        && shell
            is "ForegroundStaging"
                or "XamlExplorerHostIslandWindow"
                or "MultitaskingViewFrame";

    private bool WaitForHost()
    {
        if (!observations.HasSwitchedWithTab || !observations.OwnsAlt)
            return false;
        if (!E2EWin32.OnlyLeftAlt())
            return false;
        var foreground = E2EWin32.GetForegroundWindow();
        observations.WaitedForSwitcher = InitialStaging(
            originalSwitcher,
            E2EWin32.ShellSwitcher(foreground)
        );
        return observations.WaitedForSwitcher;
    }

    private (string State, uint? ExitCode) CancelSelection(string problem)
    {
        Cancel(problem);
        return (problem, null);
    }

    private string? AcceptSelection(HeldKeys keys, SwitchSelection selected)
    {
        if (selected.Problem is { } problem)
            return problem;
        if (!selected.FreshOn(originalSwitcher, deadline))
            return "switch-selection-proof-expired";
        if (keys.PlanNext(selected.Highlighted) is { } reason)
            return reason;
        if (!keys.DeferReturn(selected.Highlighted, Environment.TickCount64))
            observations.ConfirmSwitchSelection(selected, deadline);
        before = selected;
        selectionRead = null;
        return null;
    }

    private (string State, uint? ExitCode)? PollExit(uint? exit)
    {
        if (exit is not { } code)
            return Environment.TickCount64 < deadline ? null : ("winapp-timeout", null);
        return CompleteExit(code);
    }

    private uint? ExitCode() =>
        drag switch
        {
            null => child.ExitCode,
            { IsCompletedSuccessfully: true } => drag.Result,
            { IsCompleted: true } => 1,
            _ => null,
        };

    private (string State, uint? ExitCode)? CompleteExit(uint code)
    {
        if (code != 0)
            return (
                heldKeys is null && drag is null ? "winapp-failed" : "fixture-send-input-failed",
                code
            );
        return VerifyHooks(code);
    }

    private (string State, uint? ExitCode)? VerifyHooks(uint code)
    {
        // Keep the gate open while the last release traverses all hooks, not only the verifier.
        long now = Environment.TickCount64;
        exitObservedAt ??= now;
        if (now - exitObservedAt.Value < 150)
            return null;
        return (observations.InputComplete ? "injected" : "winapp-input-incomplete", code);
    }

    internal async Task<bool> StopWhilePumping()
    {
        long limit = Environment.TickCount64 + 5000;
        do
        {
            if (Stop())
                return true;
            await Task.Delay(25);
        } while (Environment.TickCount64 < limit);
        return false;
    }

    internal bool Stop()
    {
        PreventPresses();
        childStopped ??= child.Stop();
        if (drag is { IsCompleted: false })
            return false;
        if (!RecoverInput())
            return false;
        dragCancellation.Dispose();
        observations.StopInput();
        return true;
    }

    private bool RecoverInput()
    {
        if (observations.OwnsAlt && !DismissSwitcher())
            return false;
        if (!observations.RecoverRelease() || childStopped != true)
            return false;
        return start?.Poll() != false;
    }

    private bool DismissSwitcher()
    {
        if (E2EWin32.InputDesktopName() != "Default")
            return false;
        // Stop may run between the first SendInput and the next PollKeys.
        // Re-establish the same proof here, before either Esc or Alt-up.
        if (!RememberSwitcher())
            return observations.RecoverOnSource();
        nint foreground = E2EWin32.GetForegroundWindow();
        string? shell = E2EWin32.ShellSwitcher(foreground);
        if (SwitchSelection.NoSwitcher(foreground, shell))
        {
            observations.RecoverSwitcher(0);
            return true;
        }
        if (CanDismiss(foreground))
            RequestDismissal(foreground);
        return false;
    }

    private bool CanDismiss(nint foreground)
    {
        if (switchSelection == null || foreground != originalSwitcher)
            return false;
        if (!SwitchSelection.IsSwitcher(foreground) || observations.DismissalAdmitted(foreground))
            return false;
        return E2EWin32.OnlyLeftAlt();
    }

    private void RequestDismissal(nint foreground)
    {
        // Task View and Snap Layout can share the switcher's class. Reacquire
        // the marked preview on the same shell window, even for recovery.
        recoveryRead ??= SwitchSelection.Read(originalSwitcher, switchSelection!, before);
        if (!recoveryRead.IsCompletedSuccessfully)
            return;
        var proof = recoveryRead.Result;
        recoveryRead = null;
        if (!proof.FreshOn(originalSwitcher, long.MaxValue))
            return;
        observations.ConfirmSwitchSelection(proof, long.MaxValue);
        observations.RecoverSwitcher(foreground);
        SendEscape();
    }

    private static void SendEscape()
    {
        int sent = E2EWin32.SendKeySequence([0x1b, -0x1b]);
        if (sent == 1)
            E2EWin32.SendKeySequence([-0x1b]);
    }
}
