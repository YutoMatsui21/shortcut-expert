using System.Runtime.InteropServices;

internal static partial class E2EWin32
{
    [StructLayout(LayoutKind.Sequential)]
    internal record struct Point(int X, int Y);

    [StructLayout(LayoutKind.Sequential)]
    internal struct Rect
    {
        public int Left,
            Top,
            Right,
            Bottom;

        internal readonly bool HasArea => Right > Left && Bottom > Top;

        internal readonly bool IsNear(Rect expected, int tolerance) =>
            Math.Abs(Left - expected.Left) <= tolerance
            && Math.Abs(Top - expected.Top) <= tolerance
            && Math.Abs(Right - expected.Right) <= tolerance
            && Math.Abs(Bottom - expected.Bottom) <= tolerance;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct TitleBarInfo
    {
        public uint Size;
        public Rect Bar;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 6)]
        public uint[] State;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 6)]
        public Rect[] Bounds;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MouseData
    {
        public Point Point;
        public uint Data,
            Flags,
            Time;
        public nuint Extra;
        internal readonly bool UnmarkedInjection => Extra == 0 && (Flags & 3) == 1;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct KeyData
    {
        public uint Key,
            Scan,
            Flags,
            Time;
        public nuint Extra;
        internal readonly bool UnmarkedInjection => Extra == 0 && (Flags & 0x12) == 0x10;
        internal readonly bool Released => (Flags & 0x80) != 0;
        internal readonly int OrderedCode
        {
            get
            {
                int key = Key switch
                {
                    0xA4 or 0xA5 => 0x12,
                    0xA0 or 0xA1 => 0x10,
                    _ => (int)Key,
                };
                return Released ? -key : key;
            }
        }
    }

    internal delegate nint Hook(int code, nint message, nint data);
    internal delegate void WinEvent(
        nint hook,
        uint kind,
        nint window,
        int obj,
        int child,
        uint thread,
        uint time
    );

    [DllImport("user32.dll")]
    internal static extern nint SetWindowsHookExW(int kind, Hook hook, nint module, uint thread);

    [DllImport("user32.dll")]
    internal static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);

    [DllImport("user32.dll")]
    internal static extern bool UnhookWindowsHookEx(nint hook);

    [DllImport("user32.dll")]
    internal static extern nint SetWinEventHook(
        uint min,
        uint max,
        nint module,
        WinEvent callback,
        uint process,
        uint thread,
        uint flags
    );

    [DllImport("user32.dll")]
    internal static extern bool UnhookWinEvent(nint hook);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    internal static extern nint GetModuleHandleW(string? name);

    [DllImport("user32.dll")]
    internal static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    internal static extern bool GetCursorPos(out Point point);

    [DllImport("user32.dll")]
    internal static extern nint WindowFromPhysicalPoint(Point point);

    [DllImport("user32.dll")]
    internal static extern nint GetAncestor(nint window, uint kind);

    [DllImport("user32.dll")]
    internal static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    internal static extern nint GetWindow(nint window, uint relationship);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    internal static extern nint FindWindowW(string className, string? title);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern nint GetWindowLongPtrW(nint window, int index);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    internal static extern int SetCurrentProcessExplicitAppUserModelID(string appId);

    [DllImport("user32.dll")]
    internal static extern uint GetWindowThreadProcessId(nint window, out uint process);

    [DllImport("user32.dll")]
    internal static extern bool AttachThreadInput(uint calling, uint target, bool attach);

    [DllImport("user32.dll")]
    internal static extern bool IsIconic(nint window);

    [DllImport("user32.dll")]
    internal static extern bool ShowWindow(nint window, int command);

    [DllImport("user32.dll")]
    internal static extern bool SetForegroundWindow(nint window);

    [DllImport("user32.dll")]
    internal static extern nint SetActiveWindow(nint window);

    [DllImport("user32.dll")]
    internal static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll")]
    internal static extern bool IsZoomed(nint window);

    [DllImport("user32.dll")]
    internal static extern short GetAsyncKeyState(int key);

    [DllImport("user32.dll")]
    internal static extern bool GetWindowRect(nint window, out Rect rect);

    [DllImport("user32.dll")]
    internal static extern uint GetDpiForWindow(nint window);

    [DllImport("user32.dll")]
    internal static extern nint SendMessageW(nint window, uint message, nint wParam, nint lParam);

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    internal static extern nint ReadTitleBar(
        nint window,
        uint message,
        nint wParam,
        ref TitleBarInfo title
    );

    private static readonly int[] neutralKeys = Enum.GetValues<System.Windows.Forms.Keys>()
        .Select(key => (int)key)
        .Where(key => key is >= 1 and <= 254)
        .Distinct()
        .ToArray();

    internal static bool Neutral() => neutralKeys.All(key => GetAsyncKeyState(key) >= 0);

    // Emergency release for an observed test drag after WinApp CLI has stopped. x64 INPUT layout.
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct MouseReleaseInput
    {
        [FieldOffset(20)]
        internal uint Flags;
    }

    [DllImport("user32.dll")]
    private static extern uint SendInput(uint count, ref MouseReleaseInput input, int size);

    internal static bool ReleaseLeftButton()
    {
        var input = new MouseReleaseInput { Flags = 4 };
        return SendInput(1, ref input, Marshal.SizeOf<MouseReleaseInput>()) == 1;
    }
}
