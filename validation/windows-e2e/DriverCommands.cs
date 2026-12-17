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
        if (!WaitForPermission(out var command))
            return false;
        var problem = ShellSurface.ActivationProblem();
        if (problem == null)
        {
            Source = ForegroundSnapshot.Capture();
            if (CanStart(command, requireDriver))
                return Source.Unchanged;
        }
        Program.Write(problem ?? "driver-source-unconfirmed");
        return false;
    }

    private bool CanStart(string? command, bool requireDriver) =>
        requireDriver
            ? Accepts(command, "activate", Source.InitialInput) && Source.FromDriver()
            : command == "activate";

    // Cross-process token for the last known neutral input state. It never
    // goes to the app, the CLI, command-line arguments or a report.
    internal static bool Accepts(string? command, string verb, uint current) =>
        command == $"{verb}-{current}";

    internal static bool Offer(uint expected)
    {
        if (!E2EWin32.Neutral() || E2EWin32.LastInputTick() != expected)
            return false;
        Program.Write("handoff", expected);
        return true;
    }

    internal static bool TestHandoff() =>
        Accepts("resume-0", "resume", 0)
        && !Accepts("activate-0", "resume", 0)
        && !Accepts("activate-3", "activate", 4)
        && !Accepts("restore", "resume", 0)
        && !Accepts(null, "activate", 0);

    private bool WaitForPermission(out string? command)
    {
        Program.Write("awaiting-activation");
        return commands.TryTake(out command, 5000);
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
