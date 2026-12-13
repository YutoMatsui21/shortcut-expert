internal sealed class WinAppInvocation(EventWaitHandle scope, Observations observations)
    : IDisposable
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
        var code = child.ExitCode;
        if (code is null)
            return now < deadline ? null : (cancellation ?? "winapp-timeout", null);
        if (cancellation is not null)
            return (cancellation, code);
        if (code != 0)
            return ("winapp-failed", code);
        if (observations.InputComplete)
            return ("injected", code);
        // The last release may still be queued after the CLI exits.
        exitObservedAt ??= now;
        return now - exitObservedAt.Value < 150 ? null : ("winapp-input-incomplete", code);
    }

    public void Dispose()
    {
        scope.Reset();
        observations.StopInput();
        child.Dispose();
    }
}
