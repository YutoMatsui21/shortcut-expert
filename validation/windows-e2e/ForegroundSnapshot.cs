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

    internal void Restore()
    {
        if (InputDesktopName() != "Default")
            return;
        GetWindowThreadProcessId(GetForegroundWindow(), out uint current);
        if (current != Environment.ProcessId)
            return;
        GetWindowThreadProcessId(Window, out uint existing);
        if (existing == Process && existing != 0)
            Target.Activate(Window);
        if (Cursor is { } cursor)
            SetCursorPos(cursor.X, cursor.Y);
    }

    internal static bool SwitchPair(nint source, nint expected)
    {
        if (GetForegroundWindow() != source)
            return false;
        for (nint next = GetWindow(source, 2); next != 0; next = GetWindow(next, 2))
        {
            if (IsWindowVisible(next))
                return next == expected;
        }
        return false;
    }
}
