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
            return
                FixtureInput.TestCancellation()
                && TestInputReadiness()
                && SwitchPreview.TestSelection()
                && Target.TestMonitorRules()
                && ShellSelectionTests.Verify()
                ? 0
                : 1;
        var issue = InteractiveIssue();
        if (
            args is ["--standby-consented", var cli]
            && Path.IsPathFullyQualified(cli)
            && (issue == null || issue == "foreground-window-unavailable" && Standby.EmptyQueue())
        )
            return Standby.Run(cli);
        if (issue != null)
        {
            Write(issue);
            return 2;
        }
        return RunInteractive(args);
    }

    private static int RunInteractive(string[] args)
    {
        if (args.Length == 0)
            return ShellFixture.RunLaunched();
        if (args is ["--shell-consented", var route, var cli] && Path.IsPathFullyQualified(cli))
            return ShellTrial.Run(route, cli);
        if (args is ["--check"] or ["--check-input-consented"])
            return CheckReadiness(args[0] == "--check-input-consented");
        if (
            args is [TaskbarPointReader.WorkerMode, var parent]
            && int.TryParse(parent, out int parentId)
        )
            return TaskbarPointReader.RunWorker(parentId);
        if (args is ["--run-consented", var executable, var winapp])
            return RunConsented(executable, winapp, null);
        if (
            args is ["--run-consented", var browserApp, var browserCli, "--chrome", var action]
            && ChromeFixture.Supports(action)
        )
            return RunConsented(browserApp, browserCli, null, action);
        if (
            args is ["--run-consented", var package, var cliPath, "--taskbar-cold", var token]
            && Guid.TryParseExact(token, "N", out var id)
            && new ShellFixture(id) is { } cold
            && cold.IsWaiting()
        )
            return RunConsented(package, cliPath, cold);
        return 2;
    }

    private static int CheckReadiness(bool checkInput)
    {
        string? issue = checkInput ? NonNeutralInputIssue(GetAsyncKeyState) : null;
        Write(issue ?? "ready");
        return issue is null ? 0 : 2;
    }

    private static int RunConsented(
        string executable,
        string winapp,
        ShellFixture? cold,
        string? chrome = null
    )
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
        if (NonNeutralInputIssue(GetAsyncKeyState) is { } issue)
        {
            Write(issue);
            return 2;
        }
        using var process = new DesktopProcess();
        using var browser = chrome == null ? null : new ChromeFixture(chrome, winapp);
        return new Automation(process, commands, scope, winapp, appId, cold, browser).Run(
            executable
        );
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
        return InteractiveThreadIssue();
    }

    private static string? InteractiveThreadIssue()
    {
        string thread = DesktopName(GetThreadDesktop(GetCurrentThreadId()));
        if (thread.Length == 0)
            return "thread-desktop-unavailable";
        if (thread != "Default")
            return "default-thread-desktop-required";
        return GetForegroundWindow() == 0 ? "foreground-window-unavailable" : null;
    }
}
