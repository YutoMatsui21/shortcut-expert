namespace ShortcutExpert.Validation
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Drawing;
    using System.IO;
    using System.Runtime.InteropServices;
    using System.Text;
    using System.Web.Script.Serialization;
    using System.Windows.Forms;
    using Microsoft.Win32;
    using PointDrawing = System.Drawing.Point;

    partial class SnapInvocationProbe
    {
        [StructLayout(LayoutKind.Sequential)]
        struct Point
        {
            public int X,
                Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct Rect
        {
            public int Left,
                Top,
                Right,
                Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct TitleInfo
        {
            public uint Size;
            public Rect Bar;

            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 6)]
            public uint[] State;

            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 6)]
            public Rect[] Bounds;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct KeyData
        {
            public uint Key,
                Scan,
                Flags,
                Time;
            public UIntPtr Extra;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct OsVersion
        {
            public uint Size,
                Major,
                Minor,
                Build,
                Platform;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string ServicePack;
        }

        delegate IntPtr HookProc(int code, IntPtr message, IntPtr data);

        [DllImport("user32.dll")]
        static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        static extern bool GetCursorPos(out Point point);

        [DllImport("user32.dll")]
        static extern bool GetPhysicalCursorPos(out Point point);

        [DllImport("user32.dll")]
        static extern bool GetWindowRect(IntPtr window, out Rect rect);

        [DllImport("user32.dll")]
        static extern IntPtr WindowFromPoint(Point point);

        [DllImport("user32.dll")]
        static extern IntPtr GetAncestor(IntPtr window, uint flag);

        [DllImport("user32.dll")]
        static extern IntPtr GetShellWindow();

        [DllImport("user32.dll")]
        static extern IntPtr GetDesktopWindow();

        [DllImport("user32.dll")]
        static extern bool IsWindowVisible(IntPtr window);

        [DllImport("user32.dll")]
        static extern bool IsIconic(IntPtr window);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
        static extern int GetStyle(IntPtr window, int index);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int GetClassName(IntPtr window, StringBuilder name, int count);

        [DllImport("user32.dll")]
        static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);

        [DllImport("user32.dll", SetLastError = true)]
        static extern IntPtr SendMessageTimeoutW(
            IntPtr window,
            uint message,
            IntPtr wp,
            IntPtr lp,
            uint flags,
            uint timeout,
            out UIntPtr result
        );

        [DllImport("user32.dll", SetLastError = true)]
        static extern bool SystemParametersInfoW(
            uint action,
            uint param,
            out int value,
            uint flags
        );

        [DllImport("user32.dll", SetLastError = true)]
        static extern IntPtr SetWindowsHookExW(
            int id,
            HookProc callback,
            IntPtr module,
            uint thread
        );

        [DllImport("user32.dll")]
        static extern bool UnhookWindowsHookEx(IntPtr hook);

        [DllImport("user32.dll")]
        static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);

        [DllImport("user32.dll")]
        static extern short GetAsyncKeyState(int key);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr GetModuleHandleW(string module);

        [DllImport("kernel32.dll", EntryPoint = "SetLastError")]
        static extern void ClearLastError(uint error);

        [DllImport("ntdll.dll")]
        static extern int RtlGetVersion(ref OsVersion version);

        [DllImport("user32.dll")]
        static extern bool SetProcessDpiAwarenessContext(IntPtr context);

        [DllImport("user32.dll")]
        static extern IntPtr GetThreadDpiAwarenessContext();

        [DllImport("user32.dll")]
        static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);

        [DllImport("user32.dll")]
        static extern IntPtr GetWindowDpiAwarenessContext(IntPtr window);

        [DllImport("user32.dll")]
        static extern int GetAwarenessFromDpiAwarenessContext(IntPtr context);

        [DllImport("user32.dll")]
        static extern uint GetDpiForWindow(IntPtr window);

        [DllImport("user32.dll")]
        static extern bool PhysicalToLogicalPointForPerMonitorDPI(IntPtr window, ref Point point);

        static bool Query(IntPtr window, uint message, IntPtr data, out UIntPtr result)
        {
            long before = Clock.ElapsedMilliseconds;
            ClearLastError(0);
            IntPtr success = SendMessageTimeoutW(
                window,
                message,
                IntPtr.Zero,
                data,
                0x22,
                30,
                out result
            );
            int error = Marshal.GetLastWin32Error();
            long elapsed = Clock.ElapsedMilliseconds - before;
            maxQueryMs = Math.Max(maxQueryMs, elapsed);
            if (success != IntPtr.Zero)
                return true;
            Increment(
                QueryFailures,
                Category(window) + ":" + (message == 0x84 ? "hit" : "title") + ":error=" + error
            );
            return false;
        }

        static bool ReadTitle(IntPtr window, out TitleInfo info)
        {
            info = new TitleInfo
            {
                Size = (uint)Marshal.SizeOf(typeof(TitleInfo)),
                State = new uint[6],
                Bounds = new Rect[6],
            };
            IntPtr memory = Marshal.AllocHGlobal((int)info.Size);
            try
            {
                Marshal.StructureToPtr(info, memory, false);
                UIntPtr ignored;
                if (!Query(window, 0x33f, memory, out ignored))
                    return false;
                info = (TitleInfo)Marshal.PtrToStructure(memory, typeof(TitleInfo));
                return true;
            }
            finally
            {
                Marshal.FreeHGlobal(memory);
            }
        }
    }
}
