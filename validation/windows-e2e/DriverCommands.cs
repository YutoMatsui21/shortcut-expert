using System.Collections.Concurrent;
using System.IO;

internal sealed class DriverCommands
{
    private readonly BlockingCollection<string> commands = new(16);
    private readonly object inputGate = new();
    private volatile bool stopping;
    internal bool Disconnected => stopping || commands.IsAddingCompleted;

    internal DriverCommands() => new Thread(Read) { IsBackground = true }.Start();

    internal bool WaitForPermission()
    {
        Program.Write("awaiting-activation");
        return commands.TryTake(out string? command, 5000) && command == "activate";
    }

    internal bool TryRead(out string? command) => commands.TryTake(out command);

    internal void Stop() => stopping = true;

    internal string SendWhileRunning(Func<string> send)
    {
        lock (inputGate)
            return Disconnected ? "interrupted" : send();
    }

    internal bool RestoreWhenIdle(Func<bool> restore)
    {
        if (!Monitor.TryEnter(inputGate, 500))
            return false;
        try
        {
            return restore();
        }
        finally
        {
            Monitor.Exit(inputGate);
        }
    }

    private void Read()
    {
        try
        {
            while (Console.ReadLine() is { } line && line.Length <= 16)
                if (!commands.TryAdd(line))
                    break;
        }
        catch (IOException) { }
        finally
        {
            commands.CompleteAdding();
        }
    }
}
