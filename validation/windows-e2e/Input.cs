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
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct KeyData
    {
        public uint Key,
            Scan,
            Flags,
            Time;
        public nuint Extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Input
    {
        public uint Type;
        public InputData Data;

        internal static Input Mouse(uint flags, nuint marker) =>
            new()
            {
                Data = new()
                {
                    Mouse = new() { Flags = flags, Extra = marker },
                },
            };

        internal static Input Motion(Point point, nuint marker) =>
            new()
            {
                Data = new()
                {
                    Mouse = new()
                    {
                        X = point.X,
                        Y = point.Y,
                        Flags = 0xe001,
                        Extra = marker,
                    },
                },
            };

        internal static Input Key(ushort key, bool up, nuint marker) =>
            new()
            {
                Type = 1,
                Data = new()
                {
                    Key = new()
                    {
                        Key = key,
                        Flags = up ? 2u : 0u,
                        Extra = marker,
                    },
                },
            };
    }

    [StructLayout(LayoutKind.Explicit)]
    internal struct InputData
    {
        [FieldOffset(0)]
        public MouseInput Mouse;

        [FieldOffset(0)]
        public KeyInput Key;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MouseInput
    {
        public int X,
            Y;
        public uint Data,
            Flags,
            Time;
        public nuint Extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct KeyInput
    {
        public ushort Key,
            Scan;
        public uint Flags,
            Time;
        public nuint Extra;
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
    private static extern uint SendInput(uint count, Input[] input, int size);

    internal static uint Send(Input[] inputs) =>
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());

    [DllImport("user32.dll")]
    internal static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    internal static extern bool GetCursorPos(out Point point);

    [DllImport("user32.dll")]
    internal static extern bool GetPhysicalCursorPos(out Point point);

    [DllImport("user32.dll")]
    internal static extern nint WindowFromPhysicalPoint(Point point);

    [DllImport("user32.dll")]
    internal static extern nint GetAncestor(nint window, uint kind);

    [DllImport("user32.dll")]
    internal static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    internal static extern nint GetDesktopWindow();

    [DllImport("user32.dll")]
    internal static extern nint GetShellWindow();

    [DllImport("user32.dll")]
    internal static extern nint GetWindow(nint window, uint relationship);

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
}
