using System.Runtime.InteropServices;
using System.Text;

internal static partial class E2EWin32
{
    internal const uint DesktopRead = 1,
        DesktopSwitch = 0x100;
    internal const string DesktopPrefix = "ShortcutExpertE2E-";

    internal static string DesktopName(nint desktop)
    {
        var name = new StringBuilder(128);
        return GetUserObjectInformationW(desktop, 2, name, 256, out _) ? name.ToString() : "";
    }

    internal static string InputDesktopName()
    {
        nint desktop = OpenInputDesktop(0, false, DesktopRead);
        if (desktop == 0)
            return "";
        try
        {
            return DesktopName(desktop);
        }
        finally
        {
            CloseDesktop(desktop);
        }
    }

    [DllImport("user32.dll")]
    internal static extern nint OpenInputDesktop(uint flags, bool inherit, uint access);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    internal static extern nint OpenDesktopW(string name, uint flags, bool inherit, uint access);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    internal static extern nint CreateDesktopW(
        string name,
        nint device,
        nint mode,
        uint flags,
        uint access,
        nint security
    );

    [DllImport("user32.dll")]
    internal static extern bool CloseDesktop(nint desktop);

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern bool SwitchDesktop(nint desktop);

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern bool SetThreadDesktop(nint desktop);

    [DllImport("user32.dll")]
    internal static extern nint GetThreadDesktop(uint thread);

    [DllImport("kernel32.dll")]
    internal static extern uint GetCurrentThreadId();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool GetUserObjectInformationW(
        nint handle,
        int index,
        StringBuilder name,
        uint size,
        out uint needed
    );

    [DllImport("user32.dll")]
    internal static extern int GetSystemMetrics(int index);
}

// Owns just the test application and its descendants, including Electron and the observer.
internal sealed class DesktopProcess : IDisposable
{
    private nint job = CreateJobObjectW(0, null);
    private nint process;

    internal bool Start(string executable, string desktop)
    {
        var limits = new ExtendedLimits { Basic = new BasicLimits { LimitFlags = 0x2000 } };
        if (
            job == 0
            || !SetInformationJobObject(job, 9, ref limits, (uint)Marshal.SizeOf<ExtendedLimits>())
        )
            return false;
        var startup = new Startup { Size = (uint)Marshal.SizeOf<Startup>(), Desktop = desktop };
        var command = new StringBuilder(
            $"\"{executable}\" --final-natural-acceptance --isolated-automation --caption-diagnostics"
        );
        if (
            !CreateProcessW(executable, command, 0, 0, false, 4, 0, null, ref startup, out var info)
        )
            return false;
        process = info.Process;
        try
        {
            if (AssignProcessToJobObject(job, process) && ResumeThread(info.Thread) == 1)
                return true;
            TerminateProcess(process, 1);
            return false;
        }
        finally
        {
            CloseHandle(info.Thread);
        }
    }

    internal bool Exited => process != 0 && WaitForSingleObject(process, 0) == 0;
    internal uint? ExitCode => Exited && GetExitCodeProcess(process, out uint code) ? code : null;

    public void Dispose()
    {
        if (job != 0)
        {
            CloseHandle(job);
            job = 0;
        }
        if (process != 0)
        {
            WaitForSingleObject(process, 1500);
            CloseHandle(process);
            process = 0;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimits
    {
        public long ProcessTime,
            JobTime;
        public uint LimitFlags;
        public nuint MinWorkingSet,
            MaxWorkingSet;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint Priority,
            Scheduling;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimits
    {
        public BasicLimits Basic;
        public ulong ReadOps,
            WriteOps,
            OtherOps,
            ReadBytes,
            WriteBytes,
            OtherBytes;
        public nuint ProcessMemory,
            JobMemory,
            PeakProcessMemory,
            PeakJobMemory;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Startup
    {
        public uint Size;
        public string? Reserved,
            Desktop,
            Title;
        public uint X,
            Y,
            Width,
            Height,
            Columns,
            Rows,
            Fill,
            Flags;
        public ushort Show,
            ReservedSize;
        public nint ReservedPointer,
            Stdin,
            Stdout,
            Stderr;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo
    {
        public nint Process,
            Thread;
        public uint ProcessId,
            ThreadId;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint CreateJobObjectW(nint attributes, string? name);

    [DllImport("kernel32.dll")]
    private static extern bool SetInformationJobObject(
        nint job,
        int field,
        ref ExtendedLimits limits,
        uint size
    );

    [DllImport("kernel32.dll")]
    private static extern bool AssignProcessToJobObject(nint job, nint process);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool CreateProcessW(
        string executable,
        StringBuilder command,
        nint processAttributes,
        nint threadAttributes,
        bool inherit,
        uint flags,
        nint environment,
        string? directory,
        ref Startup startup,
        out ProcessInfo info
    );

    [DllImport("kernel32.dll")]
    private static extern uint ResumeThread(nint thread);

    [DllImport("kernel32.dll")]
    private static extern bool TerminateProcess(nint process, uint code);

    [DllImport("kernel32.dll")]
    private static extern bool GetExitCodeProcess(nint process, out uint code);

    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(nint handle, uint milliseconds);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(nint handle);
}
