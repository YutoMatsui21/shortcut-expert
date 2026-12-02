using System.Diagnostics;
using System.Text.Json;

namespace ShortcutExpert.Detection;

// Unresponsive UIA providers are contained in a separate, restartable process.
internal sealed class UiaWorker(string mode, int maxReplyLength) : IDisposable
{
    private readonly object gate = new();
    private Process? worker;
    private bool disposed;
    internal int? ProcessId => worker?.Id;

    internal async Task<T?> Read<T>(string command)
    {
        Process? child = null;
        try
        {
            lock (gate)
            {
                if (disposed)
                    return default;
                if (worker is null || worker.HasExited)
                {
                    worker?.Dispose();
                    worker = null;
                    worker = Start();
                }
                child = worker;
            }
            if (child is null)
                return default;
            await child.StandardInput.WriteLineAsync(command);
            string? line = await child
                .StandardOutput.ReadLineAsync()
                .WaitAsync(TimeSpan.FromSeconds(2));
            return line is null || line.Length > maxReplyLength
                ? default
                : JsonSerializer.Deserialize<T>(line);
        }
        catch
        {
            lock (gate)
            {
                if (ReferenceEquals(worker, child))
                    Retire();
            }
            return default;
        }
    }

    private Process? Start() =>
        Process.Start(
            new ProcessStartInfo(Environment.ProcessPath!, $"{mode} {Environment.ProcessId}")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardInput = true,
            }
        );

    private void Retire()
    {
        try
        {
            if (worker is not null && !worker.HasExited)
                worker.Kill();
        }
        catch { }
        worker?.Dispose();
        worker = null;
    }

    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            Retire();
        }
    }

    internal static int Run(int parentId, Func<string, object?> handle)
    {
        using var parent = Process.GetProcessById(parentId);
        long querying = 0;
        using var watchdog = new System.Threading.Timer(
            _ =>
            {
                try
                {
                    long started = Interlocked.Read(ref querying);
                    if (parent.HasExited || QueryTimedOut(started))
                        Environment.Exit(1);
                }
                catch
                {
                    Environment.Exit(1);
                }
            },
            null,
            250,
            250
        );
        while (Console.ReadLine() is { } command)
        {
            if (command.Length > 4096)
                return 2;
            Interlocked.Exchange(ref querying, Environment.TickCount64);
            var result = handle(command);
            if (result is null)
                return 2;
            Console.WriteLine(JsonSerializer.Serialize(result));
            Interlocked.Exchange(ref querying, 0);
        }
        return 0;
    }

    private static bool QueryTimedOut(long started) =>
        started != 0 && Environment.TickCount64 - started > 2500;
}
