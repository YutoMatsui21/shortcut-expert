using System.Diagnostics;
using System.Text.Json;
using ShortcutExpert.Detection;

// UIA providers can hang. Only this child process calls UIA; the hook process has a 2s deadline.
internal sealed class TaskbarQuery(bool fixture = false) : IDisposable
{
    private readonly object gate = new();
    private Process? worker;
    private bool disposed;

    internal async Task<TaskbarSnapshot> Read(string command = "snapshot")
    {
        Process child;
        lock (gate)
        {
            if (disposed)
                return TaskbarSnapshot.Unknown;
            if (worker is null || worker.HasExited)
            {
                worker?.Dispose();
                worker = Process.Start(
                    new ProcessStartInfo(
                        Environment.ProcessPath!,
                        $"{(fixture ? "--taskbar-worker-fixture" : "--taskbar-worker")} {Environment.ProcessId}"
                    )
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardInput = true,
                    }
                );
            }
            child = worker!;
        }
        try
        {
            await child.StandardInput.WriteLineAsync(command);
            string? line = await child
                .StandardOutput.ReadLineAsync()
                .WaitAsync(TimeSpan.FromSeconds(2));
            return line is null || line.Length > 262144
                ? TaskbarSnapshot.Unknown
                : JsonSerializer.Deserialize<TaskbarSnapshot>(line) ?? TaskbarSnapshot.Unknown;
        }
        catch
        {
            lock (gate)
            {
                Retire();
            }
            return TaskbarSnapshot.Unknown;
        }
    }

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

    internal static int RunWorker(int parentId, bool fixture = false)
    {
        using var parent = Process.GetProcessById(parentId);
        long querying = 0;
        using var watchdog = new System.Threading.Timer(
            _ =>
            {
                try
                {
                    if (parent.HasExited || QueryTimedOut(ref querying))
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
            bool delay = fixture && command == "delay";
            if (command != "snapshot" && !delay)
                return 2;
            Interlocked.Exchange(ref querying, Environment.TickCount64);
            var snapshot = WorkerSnapshot(fixture, delay);
            Console.WriteLine(JsonSerializer.Serialize(snapshot));
            Interlocked.Exchange(ref querying, 0);
        }
        return 0;
    }

    private static bool QueryTimedOut(ref long querying) =>
        Interlocked.Read(ref querying) != 0
        && Environment.TickCount64 - Interlocked.Read(ref querying) > 2500;

    private static TaskbarSnapshot WorkerSnapshot(bool fixture, bool delay)
    {
        try
        {
            if (delay)
                Thread.Sleep(10000);
            return fixture
                ? new(null, 1, 0, 0, 100, 20, [new("fixture", 0, 0, 20, 20)])
                : TaskbarInspection.Read();
        }
        catch
        {
            return TaskbarSnapshot.Unknown;
        }
    }

    internal static async Task<int> SelfTest()
    {
        using var query = new TaskbarQuery(fixture: true);
        bool first = (await query.Read()).Items.Length == 1;
        int pid = query.worker!.Id;
        bool reused = (await query.Read()).Items.Length == 1 && query.worker!.Id == pid;
        bool timeout = (await query.Read("delay")).Error is not null;
        bool restarted = (await query.Read()).Items.Length == 1 && query.worker!.Id != pid;
        query.Dispose();
        bool stopped = (await query.Read()).Error is not null;
        Console.WriteLine(
            JsonSerializer.Serialize(
                new
                {
                    first,
                    reused,
                    timeout,
                    restarted,
                    stopped,
                    globalInputCollected = false,
                }
            )
        );
        return (first, reused, timeout, restarted, stopped) is (true, true, true, true, true)
            ? 0
            : 1;
    }
}
