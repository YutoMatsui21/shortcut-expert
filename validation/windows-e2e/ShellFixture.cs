using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using static E2EWin32;

// Only a nonce-named copy next to the published driver can act as a launch fixture.
// No arguments or environment variables have to survive a Shell launch.
internal sealed class ShellFixture(Guid id)
{
    private const string Prefix = "AaaSce";
    internal string Label => "aaasce" + id.ToString("N")[..10];
    internal string AppId => "local.shortcut-expert-e2e." + id.ToString("N");
    internal string Token => id.ToString("N");
    internal string Executable => Path.Join(AppContext.BaseDirectory, Prefix + Token + ".exe");
    internal string Link =>
        Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.Programs), Label + ".lnk");
    private string StopName => @"Local\ShortcutExpertLaunch-" + Token;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool SetPropW(nint window, string name, nint value);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetPropW(nint window, string name);

    internal EventWaitHandle CreateLease()
    {
        var lease = new EventWaitHandle(
            false,
            EventResetMode.ManualReset,
            StopName,
            out bool created
        );
        if (created)
            return lease;
        lease.Dispose();
        throw new InvalidOperationException("fixture-lease-conflict");
    }

    internal bool Owns(nint window)
    {
        if (window == 0 || GetPropW(window, AppId) != 1)
            return false;
        GetWindowThreadProcessId(window, out uint pid);
        try
        {
            using var process = Process.GetProcessById((int)pid);
            return string.Equals(
                process.MainModule?.FileName,
                Executable,
                StringComparison.OrdinalIgnoreCase
            );
        }
        catch (Exception)
        {
            return false;
        }
    }

    internal nint Window =>
        FindWindowW(null, Label) is var candidate && Owns(candidate) ? candidate : 0;

    internal bool Stopped
    {
        get
        {
            var matches = Process.GetProcessesByName(Prefix + Token);
            foreach (var process in matches)
                process.Dispose();
            return matches.Length == 0 && Window == 0;
        }
    }

    internal bool IsWaiting()
    {
        if (!EventWaitHandle.TryOpenExisting(StopName, out var stop))
            return false;
        using (stop)
            return !stop.WaitOne(0) && File.Exists(Executable) && Stopped;
    }

    internal static int RunLaunched()
    {
        string name = Path.GetFileNameWithoutExtension(Environment.ProcessPath)!;
        if (
            !name.StartsWith(Prefix, StringComparison.Ordinal)
            || !Guid.TryParseExact(name.AsSpan(Prefix.Length), "N", out var nonce)
        )
            return 2;
        var app = new ShellFixture(nonce);
        if (!EventWaitHandle.TryOpenExisting(app.StopName, out var stop))
            return 2;
        using (stop)
            return app.Show(stop);
    }

    internal EventWaitHandle AllowAdditionalWindow() =>
        new(false, EventResetMode.ManualReset, StopName + "-additional");

    private bool AdditionalWindowAllowed()
    {
        if (!EventWaitHandle.TryOpenExisting(StopName + "-additional", out var permit))
            return false;
        permit.Dispose();
        return true;
    }

    private int Show(EventWaitHandle stop)
    {
        if (stop.WaitOne(0))
            return 2;
        var existing = Window;
        if (existing != 0 && !AdditionalWindowAllowed())
            return SetForegroundWindow(existing) ? 0 : 2;
        if (SetCurrentProcessExplicitAppUserModelID(AppId) != 0)
            return 2;
        return ShowNewWindow(stop);
    }

    private int ShowNewWindow(EventWaitHandle stop)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        using var form = new Target(FixtureAction.Close) { Text = Label };
        // The shell groups this process through its registration, without a window-level ID.
        if (!SetPropW(form.Handle, AppId, 1))
            return 2;
        long deadline = Environment.TickCount64 + 90_000;
        using var timer = new System.Windows.Forms.Timer { Interval = 100 };
        timer.Tick += (_, _) =>
        {
            if (stop.WaitOne(0) || Environment.TickCount64 >= deadline)
                form.Close();
        };
        timer.Start();
        Application.Run(form);
        return 0;
    }
}
