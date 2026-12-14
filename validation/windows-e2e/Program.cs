using System.IO;
using System.Text.Json;
using static E2EWin32;

internal static class Program
{
    internal static void Write(string state, object? data = null) =>
        Console.WriteLine(JsonSerializer.Serialize(new { state, data }));

    [STAThread]
    private static int Main(string[] args)
    {
        if (args is ["--input-self-test"])
            return FixtureInput.TestCancellation() ? 0 : 1;
        if (InteractiveIssue() is { } issue)
        {
            Write(issue);
            return 2;
        }
        if (args is ["--check"])
        {
            Write("ready");
            return 0;
        }
        if (
            args is [TaskbarPointReader.WorkerMode, var parent]
            && int.TryParse(parent, out int parentId)
        )
            return TaskbarPointReader.RunWorker(parentId);
        return args is ["--run-consented", var executable, var winapp]
            ? RunConsented(executable, winapp)
            : 2;
    }

    private static int RunConsented(string executable, string winapp)
    {
        if (!Path.IsPathFullyQualified(executable))
            return 2;
        if (!Path.IsPathFullyQualified(winapp))
            return 2;
        string nonce = Guid.NewGuid().ToString("N");
        string appId = $"local.shortcut-expert-e2e.{nonce}";
        string name = $@"Local\ShortcutExpertE2E-{nonce}";
        using var scope = new EventWaitHandle(
            false,
            EventResetMode.ManualReset,
            name,
            out bool created
        );
        if (!created)
            return 2;
        Environment.SetEnvironmentVariable("COACH_E2E_SCOPE", name);
        Environment.SetEnvironmentVariable(
            "COACH_E2E_FIXTURE_PID",
            Environment.ProcessId.ToString()
        );
        var commands = new DriverCommands();
        if (!commands.WaitForPermission())
            return 2;
        if (!Neutral())
        {
            Write("input-not-neutral-or-interrupted");
            return 2;
        }
        using var process = new DesktopProcess();
        return new Automation(process, commands, scope, winapp, appId).Run(executable);
    }

    private static string? InteractiveIssue()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            return "windows-11-required";
        if (!Environment.UserInteractive || GetSystemMetrics(0x1000) != 0)
            return "local-interactive-session-required";
        return DesktopIssue();
    }

    private static string? DesktopIssue()
    {
        string input = InputDesktopName();
        if (input.Length == 0)
            return "input-desktop-unavailable";
        if (input != "Default")
            return "default-input-desktop-required";
        string thread = DesktopName(GetThreadDesktop(GetCurrentThreadId()));
        if (thread.Length == 0)
            return "thread-desktop-unavailable";
        if (thread != "Default")
            return "default-thread-desktop-required";
        return GetForegroundWindow() == 0 ? "foreground-window-unavailable" : null;
    }
}
