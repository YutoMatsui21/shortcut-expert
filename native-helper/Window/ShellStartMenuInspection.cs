using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Automation;
using static NativeMethods;
using Rect = System.Windows.Rect;

namespace ShortcutExpert.Detection;

internal sealed class ShellStartMenuInspection
{
    private static readonly OrCondition actionable = new(
        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem),
        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button)
    );
    private readonly Dictionary<string, (StandardApp App, long At)> catalog = new();

    internal static int Run(int parent)
    {
        return UiaWorker.Run(
            parent,
            command =>
            {
                // Keep an unanswered provider isolated behind the worker deadline.
                try
                {
                    var request = JsonSerializer.Deserialize<StartMenuLaunchRequest>(command);
                    if (request is not null && ReadView(request) is { } view)
                        return view;
                }
                catch (ElementNotAvailableException) { }
                catch (COMException) { }
                catch (JsonException) { }
                return new StartMenuLaunchView(0, []);
            }
        );
    }

    internal static StartMenuLaunchView? ReadView(StartMenuLaunchRequest request)
    {
        nint root = (nint)request.Root;
        if (!StartMenuLaunchObserver.VisibleStart(root))
            return null;
        if (GetWindowThreadProcessId(root, out uint owner) == 0)
            return null;
        var entries = VisibleActions(AutomationElement.FromHandle(root), owner);
        if (entries is null || !IsWindowVisible(root))
            return null;
        using var registrations = request.IncludeOtherApps ? new RegisteredLaunchApps() : null;
        var candidates = request.CandidateAppIds?.ToHashSet(StringComparer.OrdinalIgnoreCase);
        Func<string, string, LaunchIdentity?>? identity = registrations is null
            ? null
            : (id, caption) => registrations.Start(id, caption, candidates);
        return BuildView((root, owner), entries, (request.Apps, candidates), identity);
    }

    internal static StartMenuLaunchView BuildView(
        (nint Root, uint Process) surface,
        Entry[] entries,
        (Dictionary<string, StandardApp> Apps, IReadOnlySet<string>? CandidateAppIds) catalog,
        Func<string, string, LaunchIdentity?>? findIdentity = null
    )
    {
        var actions = entries
            .Select(entry => Action(entry, catalog.Apps, findIdentity, catalog.CandidateAppIds))
            .ToArray();
        var items = actions
            .Where(action => action.App is not null || action.Identity is not null)
            .Select(action => Item(surface, action))
            .ToArray();
        return new(surface.Root.ToInt64(), items, FindOverlaps(actions))
        {
            Layout = LayoutSignature(entries),
            Actions = actions
                .Select(action => action.Stamp)
                .OfType<StartMenuActionStamp>()
                .ToArray(),
        };
    }

    private static string LayoutSignature(Entry[] entries)
    {
        // Compare snapshots from separate workers without sending unrelated captions.
        var layout = entries.Select(item => new
        {
            item.Id,
            item.Caption,
            Bounds = ToScreenRectangle(item.Bounds),
            item.IsListItem,
        });
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(layout)));
    }

    private readonly record struct StartAction(
        Rectangle Bounds,
        StandardApp? App,
        LaunchIdentity? Identity,
        StartMenuActionStamp? Stamp
    );

    private static StartAction Action(
        Entry entry,
        Dictionary<string, StandardApp> apps,
        Func<string, string, LaunchIdentity?>? findIdentity,
        IReadOnlySet<string>? candidateAppIds
    )
    {
        var standard = Identify(entry, apps);
        var identity =
            standard is null && entry.IsListItem
                ? findIdentity?.Invoke(entry.Id, entry.Caption)
                : null;
        var bounds = ToScreenRectangle(entry.Bounds);
        var stamp =
            entry.IsListItem
            && RegisteredLaunchApps.StartRegistration(entry.Id) is { } registration
            && candidateAppIds?.Contains(registration.Id) == true
                ? new StartMenuActionStamp(LayoutSignature([entry]), Area(bounds))
                : null;
        return new(bounds, standard, identity, stamp);
    }

    private static StartMenuOverlap[] FindOverlaps(StartAction[] actions) =>
        actions
            .SelectMany(
                (action, index) =>
                    action.App is not null
                    || action.Identity is not null
                    || action.Stamp is not null
                        ? actions
                            .Where((_, other) => other != index)
                            .Select(other => Rectangle.Intersect(action.Bounds, other.Bounds))
                        : []
            )
            .Where(bounds => bounds.Width > 0 && bounds.Height > 0)
            .Select(Area)
            .Distinct()
            .ToArray();

    private static StartMenuOverlap Area(Rectangle bounds) =>
        new(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom);

    private static StandardApp? Identify(Entry entry, Dictionary<string, StandardApp> apps) =>
        ShellLaunchNames.DeclaredApp(entry.Id)
        ?? RegisteredTile(entry)
        ?? (apps.TryGetValue(entry.Caption, out var app) ? app : null);

    private static StandardApp? RegisteredTile(Entry entry)
    {
        if (!entry.IsListItem)
            return null;
        bool pinned = entry.Id.StartsWith("tile-", StringComparison.Ordinal);
        string tile = pinned ? entry.Id[5..] : entry.Id;
        if (tile.Length <= 2)
            return null;
        var registered = TaskbarAppClick.IdentifyAppId(tile[2..]);
        bool standardTile =
            (tile[..2], registered)
            is
                ("P~", StandardApp.Settings)
                or
                ("W~", StandardApp.Explorer or StandardApp.TaskManager);
        if (!standardTile)
            return null;
        var caption = entry.Caption.Split(
            [',', '、', '，', '\n', '\r'],
            StringSplitOptions.TrimEntries
        );
        return
            ValidTileCaption(caption, pinned)
            && ShellLaunchNames.ExactTitle(caption[0]) == registered
            ? registered
            : null;
    }

    private static bool ValidTileCaption(string[] caption, bool pinned) =>
        caption is [_, "System" or "システム"] || pinned && caption.Length == 1;

    private static ShellLaunchItem Item((nint Root, uint Process) surface, StartAction action) =>
        new(
            surface.Root.ToInt64(),
            surface.Process,
            action.Bounds.Left,
            action.Bounds.Top,
            action.Bounds.Right,
            action.Bounds.Bottom,
            action.App,
            StandardAppLaunchRoute.StartClick,
            false
        )
        {
            Identity = action.Identity,
        };

    private static Entry[]? VisibleActions(AutomationElement surface, uint owner)
    {
        var cache = new CacheRequest();
        foreach (
            var property in new[]
            {
                AutomationElement.ProcessIdProperty,
                AutomationElement.IsOffscreenProperty,
                AutomationElement.IsEnabledProperty,
                AutomationElement.BoundingRectangleProperty,
                AutomationElement.AutomationIdProperty,
                AutomationElement.NameProperty,
                AutomationElement.ControlTypeProperty,
                AutomationElement.IsInvokePatternAvailableProperty,
            }
        )
            cache.Add(property);
        using var scope = cache.Activate();
        var visibleActions = new AndCondition(
            actionable,
            new PropertyCondition(AutomationElement.ProcessIdProperty, (int)owner),
            new PropertyCondition(AutomationElement.IsOffscreenProperty, false),
            new PropertyCondition(AutomationElement.IsEnabledProperty, true),
            new PropertyCondition(AutomationElement.IsInvokePatternAvailableProperty, true)
        );
        var entries = surface.FindAll(TreeScope.Descendants, visibleActions);
        return entries.Count <= 256
            ? entries
                .Cast<AutomationElement>()
                .Select(element => ReadEntry(element, owner))
                .OfType<Entry>()
                .ToArray()
            : null;
    }

    private static Entry? ReadEntry(AutomationElement element, uint owner)
    {
        var details = element.Cached;
        var bounds = details.BoundingRectangle;
        if (
            details.ProcessId != (int)owner
            || details.IsOffscreen
            || !details.IsEnabled
            || bounds.IsEmpty
            || bounds.Width < 1
            || bounds.Height < 1
            || element.GetCachedPropertyValue(AutomationElement.IsInvokePatternAvailableProperty)
                is not true
        )
            return null;
        return new(
            details.AutomationId,
            details.Name,
            bounds,
            details.ControlType == ControlType.ListItem
        );
    }

    internal ShellLaunchHit Read(ShellLaunchTarget target)
    {
        var resolution = new ShellHitResolution();
        try
        {
            var surface = AutomationElement.FromHandle(target.Root);
            var entries = surface.FindAll(TreeScope.Descendants, actionable);
            return ReadCandidates(target, CandidatesAt(target, entries), resolution, StartApp);
        }
        catch (ElementNotAvailableException) { }
        catch (COMException) { }
        return ShellLaunchHit.Unresolved(resolution.Stage);
    }

    internal readonly record struct Entry(
        string Id,
        string Caption,
        Rect Bounds,
        bool IsListItem = false
    );

    internal static ShellLaunchHit ReadCandidates(
        ShellLaunchTarget target,
        IEnumerable<Entry> entries,
        ShellHitResolution resolution,
        Func<string, StandardApp?> findApp
    )
    {
        foreach (var entry in entries)
        {
            resolution.EnterElement();
            var app =
                ShellLaunchNames.DeclaredApp(entry.Id)
                ?? RegisteredTile(entry)
                ?? findApp(entry.Caption);
            if (app is null)
                return ShellLaunchHit.Unresolved(
                    ShellLaunchNames.Known(entry.Caption)
                        ? ShellReadStage.RecognizedCaption
                        : resolution.Stage
                );
            var item = target.Item(
                ToScreenRectangle(entry.Bounds),
                app.Value,
                StandardAppLaunchRoute.StartClick
            );
            if (!resolution.Accept(ShellLaunchHit.Verified(item)))
                return ShellLaunchHit.Unresolved(resolution.Stage);
        }
        return resolution.Complete(target);
    }

    private static IEnumerable<Entry> CandidatesAt(
        ShellLaunchTarget target,
        AutomationElementCollection entries
    )
    {
        var position = new System.Windows.Point(target.Point.X, target.Point.Y);
        foreach (AutomationElement element in entries)
        {
            var details = element.Current;
            if (
                SelectableAt(details, target.Process, position)
                && element.TryGetCurrentPattern(InvokePattern.Pattern, out _)
            )
                yield return new(
                    details.AutomationId,
                    details.Name,
                    details.BoundingRectangle,
                    details.ControlType == ControlType.ListItem
                );
        }
    }

    private static bool SelectableAt(
        AutomationElement.AutomationElementInformation details,
        uint owner,
        System.Windows.Point position
    ) =>
        details.ProcessId == (int)owner
        && !details.IsOffscreen
        && details.IsEnabled
        && IsHit(details.BoundingRectangle, position);

    internal static bool IsHit(Rect bounds, System.Windows.Point point) =>
        !bounds.IsEmpty && bounds.Width >= 1 && bounds.Height >= 1 && bounds.Contains(point);

    internal static Rectangle ToScreenRectangle(Rect bounds) =>
        Rectangle.FromLTRB(
            (int)Math.Ceiling(bounds.Left),
            (int)Math.Ceiling(bounds.Top),
            (int)Math.Ceiling(bounds.Right),
            (int)Math.Ceiling(bounds.Bottom)
        );

    private StandardApp? StartApp(string caption)
    {
        long now = Environment.TickCount64;
        if (catalog.TryGetValue(caption, out var known) && now - known.At <= 2000)
            return known.App;
        var app = ShellLaunchNames.Registered(caption);
        if (app is { } confirmed)
            catalog[caption] = (confirmed, now);
        return app;
    }
}
