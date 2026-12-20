namespace ShortcutExpert.Detection;

// Generic registration and shortcut resolution can block. Its independent
// worker never holds up the dedicated view, even when it has to be restarted.
internal sealed class SupplementalLaunchView<T>(
    Func<string, Task<T?>> query,
    IDisposable? worker = null
) : IDisposable
    where T : class
{
    private Task<T?>? read;
    private long revision = -1;

    internal SupplementalLaunchView(string mode)
        : this(new UiaWorker(mode, 32768)) { }

    private SupplementalLaunchView(UiaWorker worker)
        : this(command => worker.Read<T>(command), worker) { }

    internal void Poll(long current, Func<string> command)
    {
        if (revision == current || read is { IsCompleted: false })
            return;
        revision = current;
        read = query(command());
    }

    internal T? AtRevision(long current) =>
        revision == current && read is { IsCompletedSuccessfully: true } ? read.Result : null;

    public void Dispose() => worker?.Dispose();
}
