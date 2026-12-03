using System.Runtime.InteropServices;
using static E2EWin32;
using static Program;

internal sealed class FixtureDesktop : IDisposable
{
    private readonly ManualResetEvent attached = new(false);
    private readonly ManualResetEvent start = new(false);
    private readonly Thread worker;
    private volatile bool run;
    private bool ready;
    internal nint Handle { get; private set; }
    internal string AttachmentFailure { get; private set; } = "private-desktop-attach-unavailable";
    internal int WindowsError { get; private set; }

    internal FixtureDesktop(string name, Action<nint> work)
    {
        worker = new Thread(() => Work(name, work)) { IsBackground = true };
        worker.Start();
    }

    private void Work(string name, Action<nint> work)
    {
        // Attach before any COM or WinForms initialization creates windows on this thread.
        ready = Attach(name);
        attached.Set();
        if (!ready || !start.WaitOne(5000))
            return;
        if (!run)
            return;
        try
        {
            work(Handle);
        }
        catch (Exception)
        {
            Write("fixture-failed");
        }
    }

    private bool Attach(string name)
    {
        Handle = CreateDesktopW(name, 0, 0, 0, 0x1ff, 0);
        if (Handle == 0)
        {
            WindowsError = Marshal.GetLastPInvokeError();
            AttachmentFailure = "private-desktop-create-unavailable";
            return false;
        }
        uint thread = GetCurrentThreadId();
        if (DesktopName(GetThreadDesktop(thread)) == name)
            return true;
        if (SetThreadDesktop(Handle))
            return DesktopName(GetThreadDesktop(thread)) == name;
        WindowsError = Marshal.GetLastPInvokeError();
        return false;
    }

    internal bool WaitForAttachment() => attached.WaitOne(3000) && ready;

    internal bool Run()
    {
        run = true;
        start.Set();
        return worker.Join(TimeSpan.FromSeconds(42));
    }

    internal bool WaitForExit() => worker.Join(1000);

    public void Dispose()
    {
        start.Set();
        if (!worker.Join(500))
            return;
        if (Handle != 0)
            CloseDesktop(Handle);
        attached.Dispose();
        start.Dispose();
    }
}
