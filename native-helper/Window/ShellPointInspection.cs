using System.Runtime.InteropServices;
using static ShortcutExpert.Detection.NativeUia;
using static ShortcutExpert.Detection.ShellAutomationTree;
using Point = NativeMethods.Point;

namespace ShortcutExpert.Detection;

internal static class ShellPointInspection
{
    internal static ShellLaunchHit Read(
        nint api,
        ShellLaunchTarget target,
        ShellLaunchSurface surface
    )
    {
        using var hit = AtPoint(api, target.Point);
        var resolution = new ShellHitResolution();
        if (hit.Value == 0)
            return ReadFallback(api, target, surface, resolution);
        using var walker = Walker(api, RawView);
        return InspectParents(api, walker.Value, hit.Value, target, surface, resolution);
    }

    private static ShellLaunchHit InspectParents(
        nint api,
        nint walker,
        nint hit,
        ShellLaunchTarget target,
        ShellLaunchSurface surface,
        ShellHitResolution resolution
    )
    {
        foreach (nint node in Ancestors(walker, hit, 7))
        {
            if (!IsOwnedDesktopElement(node, target, surface))
                break;
            resolution.EnterElement();
            if (ReservedTaskbarButton(node, surface, target.Context))
                return ShellLaunchHit.Unresolved();
            var result = Inspect(node, target, surface, walker);
            if (result.Identified)
                return target.IsCurrent ? result : ShellLaunchHit.Unresolved();
            resolution.Observe(result.Stage);
            if (surface == ShellLaunchSurface.Desktop && IsActionAt(node, target.Point))
                return ShellLaunchHit.Unresolved(resolution.Stage);
        }
        return ReadFallback(api, target, surface, resolution);
    }

    private static bool IsOwnedDesktopElement(
        nint element,
        ShellLaunchTarget target,
        ShellLaunchSurface surface
    ) => surface != ShellLaunchSurface.Desktop || Owner(element) == target.Process;

    private static bool ReservedTaskbarButton(
        nint element,
        ShellLaunchSurface surface,
        ShellContextSource context
    ) =>
        surface == ShellLaunchSurface.Taskbar
        && context == ShellContextSource.None
        && (
            Id(element).StartsWith("Appid:", StringComparison.OrdinalIgnoreCase)
            || Class(element).Contains("TaskListButton", StringComparison.OrdinalIgnoreCase)
        );

    private static ShellLaunchHit ReadFallback(
        nint api,
        ShellLaunchTarget target,
        ShellLaunchSurface surface,
        ShellHitResolution resolution
    )
    {
        if (surface != ShellLaunchSurface.Desktop)
            return ShellLaunchHit.Unresolved(resolution.Stage);
        using var window = FromWindow(api, target.Root);
        if (Owner(window.Value) != target.Process)
            return ShellLaunchHit.Unresolved(resolution.Stage);
        return ReadDesktopCatalog(
            NativeTaskbarButtons.Find(api, window.Value, ListItemType),
            target,
            resolution
        );
    }

    private static ShellLaunchHit ReadDesktopCatalog(
        IEnumerable<nint> entries,
        ShellLaunchTarget target,
        ShellHitResolution resolution
    )
    {
        foreach (nint entry in entries)
        {
            if (!CatalogEntryAt(entry, target.Point) || Owner(entry) != target.Process)
                continue;
            var hit = Inspect(entry, target, ShellLaunchSurface.Desktop, 0);
            resolution.Observe(hit.Stage);
            if (hit.Item is not null && !resolution.Accept(hit))
                return ShellLaunchHit.Unresolved(ShellReadStage.Element);
            if (hit.Item is null && IsActionAt(entry, target.Point))
                return ShellLaunchHit.Unresolved(resolution.Stage);
        }
        return resolution.Complete(target);
    }

    private static bool CatalogEntryAt(nint element, Point point) =>
        Int(element, CachedEnabled) != 0
        && Int(element, CachedOffscreen) == 0
        && NativeTaskbarButtons.Bounds(element, cached: true).Contains(point.X, point.Y);

    internal static ShellLaunchHit Inspect(
        nint element,
        ShellLaunchTarget target,
        ShellLaunchSurface surface,
        nint walker
    )
    {
        if (!Enabled(element) || Offscreen(element))
            return ShellLaunchHit.Unresolved();
        var bounds = ShellAutomationTree.Rectangle(element);
        if (!bounds.Contains(target.Point.X, target.Point.Y))
            return ShellLaunchHit.Unresolved();
        int type = Type(element);
        string id = Id(element);
        if (
            surface == ShellLaunchSurface.Taskbar
            && TaskbarContext(element, type, id, target.Context) is { } context
        )
            return new(null, context);
        var label = Label(element);
        var (app, route) = Interpret(element, type, id, label, surface, target.Context, walker);
        return app is null
            ? ShellLaunchHit.Unresolved(
                ShellLaunchNames.Known(label)
                    ? ShellReadStage.RecognizedCaption
                    : ShellReadStage.Unknown
            )
            : ShellLaunchHit.Verified(
                target.Item(
                    bounds,
                    app.Value,
                    route,
                    surface == ShellLaunchSurface.Desktop && DesktopDoubleClick()
                )
            );
    }

    private static ShellContextSource? TaskbarContext(
        nint element,
        int type,
        string id,
        ShellContextSource current
    )
    {
        if (type == ButtonType && id == "StartButton")
            return ShellContextSource.StartButton;
        if (current == ShellContextSource.TaskbarBackground)
            return null;
        return Class(element) == "Taskbar.TaskbarFrameAutomationPeer"
            ? ShellContextSource.TaskbarBackground
            : ShellContextSource.None;
    }

    private static (StandardApp?, StandardAppLaunchRoute) Interpret(
        nint element,
        int type,
        string id,
        string label,
        ShellLaunchSurface surface,
        ShellContextSource context,
        nint walker
    ) =>
        surface switch
        {
            ShellLaunchSurface.Desktop when type == ListItemType => (
                ShellLaunchCatalog.Desktop(label),
                StandardAppLaunchRoute.DesktopShortcut
            ),
            ShellLaunchSurface.QuickLink when type == MenuItemType && Invokable(element) => (
                ShellLaunchCatalog.QuickLink(label),
                StandardAppLaunchRoute.StartContextClick
            ),
            ShellLaunchSurface.Taskbar or ShellLaunchSurface.TaskbarMenu => (
                TaskbarMenuApp(element, walker, type, label, context),
                StandardAppLaunchRoute.TaskbarContextClick
            ),
            ShellLaunchSurface.Search
                when type is ButtonType or ListItemType && Invokable(element) => (
                ShellLaunchNames.SearchApp(id, label, ShellLaunchNames.Registered),
                StandardAppLaunchRoute.SearchClick
            ),
            _ => default,
        };

    private static StandardApp? TaskbarMenuApp(
        nint item,
        nint walker,
        int type,
        string label,
        ShellContextSource context
    )
    {
        if (
            context != ShellContextSource.TaskbarBackground
            || type != MenuItemType
            || !IsTaskManagerCaption(label)
        )
            return null;
        using var parent = Parent(walker, item);
        if (parent.Value == 0)
            return null;
        return Children(walker, parent.Value, 16).Any(IsTaskbarSettings)
            ? StandardApp.TaskManager
            : null;
    }

    internal static bool IsTaskManagerCaption(string label) =>
        label is "Task Manager" or "タスク マネージャー";

    private static bool IsTaskbarSettings(nint element) =>
        Type(element) == MenuItemType && IsTaskbarSettingsCaption(Label(element));

    internal static bool IsTaskbarSettingsCaption(string label) =>
        label is "Taskbar settings" or "タスク バーの設定" or "タスクバーの設定";

    private static bool DesktopDoubleClick()
    {
        uint flags = 0;
        SHGetSettings(ref flags, 0x80);
        return (flags & (1u << 5)) != 0;
    }

    [DllImport("shell32.dll")]
    private static extern void SHGetSettings(ref uint flags, uint mask);
}
