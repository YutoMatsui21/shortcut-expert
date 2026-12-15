internal sealed class WinAppInvocation(EventWaitHandle? scope, Observations observations)
{
    private readonly DesktopProcess child = new();
    private readonly long deadline = Environment.TickCount64 + 4000;
    private long? exitObservedAt;
    private string? cancellation;
    private HeldKeys? heldKeys;
    private SwitchPreview? switchSelection;
    private Task<SwitchSelection>? selectionRead;
    private SwitchSelection? before;
    private Task<uint>? drag;
    private readonly CancellationTokenSource dragCancellation = new();
    private bool? childStopped;
    private long nextEscape;

    internal bool Start(string executable, nint window, FixtureGesture gesture)
    {
        scope?.Set();
        if (gesture.KeyBatches is { } batches)
        {
            heldKeys = new(gesture.Events, batches);
            switchSelection = gesture.SwitchSelection;
            return true;
        }
        if (gesture.MultiStageDrag is { } action)
        {
            var sequence = new TimedDrag(gesture.Start!.Value, gesture.Destination!.Value, action);
            drag = Task.Run(() => sequence.Send(dragCancellation.Token));
            return true;
        }
        return child.Start(executable, $"ui {gesture.Arguments} -w {window} --json", hide: true);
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
        observations.StopNewPresses();
    }

    internal (string State, uint? ExitCode)? Poll()
    {
        if (heldKeys is { } keys)
            return PollKeys(keys);
        return PollExit(drag is not null ? DragExit() : child.ExitCode);
    }

    private (string State, uint? ExitCode)? PollKeys(HeldKeys keys)
    {
        if (cancellation is not null)
            return (cancellation, null);
        long now = Environment.TickCount64;
        if (switchSelection is not null && keys.NeedsPreview(now))
            return PollSelection(keys, now);
        return PollExit(keys.Poll(now));
    }

    private (string State, uint? ExitCode)? PollSelection(HeldKeys keys, long now)
    {
        if (now >= deadline)
            return CancelSelection("switch-selection-timeout");
        selectionRead ??= SwitchSelection.Read(switchSelection!, before);
        if (!selectionRead.IsCompleted)
            return null;
        if (AcceptSelection(selectionRead.Result) is { } problem)
            return CancelSelection(problem);
        return PollExit(keys.Poll(now));
    }

    private (string State, uint? ExitCode) CancelSelection(string problem)
    {
        Cancel(problem);
        return (problem, null);
    }

    private string? AcceptSelection(SwitchSelection selected)
    {
        if (selected.Problem is { } problem)
            return problem;
        if (before is null)
        {
            before = selected;
            selectionRead = null;
            return null;
        }
        if (!selected.IsCurrent(deadline))
            return "switch-selection-proof-expired";
        observations.ConfirmSwitchSelection(selected, deadline);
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

    internal bool Stop()
    {
        PreventPresses();
        childStopped ??= child.Stop();
        if (drag is { IsCompleted: false })
            return false;
        if (heldKeys is not null && !ReleaseHeldKeys(heldKeys))
            return false;
        if (!observations.RecoverRelease() || childStopped != true)
            return false;
        dragCancellation.Dispose();
        observations.StopInput();
        return true;
    }

    private bool ReleaseHeldKeys(HeldKeys keys)
    {
        if (E2EWin32.InputDesktopName() != "Default")
            return false;
        if (keys.AltHeld && !DismissSwitcher())
            return false;
        return keys.Release();
    }

    private bool DismissSwitcher()
    {
        nint foreground = E2EWin32.GetForegroundWindow();
        string? shell = E2EWin32.ShellSwitcher(foreground);
        if (shell == "ForegroundStaging")
            return false;
        observations.RecoverSwitcher(shell is null ? 0 : foreground);
        if (shell is null)
            return true;
        RequestDismissal(foreground);
        return false;
    }

    private void RequestDismissal(nint foreground)
    {
        long now = Environment.TickCount64;
        if (now < nextEscape || observations.DismissalAdmitted(foreground))
            return;
        nextEscape = now + 150;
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
            E2EWin32.ReleaseLeftButton,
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

internal sealed class HeldKeys(int[] events, int[] batches)
{
    private int batch,
        sent;
    private long next;
    private uint? result;

    internal bool AltHeld => sent > 0 && events[0] == 0x12 && E2EWin32.GetAsyncKeyState(0xA4) < 0;

    internal bool NeedsPreview(long now) =>
        result is null
        && now >= next
        && (batch == 1 || batch == batches.Length - 1 && events[sent] == -0x12);

    internal uint? Poll(long now)
    {
        if (result is not null || now < next)
            return result;
        int length = batches[batch++];
        int accepted = E2EWin32.SendKeySequence(events.Skip(sent).Take(length));
        sent += accepted;
        if (accepted != length)
            return result = 1;
        if (batch == batches.Length)
            return result = 0;
        // Leave room for Windows to create the switcher or settle the initial snap.
        next = now + 360;
        return null;
    }

    private HashSet<int> PressedKeys()
    {
        var down = new HashSet<int>();
        foreach (int key in events.Take(sent))
        {
            if (key > 0)
                down.Add(key);
            else
                down.Remove(-key);
        }
        down.RemoveWhere(key => E2EWin32.GetAsyncKeyState(key) >= 0);
        if (AltHeld)
            down.Add(0x12);
        return down;
    }

    internal bool Release()
    {
        var down = PressedKeys();
        if (down.Count == 0)
            return true;
        if (E2EWin32.InputDesktopName() == "Default")
            E2EWin32.SendKeySequence(down.Select(key => -key));
        return false;
    }
}
