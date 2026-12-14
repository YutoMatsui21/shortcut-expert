using System.Runtime.InteropServices;
using Point = E2EWin32.Point;
using Rect = E2EWin32.Rect;

internal sealed partial class NativeTaskbarPoint : IDisposable
{
    private static readonly Guid AutomationClass = new("FF48DBA4-60EF-4201-AA87-54103EEF594E");
    private static readonly Guid AutomationInterface = new("30CBE57D-D9D0-452A-AB13-7AC5AC4825EE");

    private readonly nint client;
    private readonly nint pointProperties;
    private nint preparedButton;

    internal NativeTaskbarPoint()
    {
        Marshal.ThrowExceptionForHR(
            CoCreateInstance(AutomationClass, 0, 1, AutomationInterface, out client)
        );
        try
        {
            Marshal.ThrowExceptionForHR(
                Method<CreateCondition>(client, 20)(client, out pointProperties)
            ); // CreateCacheRequest
            var add = Method<AddProperty>(pointProperties, 3);
            // BoundingRectangle, IsEnabled, AutomationId, ClassName, IsOffscreen.
            foreach (int property in new[] { 30001, 30010, 30011, 30012, 30022 })
                Marshal.ThrowExceptionForHR(add(pointProperties, property));
        }
        catch
        {
            if (pointProperties != 0)
                Marshal.Release(pointProperties);
            Marshal.Release(client);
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
        var hitTest = Method<HitTest>(client, 11); // IUIAutomation::ElementFromPointBuildCache
        Marshal.ThrowExceptionForHR(hitTest(client, point, pointProperties, out nint element));
        if (element == 0)
            return "taskbar-native-point-no-element";
        using var item = new ComReference(element);
        string cls = Property(element, 62); // IUIAutomationElement::get_CachedClassName
        if (cls == "Shell_TrayWnd")
            return "taskbar-native-point-resolved-to-root";
        Marshal.ThrowExceptionForHR(
            Method<CompareElements>(client, 3)(client, preparedButton, element, out int sameButton)
        );
        if (sameButton == 0)
            return "taskbar-native-point-identity-mismatch";
        return CachedButtonProblem(element, point, appId, cls);
    }

    private static string? CachedButtonProblem(nint element, Point point, string appId, string cls)
    {
        string id = Property(element, 61); // IUIAutomationElement::get_CachedAutomationId
        if (!cls.Contains("TaskListButton", StringComparison.OrdinalIgnoreCase))
            return "taskbar-native-point-identity-mismatch";
        if (!MatchesApp(id, appId))
            return "taskbar-native-point-identity-mismatch";
        Rect rect = Bounds(element, 75); // get_CachedBoundingRectangle
        var bounds = System.Drawing.Rectangle.FromLTRB(
            rect.Left,
            rect.Top,
            rect.Right,
            rect.Bottom
        );
        if (!Flag(element, 60) || Flag(element, 70)) // get_CachedIsEnabled and get_CachedIsOffscreen
            return "taskbar-native-point-button-unavailable";
        return bounds.Contains(point.X, point.Y) ? null : "taskbar-native-point-button-unavailable";
    }

    private static bool MatchesApp(string id, string appId) =>
        id.StartsWith("Appid:", StringComparison.OrdinalIgnoreCase)
        && id.AsSpan(6).Trim().Equals(appId, StringComparison.OrdinalIgnoreCase);

    public void Dispose()
    {
        ReleasePreparedButton();
        Marshal.Release(pointProperties);
        Marshal.Release(client);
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

    private static string Property(nint element, int slot)
    {
        Marshal.ThrowExceptionForHR(Method<ReadString>(element, slot)(element, out nint value));
        try
        {
            return value == 0 ? "" : Marshal.PtrToStringBSTR(value);
        }
        finally
        {
            Marshal.FreeBSTR(value);
        }
    }

    private static bool Flag(nint element, int slot)
    {
        Marshal.ThrowExceptionForHR(Method<ReadBool>(element, slot)(element, out int value));
        return value != 0;
    }

    private static T Method<T>(nint instance, int slot)
        where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(
            Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance), slot * IntPtr.Size)
        );

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int HitTest(nint instance, Point point, nint cache, out nint element);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int AddProperty(nint instance, int propertyId);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int ReadString(nint instance, out nint value);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int ReadBool(nint instance, out int value);

    [DllImport("ole32.dll")]
    private static extern int CoCreateInstance(
        in Guid clsid,
        nint outer,
        uint context,
        in Guid iid,
        out nint instance
    );
}
