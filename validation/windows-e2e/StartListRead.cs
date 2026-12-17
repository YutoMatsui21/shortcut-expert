// Scope the read-only AppsList command to the remaining recovery time.
// Revocation comes from the hook, completion is polled on the driver thread.
internal sealed class StartListRead
{
    private readonly CancellationTokenSource timer;
    private readonly Task<bool> visible;
    private Task? stopping;

    internal StartListRead(int remaining, Func<CancellationToken, Task<bool>> inspect)
    {
        timer = new(remaining);
        visible = inspect(timer.Token);
    }

    internal bool Ready => visible.IsCompleted;

    internal string? Failure(bool expired)
    {
        if (expired || timer.IsCancellationRequested)
            return "start-list-timeout";
        return visible.IsCompletedSuccessfully && visible.Result ? null : "start-list-unconfirmed";
    }

    // Don't run CLI teardown synchronously in the low-level input hook.
    internal void Cancel() => stopping ??= timer.CancelAsync();

    internal bool Finish()
    {
        Cancel();
        if (!stopping!.IsCompleted || !Ready)
            return false;
        timer.Dispose();
        return true;
    }

    internal static bool TestDeadline()
    {
        var read = new StartListRead(Timeout.Infinite, _ => Task.FromResult(false));
        bool classified =
            read.Failure(false) == "start-list-unconfirmed"
            && read.Failure(true) == "start-list-timeout";
        read.timer.Cancel();
        return classified && read.Failure(false) == "start-list-timeout" && read.Finish();
    }
}
