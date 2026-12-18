using System.Runtime.InteropServices;
using static E2EWin32;
using static ShortcutExpert.Detection.NativeUia;

internal static class StartListScroll
{
    internal static async Task<bool> Page(nint window, nint foreground, Func<bool> current)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        var token = deadline.Token;
        bool Permit() =>
            !token.IsCancellationRequested && GetForegroundWindow() == foreground && current();
        return await Task.Run(() => Scroll(window, Permit), token).WaitAsync(token);
    }

    private static bool Scroll(nint window, Func<bool> permit)
    {
        using var client = Connect();
        using var root = FromWindow(client.Value, window);
        if (root.Value == 0)
            return false;
        using var list = NativeTaskbarPoint.UniqueId(client.Value, root.Value, "AppsList");
        if (list.Value == 0)
            return false;
        int result = Method<Pattern>(list.Value, 16)(list.Value, 10004, out nint pattern);
        using var scroll = new Reference(pattern);
        return result == 0
            && pattern != 0
            && Int(pattern, 10) != 0
            && permit()
            && Method<ScrollPage>(pattern, 3)(pattern, 2, 3) == 0; // NoAmount, LargeIncrement
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int Pattern(nint instance, int pattern, out nint result);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int ScrollPage(nint instance, int horizontal, int vertical);
}
