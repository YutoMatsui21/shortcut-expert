using static E2EWin32;
using Point = E2EWin32.Point;

internal readonly struct ForegroundSnapshot
{
    internal nint Window { get; }
    internal uint InitialInput { get; }
    private uint Process { get; }
    private Point? Cursor { get; }

    private ForegroundSnapshot(nint window)
    {
        InitialInput = LastInputTick();
        Window = window;
        Process = Owner(window);
        Cursor = GetCursorPos(out var cursor) ? cursor : null;
    }

    internal static ForegroundSnapshot Capture() => new(GetForegroundWindow());

    private static uint Owner(nint window)
    {
        GetWindowThreadProcessId(window, out uint owner);
        return owner;
    }

    private bool OriginalExists => Process != 0 && Owner(Window) == Process;
    internal bool IsForeground => GetForegroundWindow() == Window && OriginalExists;

    internal static bool Owns(nint window) => Owner(window) == Environment.ProcessId;

    // A foreground event alone cannot prove the intended window is still
    // active at measurement. Report a category only, never a HWND or name.
    internal static string Surface(nint current, nint source, nint recipient)
    {
        if (current == 0)
            return "none";
        if (current == source)
            return "source";
        if (current == recipient)
            return "recipient";
        if (Owns(current))
            return "fixture";
        if (ShellSwitcher(current) != null)
            return "shell";
        return IsWindowVisible(current) && !Cloaked(current) ? "other-visible" : "other-hidden";
    }

    internal bool Unchanged =>
        (Window == 0 ? Standby.EmptyQueue() : IsForeground) && InitialInput == LastInputTick();

    internal bool FromDriver()
    {
        if (!OriginalExists)
            return false;
        try
        {
            using var driver = System.Diagnostics.Process.GetProcessById((int)Process);
            return Standby.IsDriver(driver) && IsForeground;
        }
        catch
        {
            return false;
        }
    }

    private static bool DriverActive => Owns(GetForegroundWindow());

    internal string Restore()
    {
        if (InputDesktopName() != "Default")
            return "desktop-changed";
        if (!DriverActive)
            return IsForeground ? "already-restored" : "unowned-window";
        if (!OriginalExists)
            return "original-changed";
        return ActivateOriginal();
    }

    private string ActivateOriginal()
    {
        bool accepted = SetForegroundWindow(Window);
        if (!accepted && CanAttach())
            Target.ActivateWithThread(Window, Window);
        if (Cursor is { } cursor)
            SetCursorPos(cursor.X, cursor.Y);
        return ConfirmForeground(accepted);
    }

    private bool CanAttach() =>
        Neutral() && DriverActive && OriginalExists && InputDesktopName() == "Default";

    private string ConfirmForeground(bool accepted)
    {
        if (IsForeground)
            return "immediate";
        if (WaitUntilActive())
            return "asynchronous";
        if (!OriginalVisible())
            return "original-hidden";
        return accepted ? "restore-changed" : "restore-denied";
    }

    private bool WaitUntilActive()
    {
        for (int i = 0; i < 25; i++)
        {
            Thread.Sleep(10);
            if (IsForeground)
                return true;
        }
        return false;
    }

    private bool OriginalVisible() =>
        IsWindowVisible(Window) && !Cloaked(Window) && !IsIconic(Window);

    private static IEnumerable<nint> SwitchCandidates(nint source)
    {
        var visited = new HashSet<nint> { source };
        for (nint next = GetWindow(source, 2); next != 0; next = GetWindow(next, 2))
        {
            if (!visited.Add(next))
                yield break;
            if (AppearsInSwitcher(next))
                yield return next;
        }
    }

    internal static string? SwitchOrderProblem(nint source, params nint[] expected)
    {
        if (GetForegroundWindow() != source)
            return "switch-source-not-foreground";
        var order = SwitchCandidates(source).Take(expected.Length).ToArray();
        if (order.SequenceEqual(expected))
            return null;
        if (order.Except(expected).Any())
            return "switch-other-window-before-fixture";
        return order.Length == expected.Length
            ? "switch-fixtures-out-of-order"
            : "switch-fixture-missing-from-order";
    }

    private static bool AppearsInSwitcher(nint window)
    {
        const long toolWindow = 0x80;
        const long noActivate = 0x08000000;
        long style = GetWindowLongPtrW(window, -20);
        return IsWindowVisible(window)
            && (style & (toolWindow | noActivate)) == 0
            && !Cloaked(window)
            && StandaloneWindow(window, style);
    }

    private static bool StandaloneWindow(nint window, long style)
    {
        const long appWindow = 0x40000;
        return GetWindow(window, 4) == 0 || (style & appWindow) != 0;
    }
}
