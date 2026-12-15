using System.Runtime.InteropServices;
using static ShortcutExpert.Detection.NativeUia;
using Point = E2EWin32.Point;

internal sealed partial class NativeTaskbarPoint : IDisposable
{
    private readonly Reference automation;
    private readonly Reference pointProperties;
    private nint Client => automation.Value;
    private nint preparedButton;

    internal NativeTaskbarPoint()
    {
        automation = Connect();
        try
        {
            pointProperties = ButtonCache(Client);
        }
        catch
        {
            automation.Dispose();
            throw;
        }
    }

    internal string? Problem(nint tray, Point point, string appId, bool prepare)
    {
        if (prepare)
        {
            ReleasePreparedButton();
            preparedButton = FindUniqueButton(tray, appId);
        }
        if (preparedButton == 0)
            return "taskbar-fixture-button-not-unique";
        var hitTest = Method<HitTest>(Client, 11); // IUIAutomation::ElementFromPointBuildCache
        Marshal.ThrowExceptionForHR(
            hitTest(Client, point, pointProperties.Value, out nint element)
        );
        if (element == 0)
            return "taskbar-native-point-no-element";
        using var item = new Reference(element);
        string cls = Text(element, CachedClass);
        if (cls == "Shell_TrayWnd")
            return "taskbar-native-point-resolved-to-root";
        Marshal.ThrowExceptionForHR(
            Method<CompareElements>(Client, 3)(Client, preparedButton, element, out int sameButton)
        );
        if (sameButton == 0)
            return "taskbar-native-point-identity-mismatch";
        return CachedButtonProblem(element, point, appId, cls);
    }

    private static string? CachedButtonProblem(nint element, Point point, string appId, string cls)
    {
        string id = Text(element, CachedId);
        if (!cls.Contains("TaskListButton", StringComparison.OrdinalIgnoreCase))
            return "taskbar-native-point-identity-mismatch";
        if (!MatchesApp(id, appId))
            return "taskbar-native-point-identity-mismatch";
        var bounds = Bounds(element, CachedBounds);
        if (Int(element, CachedEnabled) == 0 || Int(element, CachedOffscreen) != 0)
            return "taskbar-native-point-button-unavailable";
        return bounds.Contains(point.X, point.Y) ? null : "taskbar-native-point-button-unavailable";
    }

    private static bool MatchesApp(string id, string appId) =>
        id.StartsWith("Appid:", StringComparison.OrdinalIgnoreCase)
        && id.AsSpan(6).Trim().Equals(appId, StringComparison.OrdinalIgnoreCase);

    public void Dispose()
    {
        ReleasePreparedButton();
        pointProperties.Dispose();
        automation.Dispose();
    }

    private void ReleasePreparedButton()
    {
        if (preparedButton == 0)
            return;
        Marshal.Release(preparedButton);
        preparedButton = 0;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int CompareElements(nint instance, nint left, nint right, out int equal);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int HitTest(nint instance, Point point, nint cache, out nint element);
}
