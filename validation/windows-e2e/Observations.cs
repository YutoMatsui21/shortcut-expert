using System.Runtime.InteropServices;
using static E2EWin32;
using Point = E2EWin32.Point;

internal sealed class Observations : IDisposable
{
    private readonly Hook onMouse,
        onKey;
    private readonly WinEvent onEvent;
    private readonly nint[] events;
    private nint mouse,
        keys;
    private nint target,
        alternate;
    private Point? point;
    private int started,
        mouseCount,
        keyCount,
        locations,
        closes,
        switches;
    private int[] expectedMouse = [],
        expectedKeys = [];
    private bool injecting;
    private bool drag;
    internal string? Interruption { get; private set; }

    internal Observations()
    {
        onMouse = ObserveMouse;
        onKey = ObserveKey;
        onEvent = (_, kind, window, obj, child, _, time) =>
            ObserveWindow(kind, window, obj, child, time);
        uint process = (uint)Environment.ProcessId;
        events =
        [
            SetWinEventHook(0x800b, 0x800b, 0, onEvent, process, 0, 0),
            SetWinEventHook(0x8001, 0x8003, 0, onEvent, process, 0, 0),
            SetWinEventHook(3, 3, 0, onEvent, process, 0, 0),
        ];
    }

    internal bool Active => events.All(hook => hook != 0);

    internal bool Begin(
        nint window,
        nint switchTarget,
        FixtureAction action,
        Point? click,
        int slot
    )
    {
        // Install after the product arms, so the verifier observes the chain before the product.
        StopMonitoring();
        nint module = GetModuleHandleW(null);
        mouse = SetWindowsHookExW(14, onMouse, module, 0);
        keys = SetWindowsHookExW(13, onKey, module, 0);
        if (mouse == 0 || keys == 0)
            return false;
        target = window;
        alternate = switchTarget;
        point = click;
        started = Environment.TickCount;
        mouseCount = keyCount = locations = closes = switches = 0;
        drag = action == FixtureAction.QuarterLeft;
        expectedMouse = action switch
        {
            FixtureAction.Maximize or FixtureAction.QuarterLeft => [0x201, 0x202],
            FixtureAction.Right => [0x204, 0x205],
            FixtureAction.Double => [0x201, 0x202, 0x201, 0x202],
            _ => [],
        };
        expectedKeys = action switch
        {
            FixtureAction.Close => [0x12, 0x73, -0x73, -0x12],
            FixtureAction.Switch => [0x12, 0x09, -0x09, -0x12],
            FixtureAction.Restore => [0x5b, 0x28, -0x28, -0x5b],
            FixtureAction.SnapLeft => [0x5b, 0x25, -0x25, -0x5b],
            FixtureAction.SnapRight => [0x5b, 0x27, -0x27, -0x5b],
            FixtureAction.MoveRight => [0x5b, 0x10, 0x27, -0x27, -0x10, -0x5b],
            FixtureAction.Taskbar => [0x5b, 0x30 + slot % 10, -(0x30 + slot % 10), -0x5b],
            _ => [],
        };
        injecting = true;
        return true;
    }

    internal void StopInput() => injecting = false;

    internal bool InputComplete =>
        mouseCount == expectedMouse.Length && keyCount == expectedKeys.Length;

    internal void StopMonitoring()
    {
        target = 0;
        if (mouse != 0)
            UnhookWindowsHookEx(mouse);
        if (keys != 0)
            UnhookWindowsHookEx(keys);
        mouse = keys = 0;
    }

    internal object Report() =>
        new
        {
            mouseCount,
            keyCount,
            locations,
            closes,
            switches,
        };

    private nint ObserveMouse(int code, nint message, nint data)
    {
        if (code >= 0 && target != 0)
        {
            var input = Marshal.PtrToStructure<MouseData>(data);
            bool expectedPoint =
                point is { } click
                && Math.Abs(input.Point.X - click.X) <= 1
                && Math.Abs(input.Point.Y - click.Y) <= 1;
            // WinApp positions the cursor with SetCursorPos, which may have no injected flag.
            if (message == 0x200)
            {
                bool dragMove = drag && input.Extra == 0 && (input.Flags & 3) == 1;
                if (!injecting || !(expectedPoint || dragMove))
                    Interruption ??= "unexpected-pointer-motion";
            }
            else if (injecting && input.Extra == 0 && (input.Flags & 3) == 1)
            {
                bool press = message is 0x201 or 0x204;
                bool hitsFixture =
                    !press
                    || (
                        GetForegroundWindow() == target
                        && expectedPoint
                        && GetAncestor(WindowFromPhysicalPoint(input.Point), 2) == target
                    );
                if (
                    mouseCount < expectedMouse.Length
                    && message == expectedMouse[mouseCount]
                    && hitsFixture
                    && Interruption is null
                )
                    mouseCount++;
                else
                {
                    Interruption ??= "unexpected-mouse-injection";
                    if (press)
                        return 1;
                }
            }
            else
                Interruption ??= "unexpected-mouse-input";
        }
        return CallNextHookEx(0, code, message, data);
    }

    private nint ObserveKey(int code, nint message, nint data)
    {
        if (code >= 0 && target != 0)
        {
            var input = Marshal.PtrToStructure<KeyData>(data);
            if (injecting && input.Extra == 0 && (input.Flags & 0x12) == 0x10)
            {
                int key = input.Key switch
                {
                    0xA4 or 0xA5 => 0x12,
                    0xA0 or 0xA1 => 0x10,
                    _ => (int)input.Key,
                };
                bool release = (input.Flags & 0x80) != 0;
                if (
                    keyCount < expectedKeys.Length
                    && (release ? -key : key) == expectedKeys[keyCount]
                    && (release || GetForegroundWindow() == target)
                    && Interruption is null
                )
                    keyCount++;
                else
                {
                    Interruption ??= "unexpected-key-injection";
                    if (!release)
                        return 1;
                }
            }
            else
                Interruption ??= "unexpected-key-input";
        }
        return CallNextHookEx(0, code, message, data);
    }

    private void ObserveWindow(uint kind, nint window, int obj, int child, uint time)
    {
        if (target == 0 || obj != 0 || child != 0 || unchecked((int)time - started) < 0)
            return;
        if (kind == 3 && window == alternate)
            switches = Math.Min(100, switches + 1);
        if (window != target)
            return;
        if (kind == 0x800b)
            locations = Math.Min(100, locations + 1);
        if (kind is 0x8001 or 0x8003)
            closes = Math.Min(100, closes + 1);
    }

    public void Dispose()
    {
        StopMonitoring();
        foreach (nint hook in events)
            if (hook != 0)
                UnhookWinEvent(hook);
    }
}
