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

    internal string? NumberProblem(nint tray, int slot, bool empty, string appId)
    {
        using var source = FromWindow(Client, tray);
        var slots = new List<(int X, int End, string Id)>();
        foreach (
            var button in ShortcutExpert.Detection.NativeTaskbarButtons.Find(Client, source.Value)
        )
        {
            string id = Text(button, CachedId);
            bool offscreen = Int(button, CachedOffscreen) != 0;
            if (!offscreen && id.Contains("Overflow", StringComparison.OrdinalIgnoreCase))
                return "taskbar-overflow";
            bool app = id.StartsWith("Appid:", StringComparison.OrdinalIgnoreCase);
            if (
                app
                != Text(button, CachedClass)
                    .Contains("TaskListButton", StringComparison.OrdinalIgnoreCase)
            )
                return "taskbar-order-unconfirmed";
            if (!app)
                continue;
            var rect = Bounds(button, CachedBounds);
            if (offscreen || Int(button, CachedEnabled) == 0 || rect.Width <= 0 || rect.Height <= 0)
                return "taskbar-order-unconfirmed";
            slots.Add((rect.Left, rect.Right, id));
        }
        slots.Sort((a, b) => a.X.CompareTo(b.X));
        if (
            slots.Count == 0
            || slots.Select(s => s.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count()
                != slots.Count
        )
            return "taskbar-order-unconfirmed";
        for (int i = 1; i < slots.Count; i++)
            if (slots[i].X < slots[i - 1].End)
                return "taskbar-order-unconfirmed";
        bool valid = empty
            ? slot == 10 && slots.Count < slot
            : slot >= 1 && slot <= slots.Count && MatchesApp(slots[slot - 1].Id, appId);
        return valid ? null : "taskbar-number-changed";
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int GetInterface(nint self, out nint result);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int ParentElement(nint walker, nint child, out nint parent);

    private bool OwnsStartPoint(nint element, string? label)
    {
        // The Windows 11 category view exposes Group/Text below the ListItem.
        if (IsStartItem(element, label))
            return true;
        Marshal.ThrowExceptionForHR(Method<GetInterface>(Client, 16)(Client, out var raw));
        using var walker = new Reference(raw);
        var up = Method<ParentElement>(raw, 3);
        Marshal.ThrowExceptionForHR(up(raw, element, out var container));
        using var group = new Reference(container);
        if (container == 0)
            return false;
        if (IsStartItem(container, label))
            return true;
        Marshal.ThrowExceptionForHR(up(raw, container, out var parent));
        using var entry = new Reference(parent);
        return parent != 0 && IsStartItem(parent, label);
    }

    private static bool IsStartItem(nint item, string? label)
    {
        if (Int(item, 28) == 0 || Int(item, 38) != 0)
            return false;
        return label == null
            ? Int(item, 21) == 50000 && ShellNode.OtherName(Text(item, 23))
            : Int(item, 21) == 50007 && Text(item, 23).Contains(label, StringComparison.Ordinal);
    }

    internal string? StartProblem(Point point, string? label, bool prepare)
    {
        var read = Method<HitTest>(Client, 11);
        Marshal.ThrowExceptionForHR(read(Client, point, pointProperties.Value, out var element));
        if (element == 0)
            return "start-point-empty";
        using var item = new Reference(element);
        if (
            !Bounds(element, CachedBounds).Contains(point.X, point.Y)
            || Int(element, CachedEnabled) == 0
            || Int(element, CachedOffscreen) != 0
        )
            return "start-point-unavailable";
        if (!OwnsStartPoint(element, label))
            return Int(element, 21) == 50026
                ? "start-group-unconfirmed"
                : "start-point-wrong-parent";
        if (prepare)
        {
            ReleasePreparedButton();
            Marshal.AddRef(element);
            preparedButton = element;
            return null;
        }
        if (preparedButton == 0)
            return "start-point-not-ready";
        Marshal.ThrowExceptionForHR(
            Method<CompareElements>(Client, 3)(Client, preparedButton, element, out int same)
        );
        return same != 0 ? null : "start-point-changed";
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
