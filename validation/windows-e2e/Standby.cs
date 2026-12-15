using System.Runtime.InteropServices;
using static E2EWin32;

// A non-taskbar tool window provides one stable return target for every trial.
// If foreground transfer is denied, only a verified hit on this window can be used.
internal static class Standby
{
    [DllImport("user32.dll")]
    private static extern bool GetGUIThreadInfo(uint thread, ref GuiThread data);

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThread
    {
        internal int Size;
        internal uint Flags;
        internal nint Active,
            Focus,
            Capture,
            Menu,
            MoveSize,
            Caret;
        internal Rect CaretBounds;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool AllowSetForegroundWindow(uint processId);

    private static string? CommandProblem(string? command, nint anchor)
    {
        if (NonNeutralInputIssue(GetAsyncKeyState) is { } pressed)
            return pressed;
        if (GetForegroundWindow() != anchor)
            return "standby-focus-lost";
        if (command is "check" or "restore")
            return null;
        if (
            command?.StartsWith("grant-", StringComparison.Ordinal) != true
            || !int.TryParse(command.AsSpan(6), out int id)
            || id <= 0
        )
            return "standby-command-invalid";
        try
        {
            using var other = System.Diagnostics.Process.GetProcessById(id);
            if (other.MainModule?.FileName != Environment.ProcessPath || other.HasExited)
                return "standby-child-mismatch";
            if (!Neutral() || GetForegroundWindow() != anchor)
                return "standby-interrupted";
            return AllowSetForegroundWindow((uint)id) ? null : "standby-grant-denied";
        }
        catch (Exception)
        {
            return "standby-child-unavailable";
        }
    }

    internal static bool EmptyQueue()
    {
        var info = new GuiThread { Size = Marshal.SizeOf<GuiThread>() };
        return GetGUIThreadInfo(0, ref info)
            && info.Flags == 0
            && info.Active == 0
            && info.Focus == 0
            && info.Capture == 0
            && info.Menu == 0
            && info.MoveSize == 0
            && GetForegroundWindow() == 0;
    }

    internal static int Run(string cli)
    {
        var commands = new DriverCommands();
        if (!commands.WaitForPermission())
            return 2;
        if (NonNeutralInputIssue(GetAsyncKeyState) is { } issue)
        {
            Program.Write(issue);
            return 2;
        }
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        var original = ForegroundSnapshot.Capture();
        var trial = new ShellTrial(cli, commands);
        using var form = trial.Anchor;
        form.Text = "Shortcut Expert E2E";
        form.FormBorderStyle = FormBorderStyle.FixedToolWindow;
        form.StartPosition = FormStartPosition.Manual;
        form.Location = new(48, 120);
        form.Size = new(270, 78);
        bool success = false,
            clicked = false;
        int? denied = null;
        using var context = new ApplicationContext();
        form.Show();
        if (!IsWindowVisible(form.Handle))
            ShowWindow(form.Handle, 1);
        if (EmptyQueue() && Neutral() && InputDesktopName() == "Default")
            Target.ActivateWithThread(form.Handle, GetShellWindow());
        long start = Environment.TickCount64;
        bool ready = false;
        using var timer = new System.Windows.Forms.Timer { Interval = 80 };
        timer.Tick += async (_, _) =>
        {
            if (commands.Disconnected || InputDesktopName() != "Default")
            {
                context.ExitThread();
                return;
            }
            if (!ready)
            {
                if (form.Prepare() == "target-ready")
                {
                    ready = true;
                    Program.Write("standing-by", Target.MonitorSummary());
                }
                else if (Environment.TickCount64 - start > 2000)
                {
                    Program.Write("standby-unavailable");
                    context.ExitThread();
                }
                return;
            }
            if (!commands.TryRead(out var command))
                return;
            timer.Stop();
            string? problem = CommandProblem(command, form.Handle);
            if (problem == "standby-grant-denied")
            {
                denied = Marshal.GetLastPInvokeError();
                if (form.FocusClick() is { } gesture)
                {
                    try
                    {
                        await trial.Input(form.Handle, gesture);
                        clicked = true;
                        problem = CommandProblem(command, form.Handle);
                    }
                    catch (Exception)
                    {
                        problem = "standby-input-interrupted";
                    }
                }
                else
                    problem = "standby-panel-covered";
            }
            if (problem != null)
            {
                Program.Write(problem, denied);
                context.ExitThread();
                return;
            }
            if (command != "restore")
            {
                timer.Start();
                Program.Write("standing-by");
                return;
            }
            string status = original.Window == 0 ? "no-previous-window" : original.Restore();
            success = original.Window == 0 || original.IsForeground;
            Program.Write(
                "cleanup",
                new
                {
                    restoration = status,
                    foregroundRestored = original.IsForeground,
                    clicked,
                    denied,
                }
            );
            Program.Write(success ? "restored" : "standby-restore-unconfirmed");
            context.ExitThread();
        };
        timer.Start();
        Application.Run(context);
        return success ? 0 : 1;
    }
}
