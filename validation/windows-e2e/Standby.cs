using System.Runtime.InteropServices;
using static E2EWin32;

// A non-taskbar tool window provides one stable return target for every trial.
// If foreground transfer is denied, only a verified hit on this window can be used.
internal sealed class Standby(
    DriverCommands commands,
    ShellTrial trial,
    ForegroundSnapshot original
)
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

    private string? CommandProblem(string? command, nint anchor)
    {
        if (NonNeutralInputIssue(GetAsyncKeyState) is { } pressed)
            return pressed;
        if (GetForegroundWindow() != anchor)
            return "standby-focus-lost";
        if (command is "check" or "restore")
            return null;
        return GrantRequested(command, anchor);
    }

    private string? GrantRequested(string? command, nint anchor)
    {
        if (command?.StartsWith("grant-", StringComparison.Ordinal) != true)
            return "standby-command-invalid";
        if (!int.TryParse(command.AsSpan(6), out int id) || id <= 0)
            return "standby-command-invalid";
        return Grant(id, anchor);
    }

    private string? Grant(int id, nint anchor)
    {
        try
        {
            using var other = System.Diagnostics.Process.GetProcessById(id);
            if (!IsDriver(other))
                return "standby-child-mismatch";
            if (!Neutral() || GetForegroundWindow() != anchor)
                return "standby-interrupted";
            if (AllowSetForegroundWindow((uint)id))
                return null;
            denied = Marshal.GetLastPInvokeError();
            return "standby-grant-denied";
        }
        catch (Exception)
        {
            return "standby-child-unavailable";
        }
    }

    internal static bool IsDriver(System.Diagnostics.Process other) =>
        Environment.ProcessPath is { } file
        && other.MainModule?.FileName == file
        && !other.HasExited;

    internal static bool EmptyQueue()
    {
        var info = new GuiThread { Size = Marshal.SizeOf<GuiThread>() };
        return GetGUIThreadInfo(0, ref info)
            && info is { Flags: 0, Active: 0, Focus: 0, Capture: 0, Menu: 0, MoveSize: 0 }
            && GetForegroundWindow() == 0;
    }

    private bool ready,
        success,
        clicked;
    private int? denied;
    private long started;
    private Target Anchor => trial.Anchor;

    internal static int Run(string cli)
    {
        var input = new DriverCommands();
        if (!input.Authorized())
            return 2;
        var snapshot = input.Source;
        var shell = new ShellTrial(cli, input);
        using var form = shell.Anchor;
        return new Standby(input, shell, snapshot).RunLoop();
    }

    private void ShowAnchor()
    {
        Anchor.Text = "Shortcut Expert E2E";
        Anchor.FormBorderStyle = FormBorderStyle.FixedToolWindow;
        Anchor.StartPosition = FormStartPosition.Manual;
        Anchor.Location = new(48, 120);
        Anchor.Size = new(270, 78);
        Anchor.Show();
        if (!IsWindowVisible(Anchor.Handle))
            ShowWindow(Anchor.Handle, 1);
        if (!EmptyQueue())
            return;
        if (Neutral() && InputDesktopName() == "Default")
            Target.ActivateWithThread(Anchor.Handle, GetShellWindow());
    }

    private int RunLoop()
    {
        using var context = new ApplicationContext();
        using var timer = new System.Windows.Forms.Timer { Interval = 80 };
        if (!original.Unchanged)
            return 2;
        ShowAnchor();
        started = Environment.TickCount64;
        timer.Tick += async (_, _) =>
        {
            timer.Stop();
            if (await Continue())
                timer.Start();
            else
                context.ExitThread();
        };
        timer.Start();
        Application.Run(context);
        return success ? 0 : 1;
    }

    private bool Prepare()
    {
        if (LastInputTick() != original.InitialInput)
            return false;
        if (Anchor.Prepare(original.Window) == "target-ready")
        {
            ready = true;
            Program.Write("standing-by", Target.MonitorSummary());
            return true;
        }
        if (Environment.TickCount64 - started <= 2000)
            return true;
        Program.Write("standby-unavailable");
        return false;
    }

    private async Task<string?> RetryGrant(string? command)
    {
        if (Anchor.FocusClick() is not { } gesture)
            return "standby-panel-covered";
        try
        {
            await trial.Input(Anchor.Handle, gesture);
            clicked = true;
            return CommandProblem(command, Anchor.Handle);
        }
        catch (Exception)
        {
            return "standby-input-interrupted";
        }
    }

    private async Task<bool> Continue()
    {
        if (commands.Disconnected || InputDesktopName() != "Default")
            return false;
        if (!ready)
            return Prepare();
        if (!commands.TryRead(out var command))
            return true;
        return await HandleCommand(command);
    }

    private async Task<bool> HandleCommand(string? command)
    {
        string? problem = CommandProblem(command, Anchor.Handle);
        if (problem == "standby-grant-denied")
            problem = await RetryGrant(command);
        if (problem != null)
        {
            Program.Write(problem, denied);
            return false;
        }
        if (command == "restore")
        {
            Restore();
            return false;
        }
        Program.Write("standing-by");
        return true;
    }

    private void Restore()
    {
        string status = original.Window == 0 ? "no-previous-window" : original.Restore();
        bool foregroundRestored = original.IsForeground;
        success = original.Window == 0 || foregroundRestored;
        Program.Write(
            "cleanup",
            new
            {
                restoration = status,
                foregroundRestored,
                clicked,
                denied,
            }
        );
        Program.Write(success ? "restored" : "standby-restore-unconfirmed");
    }
}
