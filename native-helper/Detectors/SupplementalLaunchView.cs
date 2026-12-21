namespace ShortcutExpert.Detection;

// Generic registration and shortcut resolution can block. Its independent
// worker never holds up the dedicated view, even when it has to be restarted.
internal sealed class SupplementalLaunchView<T>(
    Func<string, Task<T?>> query,
    Func<T, bool>? usable = null,
    IDisposable? worker = null
) : IDisposable
    where T : class
{
    private Task<T?>? read;
    private Task<T?>? warming;
    private long revision = -1;
    private int attempts;

    internal SupplementalLaunchView(string mode, Func<T, bool> usable)
        : this(new UiaWorker(mode, 32768), usable) { }

    private SupplementalLaunchView(UiaWorker worker, Func<T, bool> usable)
        : this(command => worker.Read<T>(command), usable, worker) { }

    internal void Warm(string command) => warming ??= query(command);

    internal void Poll(long current, Func<string> command, bool firstOnly = false)
    {
        if (warming is { IsCompleted: false } || read is { IsCompleted: false })
            return;
        warming = null;
        if (revision != current)
        {
            revision = current;
            attempts = 0;
            read = null;
        }
        if (attempts >= (firstOnly ? 1 : 2) || Result is not null)
            return;
        attempts++;
        read = query(command());
    }

    private T? Result =>
        read is { IsCompletedSuccessfully: true } completed
        && completed.Result is { } result
        && usable?.Invoke(result) != false
            ? result
            : null;

    internal T? AtRevision(long current) => revision == current ? Result : null;

    internal bool HasPendingReplyBefore(long current) =>
        revision != current && read is { IsCompleted: false };

    internal bool HasUnusableReply(long current) =>
        revision == current
        && read is { IsCompletedSuccessfully: true } completed
        && completed.Result is not null
        && Result is null;

    public void Dispose() => worker?.Dispose();
}
