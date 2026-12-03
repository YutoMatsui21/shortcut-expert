using System.Windows.Forms;
using static E2EWin32;
using static Program;

internal enum FixtureAction
{
    Close,
    Maximize,
    Right,
    Double,
}

internal sealed class Automation(
    DriverSettings settings,
    DesktopProcess process,
    DriverCommands commands
)
{
    private Trial? trial;
    private nint desktop;
    internal bool Success { get; private set; }

    internal void Run(nint handle)
    {
        desktop = handle;
        if (InputDesktopName() != settings.Desktop || !Neutral())
        {
            Write("private-desktop-input-unavailable");
            return;
        }
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.OleRequired();
        using var observations = new Observations(settings.Marker, commands);
        if (!observations.Active || !process.Start(settings.Executable, settings.Desktop))
        {
            Write("hooks-or-app-launch-unavailable");
            return;
        }
        Pump(observations);
    }

    private void Pump(Observations observations)
    {
        using var context = new ApplicationContext();
        using var timer = new System.Windows.Forms.Timer { Interval = 25 };
        timer.Tick += (_, _) => Poll(observations, context);
        timer.Start();
        Write("started");
        try
        {
            Application.Run(context);
        }
        finally
        {
            trial?.Target.Dispose();
        }
    }

    private string? Interruption(Observations observations)
    {
        if (commands.Disconnected)
            return "interrupted";
        if (InputDesktopName() != settings.Desktop)
            return "desktop-changed";
        return observations.Interruption;
    }

    private void Poll(Observations observations, ApplicationContext context)
    {
        if (Interruption(observations) is { } reason)
        {
            Write(reason);
            context.ExitThread();
            return;
        }
        if (!commands.TryRead(out string? command))
            return;
        if (command is not null && !HandleProcess(command, context))
            Execute(command, observations);
    }

    private bool HandleProcess(string command, ApplicationContext context)
    {
        if (command == "app-state")
        {
            Write(process.Exited ? "app-exit" : "app-running", process.ExitCode);
            return true;
        }
        if (command == "quit")
            Success = process.ExitCode == 0;
        else if (!process.Exited)
            return false;
        Write("app-exit", process.ExitCode);
        context.ExitThread();
        return true;
    }

    private void Execute(string command, Observations observations)
    {
        if (ReadAction(command) is { } action)
        {
            CreateTrial(action);
            return;
        }
        if (trial is null)
        {
            Write("invalid-command");
            return;
        }
        trial.Execute(command, observations, settings);
    }

    private static FixtureAction? ReadAction(string command) =>
        command switch
        {
            "close" => FixtureAction.Close,
            "maximize" => FixtureAction.Maximize,
            "right" => FixtureAction.Right,
            "double" => FixtureAction.Double,
            _ => null,
        };

    private void CreateTrial(FixtureAction action)
    {
        trial?.Target.Dispose();
        var target = new Target(commands);
        target.Show();
        nint window = target.Handle;
        // A hidden driver can inherit SW_HIDE for its first ShowWindow call.
        if (!IsWindowVisible(window))
            ShowWindow(window, 1);
        SetForegroundWindow(window);
        target.Inspect(desktop);
        trial = new(target, window, action);
        Write("target-created");
    }

    private sealed class Trial(Target target, nint window, FixtureAction action)
    {
        internal Target Target => target;
        private bool acted;

        internal void Execute(string command, Observations observations, DriverSettings settings)
        {
            switch (command)
            {
                case "prepare" when !acted:
                    Write(target.Prepare());
                    break;
                case "act" when !acted:
                    Act(observations, settings);
                    break;
                case "position" when !acted:
                    observations.GuardMotion();
                    Write(target.Position(action, settings));
                    break;
                case "measure" when acted:
                    Write(
                        "measured",
                        new { os = target.Result(window, action), events = observations.Report() }
                    );
                    observations.ReleaseMotionGuard();
                    break;
                default:
                    Write("invalid-command");
                    break;
            }
        }

        private void Act(Observations observations, DriverSettings settings)
        {
            acted = true;
            if (target.Eligibility() is { } rejection)
            {
                Write(rejection);
                return;
            }
            observations.Begin(window);
            Write(target.Act(action, settings));
        }
    }
}
