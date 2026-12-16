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

        internal readonly bool Contains(Point point) =>
            point.X >= Left && point.X < Right && point.Y >= Top && point.Y < Bottom;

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
        internal readonly int SideKey =>
            Key switch
            {
                0x10 => Scan == 0x36 ? 0xA1 : 0xA0,
                0x11 => (Flags & 1) != 0 ? 0xA3 : 0xA2,
                0x12 => (Flags & 1) != 0 ? 0xA5 : 0xA4,
                _ => (int)Key,
            };

        internal readonly int OrderedCode
        {
            get
            {
                int key = Key switch
                {
                    0xA4 or 0xA5 => 0x12,
                    0xA0 or 0xA1 => 0x10,
                    0xA2 or 0xA3 => 0x11,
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
    internal static extern nint FindWindowW(string? className, string? title);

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
    internal static extern nint MonitorFromWindow(nint window, uint flags);

    [DllImport("user32.dll")]
    internal static extern uint GetDpiForWindow(nint window);

    [DllImport("user32.dll")]
    internal static extern nint SendMessageW(nint window, uint message, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern nint SendMessageTimeoutW(
        nint window,
        uint message,
        nuint wParam,
        nint lParam,
        uint flags,
        uint milliseconds,
        out nuint result
    );

    internal static bool Responsive(nint window)
    {
        const uint abortIfHungOrExited = 0x2 | 0x20;
        // WM_NULL. Do not join an unresponsive shell thread's input queue.
        return SendMessageTimeoutW(window, 0, 0, 0, abortIfHungOrExited, 40, out _) != 0;
    }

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

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInput
    {
        public uint Size,
            Tick;
    }

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LastInput info);

    // Only compare for equality during a quiet interval. Windows does not
    // guarantee monotonic input times. Do not report or persist this value.
    internal static uint LastInputTick()
    {
        var info = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() };
        if (!GetLastInputInfo(ref info))
            throw new InvalidOperationException();
        return info.Tick;
    }

    internal static bool OnlyLeftAlt() =>
        GetAsyncKeyState(0xA4) < 0
        && neutralKeys.All(key => key is 0x12 or 0xA4 || GetAsyncKeyState(key) >= 0);

    internal static bool Neutral() => neutralKeys.All(key => GetAsyncKeyState(key) >= 0);

    internal static string? NonNeutralInputIssue(Func<int, short> readKey)
    {
        int[] down = neutralKeys.Where(key => readKey(key) < 0).ToArray();
        if (down.Length == 0)
            return null;
        return down.All(key => key is >= 0xB0 and <= 0xB3)
            ? "input-media-key-not-neutral"
            : "input-not-neutral";
    }

    internal static bool TestInputReadiness() =>
        NonNeutralInputIssue(_ => 0) is null
        && NonNeutralInputIssue(key => key == 0xB3 ? (short)-1 : (short)0)
            == "input-media-key-not-neutral"
        && NonNeutralInputIssue(key => key is 0xB3 or 0x5B ? (short)-1 : (short)0)
            == "input-not-neutral"
        && NonNeutralInputIssue(key => key == 1 ? (short)-1 : (short)0) == "input-not-neutral";

    // Emergency release for an observed test button after WinApp CLI has stopped. x64 INPUT layout.
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct MouseReleaseInput
    {
        [FieldOffset(8)]
        internal int X;

        [FieldOffset(12)]
        internal int Y;

        [FieldOffset(20)]
        internal uint Flags;

        [FieldOffset(32)]
        internal nuint Extra;
    }

    [DllImport("user32.dll")]
    private static extern uint SendInput(uint count, ref MouseReleaseInput input, int size);

    internal static bool SendButtonRelease(int button, nuint tag)
    {
        var input = new MouseReleaseInput { Flags = button == 1 ? 4u : 16u, Extra = tag };
        return SendInput(1, ref input, Marshal.SizeOf<MouseReleaseInput>()) == 1;
    }

    internal static bool SendPointer(Point? point, uint flags)
    {
        var packet = new MouseReleaseInput { Flags = flags };
        if (point is { } target)
        {
            var area = System.Windows.Forms.SystemInformation.VirtualScreen;
            if (!area.Contains(target.X, target.Y))
                return false;
            packet.X = AbsoluteCoordinate(target.X - area.Left, area.Width);
            packet.Y = AbsoluteCoordinate(target.Y - area.Top, area.Height);
            packet.Flags |= 0xc001; // MOVE | VIRTUALDESK | ABSOLUTE
        }
        return SendInput(1, ref packet, Marshal.SizeOf<MouseReleaseInput>()) == 1;
    }

    private static int AbsoluteCoordinate(int value, int length) =>
        (int)((value * 65536L + length / 2L) / length);

    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct KeyboardInput
    {
        [FieldOffset(0)]
        internal uint Type;

        [FieldOffset(8)]
        internal ushort Key;

        [FieldOffset(12)]
        internal uint Flags;

        [FieldOffset(24)]
        internal nuint Extra;
    }

    [DllImport("user32.dll", EntryPoint = "SendInput")]
    private static extern uint SendKeys(uint count, KeyboardInput[] input, int size);

    internal static int SendKeySequence(IEnumerable<int> sequence)
    {
        var inputs = sequence
            .Select(key => new KeyboardInput
            {
                Type = 1,
                Key = (ushort)Math.Abs(key),
                Flags = KeyFlags(key),
            })
            .ToArray();
        return (int)SendKeys((uint)inputs.Length, inputs, Marshal.SizeOf<KeyboardInput>());
    }

    internal static bool SendRecoveryRelease(int key, nuint tag)
    {
        var release = new KeyboardInput
        {
            Type = 1,
            Key = (ushort)key,
            Flags = KeyFlags(-key),
            Extra = tag,
        };
        return SendKeys(1, [release], Marshal.SizeOf<KeyboardInput>()) == 1;
    }

    private static uint KeyFlags(int key) =>
        (key < 0 ? 2u : 0u) | (Math.Abs(key) is 0x5B or >= 0x25 and <= 0x28 ? 1u : 0u);

    [DllImport("user32.dll")]
    internal static extern nint GetShellWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetClassNameW(
        nint window,
        System.Text.StringBuilder name,
        int capacity
    );

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(
        nint window,
        uint attribute,
        out uint value,
        uint bytes
    );

    internal static uint? CloakReason(nint window) =>
        DwmGetWindowAttribute(window, 14, out uint value, 4) == 0 ? value : null;

    internal static bool Cloaked(nint window) => CloakReason(window) is > 0;

    internal static string? ShellSwitcher(nint window)
    {
        GetWindowThreadProcessId(window, out uint owner);
        GetWindowThreadProcessId(GetShellWindow(), out uint shell);
        if (owner == 0 || owner != shell)
            return null;
        var name = new System.Text.StringBuilder(80);
        GetClassNameW(window, name, name.Capacity);
        string value = name.ToString();
        return
            value
                is "MultitaskingViewFrame"
                    or "XamlExplorerHostIslandWindow"
                    or "ForegroundStaging"
            ? value
            : null;
    }
}
