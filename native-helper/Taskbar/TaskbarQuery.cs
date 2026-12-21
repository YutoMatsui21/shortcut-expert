using System.Text.Json;
using ShortcutExpert.Detection;

// UIA providers can hang. Only this child process calls UIA; the hook process has a 2s deadline.
internal sealed class TaskbarQuery(bool fixture = false) : IDisposable
{
    private readonly UiaWorker worker = new(
        fixture ? "--taskbar-worker-fixture" : "--taskbar-worker",
        262144
    );
    private readonly UiaWorker pinnedLaunch = new("--taskbar-worker", 32);

    internal async Task<TaskbarSnapshot> Read(string command = "snapshot") =>
        await worker.Read<TaskbarSnapshot>(command) ?? TaskbarSnapshot.Unknown;

    internal Task<int> ReadLaunchPins() => pinnedLaunch.Read<int>("standard-launch-pins");

    public void Dispose()
    {
        worker.Dispose();
        pinnedLaunch.Dispose();
    }

    internal static int RunWorker(int parentId, bool fixture = false)
    {
        NativeUia.Reference? client = null;
        TaskbarSnapshot Read()
        {
            client ??= NativeUia.Connect();
            return TaskbarInspection.Read(client.Value.Value);
        }
        return UiaWorker.Run(
            parentId,
            command =>
                command switch
                {
                    "snapshot" => WorkerSnapshot(Read, fixture, delay: false),
                    "standard-launch-pins" when !fixture => PinnedTaskbarLaunch.Verify(),
                    _ when !fixture
                            && command.StartsWith("verify-pin ", StringComparison.Ordinal) =>
                        DesktopLaunchLinks.VerifyPin(command[11..]),
                    "delay" when fixture => WorkerSnapshot(Read, fixture, delay: true),
                    _ => null,
                },
            () => client?.Dispose()
        );
    }

    private static TaskbarSnapshot WorkerSnapshot(
        Func<TaskbarSnapshot> read,
        bool fixture,
        bool delay
    )
    {
        try
        {
            if (delay)
                Thread.Sleep(10000);
            return fixture ? new(null, 1, 0, 0, 100, 20, [new("fixture", 0, 0, 20, 20)]) : read();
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
