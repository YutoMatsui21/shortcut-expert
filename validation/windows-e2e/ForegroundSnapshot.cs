using static E2EWin32;
using Point = E2EWin32.Point;

internal readonly record struct ForegroundSnapshot(nint Window, uint Process, Point? Cursor)
{
    internal static ForegroundSnapshot Capture()
    {
        nint window = GetForegroundWindow();
        GetWindowThreadProcessId(window, out uint process);
        return new(window, process, GetCursorPos(out var cursor) ? cursor : null);
    }

    internal bool IsForeground => GetForegroundWindow() == Window;

    internal string Restore()
    {
        if (InputDesktopName() != "Default")
            return "desktop-changed";
        GetWindowThreadProcessId(GetForegroundWindow(), out uint current);
        if (current != Environment.ProcessId)
            return IsForeground ? "already-restored" : "unowned-window";
        GetWindowThreadProcessId(Window, out uint existing);
        bool accepted = existing == Process && existing != 0 && SetForegroundWindow(Window);
        if (!accepted && existing == Process && existing != 0 && Neutral())
        {
            GetWindowThreadProcessId(GetForegroundWindow(), out uint owner);
            if (owner == Environment.ProcessId)
                Target.ActivateWithThread(Window, Window);
        }
        if (Cursor is { } cursor)
            SetCursorPos(cursor.X, cursor.Y);
        if (existing != Process || existing == 0)
            return "original-changed";
        if (IsForeground)
            return "immediate";
        for (int i = 0; i < 25; i++)
        {
            Thread.Sleep(10);
            if (IsForeground)
                return "asynchronous";
        }
        if (!IsWindowVisible(Window) || Cloaked(Window) || IsIconic(Window))
            return "original-hidden";
        return accepted ? "restore-changed" : "restore-denied";
    }

    internal static string? SwitchOrderProblem(nint source, params nint[] expected)
    {
        if (GetForegroundWindow() != source)
            return "switch-source-not-foreground";
        int index = 0;
        for (nint next = GetWindow(source, 2); next != 0; next = GetWindow(next, 2))
        {
            if (!AppearsInSwitcher(next))
                continue;
            if (next != expected[index++])
                return expected.Contains(next)
                    ? "switch-fixtures-out-of-order"
                    : "switch-other-window-before-fixture";
            if (index == expected.Length)
                return null;
        }
        return "switch-fixture-missing-from-order";
    }

    private static bool AppearsInSwitcher(nint window)
    {
        const long toolWindow = 0x80;
        const long appWindow = 0x40000;
        const long noActivate = 0x08000000;
        long style = GetWindowLongPtrW(window, -20);
        return IsWindowVisible(window)
            && (style & (toolWindow | noActivate)) == 0
            && !Cloaked(window)
            && (GetWindow(window, 4) == 0 || (style & appWindow) != 0);
    }
}
