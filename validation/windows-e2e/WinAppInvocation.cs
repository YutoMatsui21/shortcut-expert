internal sealed class WinAppInvocation(EventWaitHandle scope, Observations observations)
{
    private readonly DesktopProcess child = new();
    private readonly long deadline = Environment.TickCount64 + 4000;
    private long? exitObservedAt;
    private string? cancellation;

    internal bool Start(string executable, nint window, FixtureGesture gesture)
    {
        scope.Set();
        return child.Start(executable, $"ui {gesture.Arguments} -w {window} --json", hide: true);
    }

    internal void Cancel(string reason)
    {
        cancellation ??= reason;
        scope.Reset();
        observations.StopNewPresses();
    }

    internal (string State, uint? ExitCode)? Poll()
    {
        long now = Environment.TickCount64;
        if (child.ExitCode is not { } code)
            return now < deadline ? null : (cancellation ?? "winapp-timeout", null);
        return CompleteExit(code, now);
    }

    private (string State, uint? ExitCode)? CompleteExit(uint code, long now)
    {
        if (cancellation is not null)
            return (cancellation, code);
        if (code != 0)
            return ("winapp-failed", code);
        // Keep the gate open while the last release traverses all hooks, not only the verifier.
        exitObservedAt ??= now;
        if (now - exitObservedAt.Value < 150)
            return null;
        return (observations.InputComplete ? "injected" : "winapp-input-incomplete", code);
    }

    internal bool Stop()
    {
        scope.Reset();
        observations.StopNewPresses();
        if (!child.Stop())
            return false;
        observations.StopInput();
        return true;
    }
}
