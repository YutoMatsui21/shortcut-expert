using System.Runtime.InteropServices;
using static E2EWin32;

internal sealed class Observations : IDisposable
{
    private readonly nuint marker;
    private readonly DriverCommands commands;
    private readonly Hook onMouse,
        onKey;
    private readonly WinEvent onEvent;
    private readonly nint[] events;
    private readonly nint mouse,
        keys;
    private nint target;
    private int started;
    private bool guardMotion;
    private int mouseCount,
        keyCount,
        locations,
        closes;
    internal string? Interruption { get; private set; }

    private bool Stopping => Interruption is not null || commands.Disconnected;

    internal Observations(nuint marker, DriverCommands commands)
    {
        this.marker = marker;
        this.commands = commands;
        onMouse = ObserveMouse;
        onKey = ObserveKey;
        onEvent = (_, kind, window, obj, child, _, time) =>
            ObserveWindow(kind, window, (obj, child), time);
        nint module = GetModuleHandleW(null);
        mouse = SetWindowsHookExW(14, onMouse, module, 0);
        keys = SetWindowsHookExW(13, onKey, module, 0);
        uint process = (uint)Environment.ProcessId;
        events =
        [
            SetWinEventHook(0x800b, 0x800b, 0, onEvent, process, 0, 0),
            SetWinEventHook(0x8001, 0x8003, 0, onEvent, process, 0, 0),
        ];
    }

    internal bool Active => mouse != 0 && keys != 0 && events.All(hook => hook != 0);

    internal void Begin(nint window)
    {
        target = window;
        GuardMotion();
        started = Environment.TickCount;
        mouseCount = keyCount = locations = closes = 0;
    }

    internal void GuardMotion() => guardMotion = true;

    internal void ReleaseMotionGuard() => guardMotion = false;

    internal object Report() =>
        new
        {
            mouseCount,
            keyCount,
            locations,
            closes,
        };

    private nint ObserveMouse(int code, nint message, nint data)
    {
        if (code < 0)
            return CallNextHookEx(0, code, message, data);
        if (message == 0x200 && !guardMotion)
            return CallNextHookEx(0, code, message, data);
        var input = Marshal.PtrToStructure<MouseData>(data);
        if (!AcceptMouse(message, input))
            return 1;
        if (message != 0x200)
            mouseCount = Math.Min(100, mouseCount + 1);
        return CallNextHookEx(0, code, message, data);
    }

    private bool AcceptMouse(nint message, MouseData input)
    {
        if (input.Extra == marker && (input.Flags & 3) == 1)
            return !Stopping || message is 0x202 or 0x205;
        Interruption ??= MouseInterruption(message, input);
        return false;
    }

    private nint ObserveKey(int code, nint message, nint data)
    {
        if (code < 0)
            return CallNextHookEx(0, code, message, data);
        var input = Marshal.PtrToStructure<KeyData>(data);
        if (!Accept(input.Extra, input.Flags & 0x12, 0x10, "unexpected-key-input"))
            return 1;
        if (Stopping && (input.Flags & 0x80) == 0)
            return 1;
        keyCount = Math.Min(100, keyCount + 1);
        return CallNextHookEx(0, code, message, data);
    }

    private bool Accept(nuint extra, uint flags, uint injected, string reason)
    {
        if (extra == marker && flags == injected)
            return true;
        Interruption ??= reason;
        return false;
    }

    private static string MouseInterruption(nint message, MouseData input)
    {
        if ((input.Flags & 2) != 0)
            return "lower-integrity-mouse-input";
        if ((input.Flags & 1) != 0)
            return input.Extra == 0
                ? "injected-mouse-marker-absent"
                : "injected-mouse-marker-mismatch";
        return UnmarkedMouse(message);
    }

    private static string UnmarkedMouse(nint message) =>
        message switch
        {
            0x201 or 0x204 or 0x207 or 0x20b => "unmarked-mouse-press",
            0x202 or 0x205 or 0x208 or 0x20c => "unmarked-mouse-release",
            0x20a or 0x20e => "unmarked-mouse-wheel",
            _ => "unmarked-mouse-message",
        };

    private void ObserveWindow(uint kind, nint window, (int Object, int Child) source, uint time)
    {
        if (window != target || source != (0, 0))
            return;
        if (unchecked((int)time - started) < 0)
            return;
        if (kind == 0x800b)
            locations = Math.Min(100, locations + 1);
        if (kind is 0x8001 or 0x8003)
            closes = Math.Min(100, closes + 1);
    }

    public void Dispose()
    {
        if (mouse != 0)
            UnhookWindowsHookEx(mouse);
        if (keys != 0)
            UnhookWindowsHookEx(keys);
        foreach (nint hook in events)
            if (hook != 0)
                UnhookWinEvent(hook);
    }
}
