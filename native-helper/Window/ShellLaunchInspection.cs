using System.Runtime.InteropServices;
using System.Windows.Automation;
using static NativeMethods;
using static ShortcutExpert.Detection.NativeUia;
using Point = NativeMethods.Point;

namespace ShortcutExpert.Detection;

internal enum ShellContextSource
{
    None,
    StartButton,
    TaskbarBackground,
}

internal enum ShellReadStage
{
    Unknown,
    Surface,
    Element,
    RecognizedCaption,
    VerifiedItem,
}

internal sealed record ShellLaunchHit(
    ShellLaunchItem? Item,
    ShellContextSource Context,
    ShellReadStage Stage = ShellReadStage.Unknown
);

internal sealed class ShellLaunchInspection : IDisposable
{
    private readonly Reference api = Connect();
    private Reference searchApi;
    private readonly Dictionary<string, (StandardApp App, long At)> startAppCatalog = new();
    private static readonly ShellLaunchHit unknown = new(null, ShellContextSource.None);
    private const int CurrentProcess = 20;
    private const int CurrentControlType = 21;

    internal static int Run(int parent)
    {
        ShellLaunchInspection? reader = null;
        return UiaWorker.Run(
            parent,
            command =>
            {
                try
                {
                    return (reader ??= new()).ReadCommand(command);
                }
                catch (Exception)
                {
                    return unknown;
                }
            },
            () => reader?.Dispose()
        );
    }

    private ShellLaunchHit ReadCommand(string command)
    {
        var parts = command.Split(' ');
        if (
            parts is not [var x, var y, var menu]
            || !int.TryParse(x, out int px)
            || !int.TryParse(y, out int py)
            || !Enum.TryParse<ShellContextSource>(menu, out var context)
            || !Enum.IsDefined(context)
        )
            return unknown;
        return Read(new() { X = px, Y = py }, context);
    }

    internal ShellLaunchHit Read(Point point, ShellContextSource context)
    {
        nint root = GetAncestor(WindowFromPhysicalPoint(point), GA_ROOT);
        if (root == 0 || GetWindowThreadProcessId(root, out uint process) == 0)
            return unknown;
        string? cls = StandardAppWindow.WindowClass(root);
        bool shell = ShellOwned(process);
        var image = shell ? null : StandardAppWindow.Image(root);
        if (context == ShellContextSource.StartButton && (shell || ShellPopup(image)))
        {
            if (cls == "#32768" && QuickLinkMenu.Hit(root, process, point) is { } item)
                return new(item, ShellContextSource.None, ShellReadStage.VerifiedItem);
            return ReadElements(point, root, process, Surface.QuickLink, context);
        }
        if (shell && cls is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
            return ReadElements(point, root, process, Surface.Taskbar, context);
        if (shell && cls is "Progman" or "WorkerW")
            return ReadElements(point, root, process, Surface.Desktop, context);
        if (
            StandardAppWindow.Matches(
                image,
                @"SystemApps\Microsoft.Windows.StartMenuExperienceHost_cw5n1h2txyewy\StartMenuExperienceHost.exe"
            )
        )
            return ReadStartMenu(point, root, process);
        if (
            StandardAppWindow.Matches(
                image,
                @"SystemApps\MicrosoftWindows.Client.CBS_cw5n1h2txyewy\SearchHost.exe"
            )
        )
            return ReadSearch(point, root, process);
        if (context == ShellContextSource.TaskbarBackground && (shell || ShellPopup(image)))
            return ReadElements(point, root, process, Surface.TaskbarMenu, context);
        return unknown;
    }

    private ShellLaunchHit ReadSearch(Point point, nint root, uint process)
    {
        if (searchApi.Value == 0)
            searchApi = Connect(useAutomation8: true);
        using var window = FromWindow(searchApi.Value, root);
        if (window.Value == 0 || Int(window.Value, CurrentProcess) != (int)process)
            return unknown;
        Marshal.ThrowExceptionForHR(
            Method<GetWalker>(searchApi.Value, 14)(searchApi.Value, out nint controlView)
        );
        using var walker = new Reference(controlView);
        var lookup = new SearchLookup(point, root, process, controlView);
        if (!lookup.ReadChildren(window.Value, depth: 0))
            return unknown with { Stage = ShellReadStage.Element };
        return
            lookup.Hit is { } match && GetAncestor(WindowFromPhysicalPoint(point), GA_ROOT) == root
            ? match
            : unknown with
            {
                Stage = lookup.Stage,
            };
    }

    // The Search result provider can be separated from the SearchHost window
    // provider. Control-view traversal reaches its app rows when FindAll does not.
    private sealed class SearchLookup(Point point, nint root, uint process, nint walker)
    {
        private int remaining = 192;
        internal ShellLaunchHit? Hit { get; private set; }
        internal ShellReadStage Stage { get; private set; } = ShellReadStage.Surface;

        internal bool ReadChildren(nint parent, int depth)
        {
            if (depth >= 12)
                return false;
            Marshal.ThrowExceptionForHR(Method<Walk>(walker, 4)(walker, parent, out nint child));
            try
            {
                while (child != 0)
                {
                    if (--remaining < 0 || !Read(child, depth + 1))
                        return false;
                    Marshal.ThrowExceptionForHR(
                        Method<Walk>(walker, 6)(walker, child, out nint next)
                    );
                    Marshal.Release(child);
                    child = next;
                }
                return true;
            }
            finally
            {
                if (child != 0)
                    Marshal.Release(child);
            }
        }

        private bool Read(nint node, int depth)
        {
            if (Int(node, 38) != 0)
                return true;
            var bounds = Bounds(node, 43);
            if (bounds.Width > 0 && bounds.Height > 0 && !bounds.Contains(point.X, point.Y))
                return true;
            Stage = Stage < ShellReadStage.Element ? ShellReadStage.Element : Stage;
            var result = Inspect(
                node,
                point,
                root,
                process,
                Surface.Search,
                ShellContextSource.None,
                walker
            );
            if (result.Stage > Stage)
                Stage = result.Stage;
            if (result.Item is not null)
            {
                if (Hit is not null)
                    return false;
                Hit = result;
            }
            else if (IsActionAt(node, point))
                return false;
            return ReadChildren(node, depth);
        }
    }

    private ShellLaunchHit ReadStartMenu(Point point, nint root, uint process)
    {
        var stage = ShellReadStage.Surface;
        var position = new System.Windows.Point(point.X, point.Y);
        try
        {
            var surface = AutomationElement.FromHandle(root);
            var entries = surface.FindAll(
                TreeScope.Descendants,
                new OrCondition(
                    new PropertyCondition(
                        AutomationElement.ControlTypeProperty,
                        ControlType.ListItem
                    ),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button)
                )
            );
            ShellLaunchItem? confirmed = null;
            foreach (AutomationElement entry in entries)
            {
                var details = entry.Current;
                var bounds = details.BoundingRectangle;
                if (
                    details.ProcessId != (int)process
                    || details.IsOffscreen
                    || !details.IsEnabled
                    || bounds.IsEmpty
                    || bounds.Width < 1
                    || bounds.Height < 1
                    || !bounds.Contains(position)
                    || !entry.TryGetCurrentPattern(InvokePattern.Pattern, out _)
                )
                    continue;
                stage = ShellReadStage.Element;
                var app = DeclaredApp(details.AutomationId) ?? StartApp(details.Name);
                if (app is null)
                    return unknown with
                    {
                        Stage = KnownCaption(details.Name)
                            ? ShellReadStage.RecognizedCaption
                            : stage,
                    };
                if (confirmed is not null)
                    return unknown with { Stage = stage };
                confirmed = new(
                    root.ToInt64(),
                    process,
                    (int)Math.Ceiling(bounds.Left),
                    (int)Math.Ceiling(bounds.Top),
                    (int)Math.Ceiling(bounds.Right),
                    (int)Math.Ceiling(bounds.Bottom),
                    app.Value,
                    StandardAppLaunchRoute.StartClick,
                    false
                );
            }
            if (
                confirmed is not null
                && GetAncestor(WindowFromPhysicalPoint(point), GA_ROOT) == root
            )
                return new(confirmed, ShellContextSource.None, ShellReadStage.VerifiedItem);
        }
        catch (ElementNotAvailableException) { }
        catch (COMException) { }
        return unknown with { Stage = stage };
    }

    private StandardApp? StartApp(string caption)
    {
        long now = Environment.TickCount64;
        if (startAppCatalog.TryGetValue(caption, out var known) && now - known.At <= 2000)
            return known.App;
        var app = RegisteredKnownCaption(caption);
        if (app is { } confirmed)
            startAppCatalog[caption] = (confirmed, now);
        return app;
    }

    private enum Surface
    {
        Search,
        Desktop,
        Taskbar,
        TaskbarMenu,
        QuickLink,
    }

    private static bool ShellOwned(uint process) =>
        GetWindowThreadProcessId(GetShellWindow(), out uint shell) != 0 && shell == process;

    private static bool ShellPopup(string? image) =>
        StandardAppWindow.Matches(image, @"System32\ShellHost.exe")
        || StandardAppWindow.Matches(
            image,
            @"SystemApps\MicrosoftWindows.Client.Core_cw5n1h2txyewy\ShellHost.exe"
        )
        || StandardAppWindow.Matches(
            image,
            @"SystemApps\ShellExperienceHost_cw5n1h2txyewy\ShellExperienceHost.exe"
        );

    private ShellLaunchHit ReadElements(
        Point point,
        nint root,
        uint process,
        Surface surface,
        ShellContextSource context
    )
    {
        Marshal.ThrowExceptionForHR(
            Method<FromPoint>(api.Value, 7)(api.Value, point, out nint hit)
        );
        if (hit == 0)
            return ReadCatalogPoint(point, root, process, surface, context, ShellReadStage.Surface);
        Marshal.ThrowExceptionForHR(
            Method<GetWalker>(api.Value, 16)(api.Value, out nint nativeWalker)
        );
        using var walker = new Reference(nativeWalker);
        ShellReadStage stage = ShellReadStage.Surface;
        try
        {
            for (int step = 0; hit != 0 && step < 7; step++)
            {
                if (CatalogSurface(surface) && Int(hit, CurrentProcess) != (int)process)
                    break;
                if (stage == ShellReadStage.Surface)
                    stage = ShellReadStage.Element;
                if (
                    surface == Surface.Taskbar
                    && context == ShellContextSource.None
                    && (
                        Text(hit, 29).StartsWith("Appid:", StringComparison.OrdinalIgnoreCase)
                        || Text(hit, 30)
                            .Contains("TaskListButton", StringComparison.OrdinalIgnoreCase)
                    )
                )
                    return unknown;
                var result = Inspect(hit, point, root, process, surface, context, nativeWalker);
                if (result.Item is not null || result.Context != ShellContextSource.None)
                    return GetAncestor(WindowFromPhysicalPoint(point), GA_ROOT) == root
                        ? result
                        : unknown;
                if (result.Stage > stage)
                    stage = result.Stage;
                if (CatalogSurface(surface) && IsActionAt(hit, point))
                    return unknown with { Stage = stage };
                Marshal.ThrowExceptionForHR(
                    Method<Walk>(nativeWalker, 3)(nativeWalker, hit, out nint parent)
                );
                Marshal.Release(hit);
                hit = parent;
            }
            return ReadCatalogPoint(point, root, process, surface, context, stage);
        }
        finally
        {
            if (hit != 0)
                Marshal.Release(hit);
        }
    }

    private static bool CatalogSurface(Surface surface) => surface == Surface.Desktop;

    private static bool IsActionAt(nint element, Point point) =>
        Int(element, CurrentControlType) is 50007 or 50000 or 50011
        && Int(element, 28) != 0
        && Int(element, 38) == 0
        && Bounds(element, 43).Contains(point.X, point.Y)
        && Invokable(element);

    private ShellLaunchHit ReadCatalogPoint(
        Point point,
        nint root,
        uint process,
        Surface surface,
        ShellContextSource context,
        ShellReadStage stage
    )
    {
        if (!CatalogSurface(surface))
            return unknown with { Stage = stage };
        using var window = FromWindow(api.Value, root);
        if ((uint)Int(window.Value, CurrentProcess) != process)
            return unknown with { Stage = stage };
        ShellLaunchHit? resolved = null;
        foreach (nint item in NativeTaskbarButtons.Find(api.Value, window.Value, 50007))
        {
            if (!CatalogEntryAt(item, point) || Int(item, CurrentProcess) != (int)process)
                continue;
            var entry = Inspect(item, point, root, process, surface, context, 0);
            if (entry.Stage > stage)
                stage = entry.Stage;
            if (entry.Item is null)
            {
                if (IsActionAt(item, point))
                    return unknown with { Stage = stage };
                continue;
            }
            if (resolved is not null)
                return unknown with { Stage = ShellReadStage.Element };
            resolved = entry;
        }
        return resolved is not null && GetAncestor(WindowFromPhysicalPoint(point), GA_ROOT) == root
            ? resolved
            : unknown with
            {
                Stage = stage,
            };
    }

    private static bool CatalogEntryAt(nint element, Point point) =>
        Int(element, CachedEnabled) != 0
        && Int(element, CachedOffscreen) == 0
        && NativeTaskbarButtons.Bounds(element, cached: true).Contains(point.X, point.Y);

    private static ShellLaunchHit Inspect(
        nint element,
        Point point,
        nint root,
        uint process,
        Surface surface,
        ShellContextSource context,
        nint walker
    )
    {
        if (Int(element, 28) == 0 || Int(element, 38) != 0)
            return unknown;
        var bounds = Bounds(element, 43);
        if (!bounds.Contains(point.X, point.Y))
            return unknown;
        int type = Int(element, CurrentControlType);
        string id = Text(element, 29);
        if (surface == Surface.Taskbar)
        {
            if (type == 50000 && id == "StartButton")
                return new(null, ShellContextSource.StartButton);
            if (context != ShellContextSource.TaskbarBackground)
                return Text(element, 30) == "Taskbar.TaskbarFrameAutomationPeer"
                    ? new(null, ShellContextSource.TaskbarBackground)
                    : unknown;
        }
        string label = Text(element, 23);
        var (app, route) = Interpret(element, type, id, label, surface, context, walker);
        if (app is null)
            return KnownCaption(label)
                ? unknown with
                {
                    Stage = ShellReadStage.RecognizedCaption,
                }
                : unknown;
        return new(
            new(
                root.ToInt64(),
                process,
                bounds.Left,
                bounds.Top,
                bounds.Right,
                bounds.Bottom,
                app.Value,
                route,
                surface == Surface.Desktop && !SingleClick()
            ),
            ShellContextSource.None,
            ShellReadStage.VerifiedItem
        );
    }

    private static bool KnownCaption(string label) =>
        label.Split(',', StringSplitOptions.TrimEntries)[0]
            is "Settings"
                or "設定"
                or "File Explorer"
                or "エクスプローラー"
                or "Task Manager"
                or "タスク マネージャー";

    private static (StandardApp?, StandardAppLaunchRoute) Interpret(
        nint item,
        int type,
        string id,
        string label,
        Surface surface,
        ShellContextSource context,
        nint walker
    )
    {
        if (surface == Surface.Desktop && type == 50007)
            return (ShellLaunchCatalog.Desktop(label), StandardAppLaunchRoute.DesktopShortcut);
        if (surface == Surface.QuickLink && type == 50011 && Invokable(item))
            return (ShellLaunchCatalog.QuickLink(label), StandardAppLaunchRoute.StartContextClick);
        if (surface is Surface.Taskbar or Surface.TaskbarMenu)
            return (
                context == ShellContextSource.TaskbarBackground
                && type == 50011
                && label is "Task Manager" or "タスク マネージャー"
                && TaskbarSettingsSibling(item, walker)
                    ? StandardApp.TaskManager
                    : null,
                StandardAppLaunchRoute.TaskbarContextClick
            );
        if (type is not (50000 or 50007) || !Invokable(item))
            return default;
        if (surface == Surface.Search)
        {
            if (
                label.Split(',', StringSplitOptions.TrimEntries)
                is not [var name, "アプリ" or "App", ..]
            )
                return default;
            return (
                DeclaredApp(id)
                    ?? (
                        id.Contains(name, StringComparison.OrdinalIgnoreCase)
                            ? RegisteredKnownCaption(name)
                            : null
                    ),
                StandardAppLaunchRoute.SearchClick
            );
        }
        return default;
    }

    private static StandardApp? RegisteredKnownCaption(string label) =>
        KnownCaption(label) ? ShellLaunchCatalog.RegisteredApp(label) : null;

    private static StandardApp? DeclaredApp(string id) =>
        TaskbarAppClick.IdentifyButton(id) ?? TaskbarAppClick.IdentifyAppId(id);

    private static bool Invokable(nint item)
    {
        if (Method<Pattern>(item, 16)(item, 10000, out nint pattern) != 0)
            return false;
        using var reference = new Reference(pattern);
        return pattern != 0;
    }

    private static bool TaskbarSettingsSibling(nint item, nint walker)
    {
        Marshal.ThrowExceptionForHR(Method<Walk>(walker, 3)(walker, item, out nint parent));
        using var ancestor = new Reference(parent);
        if (parent == 0)
            return false;
        Marshal.ThrowExceptionForHR(Method<Walk>(walker, 4)(walker, parent, out nint child));
        try
        {
            for (int i = 0; child != 0 && i < 16; i++)
            {
                if (
                    Int(child, 21) == 50011
                    && Text(child, 23)
                        is "Taskbar settings"
                            or "タスク バーの設定"
                            or "タスクバーの設定"
                )
                    return true;
                Marshal.ThrowExceptionForHR(Method<Walk>(walker, 6)(walker, child, out nint next));
                Marshal.Release(child);
                child = next;
            }
            return false;
        }
        finally
        {
            if (child != 0)
                Marshal.Release(child);
        }
    }

    internal static bool SingleClick()
    {
        uint flags = 0;
        SHGetSettings(ref flags, 0x80);
        return (flags & (1u << 5)) == 0;
    }

    public void Dispose()
    {
        searchApi.Dispose();
        api.Dispose();
    }

    [DllImport("shell32.dll")]
    private static extern void SHGetSettings(ref uint flags, uint mask);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int FromPoint(nint client, Point point, out nint element);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int GetWalker(nint client, out nint walker);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int Walk(nint walker, nint element, out nint result);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int Pattern(nint element, int id, out nint pattern);
}
