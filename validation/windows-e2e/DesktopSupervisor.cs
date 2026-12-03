using System.Runtime.InteropServices;
using static E2EWin32;
using static Program;
using Point = E2EWin32.Point;

internal static class DesktopSupervisor
{
    internal static int Run(DriverSettings settings)
    {
        nint original = OpenInputDesktop(0, false, DesktopRead | DesktopSwitch);
        if (original == 0)
        {
            Write("input-desktop-inaccessible");
            return 2;
        }
        try
        {
            return RunFrom(original, settings);
        }
        finally
        {
            CloseDesktop(original);
        }
    }

    private static int RunFrom(nint original, DriverSettings settings)
    {
        if (DesktopName(original) != "Default")
        {
            Write("unlocked-console-desktop-required");
            return 2;
        }
        Point? cursor = GetCursorPos(out Point position) ? position : null;
        var commands = new DriverCommands();
        using var process = new DesktopProcess();
        var automation = new Automation(settings, process, commands);
        using var desktop = new FixtureDesktop(settings.Desktop, automation.Run);
        if (!Activate(desktop, commands))
            return 2;
        bool completed = false;
        bool restored;
        try
        {
            completed = desktop.Run();
        }
        finally
        {
            StopBeforeRestoration(commands, desktop, completed);
            restored = Restore(original, settings.Desktop, cursor);
            Write(restored ? "restored" : "restore-unconfirmed");
        }
        return CompletionCode(completed, restored && automation.Success);
    }

    private static void StopBeforeRestoration(
        DriverCommands commands,
        FixtureDesktop desktop,
        bool completed
    )
    {
        commands.Stop();
        if (!completed && !desktop.WaitForExit())
            Write("input-release-unconfirmed");
    }

    private static int CompletionCode(bool completed, bool success)
    {
        if (!completed)
            Write("desktop-deadline");
        return completed && success ? 0 : 1;
    }

    private static bool Activate(FixtureDesktop desktop, DriverCommands commands)
    {
        if (!desktop.WaitForAttachment())
        {
            Write(desktop.AttachmentFailure, desktop.WindowsError);
            return false;
        }
        if (!commands.WaitForPermission() || commands.Disconnected)
        {
            Write("interrupted");
            return false;
        }
        if (InputDesktopName() != "Default" || !Neutral())
        {
            Write("input-not-neutral");
            return false;
        }
        Write("switching");
        return Switch(desktop.Handle, commands);
    }

    private static bool Switch(nint desktop, DriverCommands commands)
    {
        if (commands.Disconnected)
        {
            Write("restored");
            Write("interrupted");
            return false;
        }
        if (SwitchDesktop(desktop))
            return true;
        int error = Marshal.GetLastPInvokeError();
        Write(InputDesktopName() == "Default" ? "restored" : "restore-unconfirmed");
        Write("private-desktop-switch-unavailable", error);
        return false;
    }

    private static bool Restore(nint original, string fixtureDesktop, Point? cursor)
    {
        string current = InputDesktopName();
        if (current != fixtureDesktop)
            return current == "Default";
        if (!SwitchDesktop(original))
            return false;
        if (cursor is { } position)
            SetCursorPos(position.X, position.Y);
        return InputDesktopName() == "Default";
    }
}
