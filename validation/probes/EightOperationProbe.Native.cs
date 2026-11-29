namespace ShortcutExpert.Validation
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Drawing;
    using System.IO;
    using System.Runtime.InteropServices;
    using System.Web.Script.Serialization;
    using System.Windows.Forms;

    partial class EightOperationProbe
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
            public int L,
                T,
                R,
                B;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct Placement
        {
            public uint Length,
                Flags,
                Show;
            public Point Min,
                Max;
            public Rect Normal;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct MouseData
        {
            public Point Point;
            public uint Data,
                Flags,
                Time;
            public UIntPtr Extra;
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

        delegate IntPtr Hook(int code, IntPtr message, IntPtr data);
        delegate void WinEvent(
            IntPtr hook,
            uint kind,
            IntPtr window,
            int obj,
            int child,
            uint thread,
            uint time
        );
        delegate int Arranged(IntPtr window);

        [DllImport("user32.dll")]
        static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        static extern IntPtr WindowFromPhysicalPoint(Point p);

        [DllImport("user32.dll")]
        static extern IntPtr GetAncestor(IntPtr w, uint flags);

        [DllImport("user32.dll")]
        static extern IntPtr SendMessageW(IntPtr w, uint m, IntPtr a, IntPtr b);

        [DllImport("user32.dll")]
        static extern IntPtr SendMessageTimeoutW(
            IntPtr w,
            uint m,
            IntPtr a,
            ref TitleInfo info,
            uint flags,
            uint timeout,
            out UIntPtr result
        );

        [DllImport("user32.dll")]
        static extern short GetAsyncKeyState(int key);

        [DllImport("user32.dll")]
        static extern bool GetWindowPlacement(IntPtr w, ref Placement p);

        [DllImport("user32.dll")]
        static extern IntPtr MonitorFromWindow(IntPtr w, uint flags);

        [DllImport("user32.dll")]
        static extern bool IsWindowVisible(IntPtr w);

        [DllImport("user32.dll")]
        static extern IntPtr SetWindowsHookExW(int id, Hook callback, IntPtr module, uint thread);

        [DllImport("user32.dll")]
        static extern bool UnhookWindowsHookEx(IntPtr h);

        [DllImport("user32.dll")]
        static extern IntPtr CallNextHookEx(IntPtr h, int code, IntPtr m, IntPtr data);

        [DllImport("user32.dll")]
        static extern IntPtr SetWinEventHook(
            uint first,
            uint last,
            IntPtr module,
            WinEvent callback,
            uint pid,
            uint tid,
            uint flags
        );

        [DllImport("user32.dll")]
        static extern bool UnhookWinEvent(IntPtr h);

        [DllImport("user32.dll")]
        static extern bool SetProcessDpiAwarenessContext(IntPtr context);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr GetModuleHandleW(string name);

        [DllImport("kernel32.dll", CharSet = CharSet.Ansi)]
        static extern IntPtr GetProcAddress(IntPtr m, string name);

        [DllImport("dwmapi.dll")]
        static extern int DwmGetWindowAttribute(IntPtr w, uint attr, out Rect rect, int size);

        [DllImport("ntdll.dll")]
        static extern int RtlGetVersion(ref OSVersion version);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct OSVersion
        {
            public uint Size,
                Major,
                Minor,
                Build,
                Platform;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string Service;
        }

        static bool Down(int key)
        {
            return GetAsyncKeyState(key) < 0;
        }
    }
}
