using System.Text.Json;
using ShortcutExpert.Detection;

// UIA providers can hang. Only this child process calls UIA; the hook process has a 2s deadline.
internal sealed class TaskbarQuery(bool fixture = false) : IDisposable
{
    private readonly UiaWorker worker = new(
        fixture ? "--taskbar-worker-fixture" : "--taskbar-worker",
        262144
    );

    internal async Task<TaskbarSnapshot> Read(string command = "snapshot") =>
        await worker.Read<TaskbarSnapshot>(command) ?? TaskbarSnapshot.Unknown;

    public void Dispose() => worker.Dispose();

    internal static int RunWorker(int parentId, bool fixture = false) =>
        UiaWorker.Run(
            parentId,
            command =>
                command switch
                {
                    "snapshot" => WorkerSnapshot(fixture, delay: false),
                    "delay" when fixture => WorkerSnapshot(fixture, delay: true),
                    _ => null,
                }
        );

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
        int? pid = query.worker.ProcessId;
        bool reused = (await query.Read()).Items.Length == 1 && query.worker.ProcessId == pid;
        bool timeout = (await query.Read("delay")).Error is not null;
        bool restarted = (await query.Read()).Items.Length == 1 && query.worker.ProcessId != pid;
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
