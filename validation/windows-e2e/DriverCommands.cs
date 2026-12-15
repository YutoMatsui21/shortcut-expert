using System.Collections.Concurrent;
using System.IO;

internal sealed class DriverCommands
{
    private readonly BlockingCollection<string> commands = new(16);
    internal bool Disconnected => commands.IsAddingCompleted;

    internal DriverCommands() => new Thread(Read) { IsBackground = true }.Start();

    internal ForegroundSnapshot Source { get; private set; }

    internal bool Authorized(bool requireDriver = false)
    {
        if (!WaitForPermission())
            return false;
        var problem = ShellSurface.ActivationProblem();
        if (problem == null)
        {
            Source = ForegroundSnapshot.Capture();
            if (!requireDriver || Source.FromDriver())
                return Source.Unchanged;
        }
        Program.Write(problem ?? "driver-source-unconfirmed");
        return false;
    }

    private bool WaitForPermission()
    {
        Program.Write("awaiting-activation");
        return commands.TryTake(out string? command, 5000) && command == "activate";
    }

    internal bool TryRead(out string? command) => commands.TryTake(out command);

    internal readonly record struct ActionInput(int Slot, E2EWin32.Point? Point);

    internal static ActionInput? ParseInput(string command, FixtureAction action)
    {
        if (!action.IsTaskbar())
            return command == "act" ? new ActionInput(0, null) : null;
        if (!command.StartsWith("act-", StringComparison.Ordinal))
            return null;
        string argument = command[4..];
        if (action == FixtureAction.TaskbarClick)
            return ReadPoint(argument);
        if (!int.TryParse(argument, out var slot))
            return null;
        var number = new TaskbarNumber(slot, action == FixtureAction.TaskbarEmpty);
        return number.Valid ? new ActionInput(slot, null) : null;
    }

    private static ActionInput? ReadPoint(string argument)
    {
        var coordinates = argument.Split(',');
        return
            coordinates.Length == 2
            && int.TryParse(coordinates[0], out var x)
            && int.TryParse(coordinates[1], out var y)
            ? new(0, new E2EWin32.Point(x, y))
            : null;
    }

    private void Read()
    {
        try
        {
            while (Console.ReadLine() is { } line && line.Length <= 32)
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
