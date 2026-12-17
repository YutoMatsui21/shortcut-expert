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
            return SelfTest() ? 0 : 1;
        var issue = InteractiveIssue();
        if (args is ["--standby-consented", var cli] && CanStandBy(issue))
            return Path.IsPathFullyQualified(cli) ? Standby.Run(cli) : 2;
        if (issue != null)
        {
            Write(issue);
            return 2;
        }
        return RunInteractive(args);
    }

    private static bool SelfTest()
    {
        Func<bool>[] tests =
        [
            FixtureInput.TestCancellation,
            FixtureKeys.TestOwnership,
            DriverCommands.TestHandoff,
            FixtureButtons.TestRecovery,
            TimedDrag.TestMotion,
            StartRecovery.TestSequence,
            StartRecovery.TestReadCancellation,
            StartListRead.TestDeadline,
            TestInputReadiness,
            SwitchPreview.TestSelection,
            Target.TestMonitorRules,
            ShellSelectionTests.Verify,
        ];
        return tests.All(test => test());
    }

    private static bool CanStandBy(string? issue) =>
        issue == null || (issue == "foreground-window-unavailable" && Standby.EmptyQueue());

    private static int RunInteractive(string[] args)
    {
        if (args.Length == 0)
            return ShellFixture.RunLaunched();
        if (args is ["--shell-consented", var route, var cli])
            return Path.IsPathFullyQualified(cli) ? ShellTrial.Run(route, cli) : 2;
        if (args is ["--check-input-consented", "--routes"])
            return CheckReadiness(true, routes: true);
        if (args is ["--check"] or ["--check-input-consented"])
            return CheckReadiness(args[0] == "--check-input-consented");
        if (args is [TaskbarPointReader.WorkerMode, var parent])
            return int.TryParse(parent, out int id) ? TaskbarPointReader.RunWorker(id) : 2;
        return RunProduct(args);
    }

    private static int RunProduct(string[] args)
    {
        if (args is not ["--run-consented", var executable, var winapp, .. var extra])
            return 2;
        var files = (executable, winapp);
        return extra switch
        {
            [] => RunConsented(files),
            ["--chrome", var action] when ChromeFixture.Supports(action) => RunConsented(
                files,
                chrome: action
            ),
            ["--taskbar-cold", var token] when Guid.TryParseExact(token, "N", out var id) =>
                RunCold(files, new ShellFixture(id)),
            _ => 2,
        };
    }

    private static int RunCold((string, string) files, ShellFixture fixture)
    {
        return fixture.IsWaiting() ? RunConsented(files, fixture) : 2;
    }

    // Existing windows and a known elevation mismatch are valid findings.
    // An incomplete query cannot establish readiness, even with neutral input.
    internal static string? ReadinessIssue(string? safety, IEnumerable<string>? blockers) =>
        safety
        ?? blockers?.FirstOrDefault(reason =>
            reason is not ("existing-system-window" or "task-manager-elevation-boundary")
        );

    private static int CheckReadiness(bool checkInput, bool routes = false)
    {
        var blockedTools = routes ? WindowsTool.Blockers() : null;
        var safety = checkInput ? ShellSurface.ActivationProblem() : null;
        string? issue = ReadinessIssue(safety, blockedTools?.Values);
        var inventory = routes ? new { displays = Target.MonitorSummary(), blockedTools } : null;
        Write(issue ?? "ready", inventory);
        return issue is null ? 0 : 2;
    }

    private static int RunConsented(
        (string, string) files,
        ShellFixture? cold = null,
        string? chrome = null
    )
    {
        var (executable, winapp) = files;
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
        SetFixtureScope(name);
        var commands = new DriverCommands();
        if (!commands.Authorized(requireDriver: true))
            return 2;
        using var process = new DesktopProcess();
        using var browser = chrome == null ? null : new ChromeFixture(chrome, winapp);
        return new Automation(process, commands, scope, winapp, appId, cold, browser).Run(
            executable
        );
    }

    private static void SetFixtureScope(string name)
    {
        Environment.SetEnvironmentVariable("COACH_E2E_SCOPE", name);
        Environment.SetEnvironmentVariable(
            "COACH_E2E_FIXTURE_PID",
            Environment.ProcessId.ToString()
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
        return ThreadIssue();
    }

    private static string? ThreadIssue()
    {
        string thread = DesktopName(GetThreadDesktop(GetCurrentThreadId()));
        if (thread.Length == 0)
            return "thread-desktop-unavailable";
        if (thread != "Default")
            return "default-thread-desktop-required";
        return GetForegroundWindow() == 0 ? "foreground-window-unavailable" : null;
    }
}
