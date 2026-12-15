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
        if (!CanSend(window, gesture))
            return false;
        start = gesture.StartRecovery;
        scope?.Set();
        if (gesture.KeyBatches is { } batches)
        {
            heldKeys = new(gesture, batches);
            switchSelection = gesture.SwitchSelection;
            return true;
        }
        if (gesture.MultiStageDrag is { } action)
            return StartDrag(gesture, action);
        return child.Start(executable, $"ui {gesture.Arguments} -w {window} --json", hide: true);
    }

    private bool StartDrag(FixtureGesture gesture, FixtureAction action)
    {
        if (gesture.Start is not { } source || gesture.Destination is not { } destination)
            return false;
        var sequence = new TimedDrag(source, destination, action);
        drag = Task.Run(() => sequence.Send(dragCancellation.Token));
        return true;
    }

    private bool CanSend(nint window, FixtureGesture gesture)
    {
        if (gesture.Switcher && gesture.SwitchSelection == null)
            return false;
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
        return PollExit(drag is not null ? DragExit() : child.ExitCode);
    }

    private (string State, uint? ExitCode)? PollKeys(HeldKeys keys)
    {
        if (originalSwitcher == 0 && observations.HasSwitchedWithTab)
            RememberSwitcher();
        long now = Environment.TickCount64;
        if (switchSelection is not null && keys.NeedsPreview(now))
            return PollSelection(keys, now);
        return PollExit(keys.Poll(now));
    }

    private void RememberSwitcher()
    {
        nint current = E2EWin32.GetForegroundWindow();
        if (observations.OwnsAlt && SwitchSelection.IsSwitcher(current))
            originalSwitcher = current;
    }

    private (string State, uint? ExitCode)? PollSelection(HeldKeys keys, long now)
    {
        if (now >= deadline)
            return CancelSelection("switch-selection-timeout");
        selectionRead ??= SwitchSelection.Read(switchSelection!, before);
        if (!selectionRead.IsCompleted)
            return null;
        if (AcceptSelection(keys, selectionRead.Result) is { } problem)
            return CancelSelection(problem);
        return PollExit(keys.Poll(now));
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
        if (!selected.SameHost(originalSwitcher) || !selected.IsCurrent(deadline))
            return "switch-selection-proof-expired";
        if (keys.PlanNext(selected.Highlighted) is { } reason)
            return reason;
        observations.ConfirmSwitchSelection(selected, deadline);
        before = selected;
        selectionRead = null;
        return null;
    }

    private (string State, uint? ExitCode)? PollExit(uint? exit)
    {
        if (exit is not { } code)
            return Environment.TickCount64 < deadline
                ? null
                : (cancellation ?? "winapp-timeout", null);
        return CompleteExit(code);
    }

    private uint? DragExit() =>
        drag!.Status switch
        {
            TaskStatus.RanToCompletion => drag.Result,
            TaskStatus.Faulted or TaskStatus.Canceled => 1,
            _ => null,
        };

    private (string State, uint? ExitCode)? CompleteExit(uint code)
    {
        if (cancellation is not null)
            return (cancellation, code);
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
        recoveryRead ??= SwitchSelection.Read(switchSelection!, before);
        if (!recoveryRead.IsCompletedSuccessfully)
            return;
        var proof = recoveryRead.Result;
        recoveryRead = null;
        if (!proof.SameHost(originalSwitcher) || !proof.IsCurrent(long.MaxValue))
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

internal sealed class TimedDrag(
    E2EWin32.Point start,
    E2EWin32.Point destination,
    FixtureAction action
)
{
    internal uint Send(CancellationToken cancellation)
    {
        // On interruption the verifier stops this worker before releasing a
        // button. Only its low-level hook knows whether a press was admitted.
        if (!Ready(cancellation) || !E2EWin32.SendPointer(start, 0))
            return 1;
        foreach (var step in Steps())
        {
            if (cancellation.WaitHandle.WaitOne(270))
                return 1;
            if (!Ready(cancellation) || !step())
                return 1;
        }
        return 0;
    }

    private static bool Ready(CancellationToken cancellation) =>
        !cancellation.IsCancellationRequested && E2EWin32.InputDesktopName() == "Default";

    private Func<bool>[] Steps() =>
        [
            () => E2EWin32.SendPointer(null, 2),
            () => E2EWin32.SendPointer(new(start.X + 32, start.Y), 0),
            () => E2EWin32.SendPointer(destination, 0),
            FinishDrag,
            () => E2EWin32.SendPointer(null, 4),
        ];

    private bool FinishDrag() =>
        action switch
        {
            FixtureAction.DragCancel or FixtureAction.SnapCancel => Cancel(),
            FixtureAction.DragReturn => E2EWin32.SendPointer(start, 0),
            _ => false,
        };

    private static bool Cancel()
    {
        int accepted = E2EWin32.SendKeySequence([0x1b, -0x1b]);
        if (accepted == 1)
            E2EWin32.SendKeySequence([-0x1b]);
        return accepted == 2;
    }
}

internal sealed class HeldKeys(FixtureGesture gesture, int[] batches)
{
    private int batch,
        sent;
    private long next;
    private uint? result;

    internal bool NeedsPreview(long now)
    {
        if (sent == 0)
            return false;
        if (result != null || now < next)
            return false;
        return !gesture.CancelsSwitch || gesture.Events[sent] == 0x1b;
    }

    internal string? PlanNext(bool highlighted)
    {
        return gesture.Events[sent] switch
        {
            0x1b => highlighted ? null : "switch-cancel-target-unconfirmed",
            9 => highlighted ? "switch-preview-baseline-unconfirmed" : null,
            -0x12 when highlighted => null,
            -0x12 => PlanCycle(),
            _ => "switch-sequence-invalid",
        };
    }

    private string? PlanCycle()
    {
        if (!gesture.AppendTab())
            return "switch-rim-unconfirmed";
        // Repeat the same two-event Tab batch before the final Alt release.
        batch--;
        return null;
    }

    internal uint? Poll(long now)
    {
        if (result is not null || now < next)
            return result;
        int length = batches[batch++];
        int accepted = E2EWin32.SendKeySequence(gesture.Events.Skip(sent).Take(length));
        sent += accepted;
        if (accepted != length)
            return result = 1;
        if (batch == batches.Length)
            return result = 0;
        // Leave room for Windows to create the switcher or settle the initial snap.
        next = now + 360;
        return null;
    }
}
