using System.IO;
using System.Text.RegularExpressions;
using static ShortcutExpert.Detection.LaunchShellLink;

namespace ShortcutExpert.Detection;

internal static partial class ShellLaunchCatalog
{
    private readonly record struct CatalogMatch(bool Found, string? Value)
    {
        internal static CatalogMatch Rejected => new(true, null);
    }

    internal static StandardApp? RegisteredApp(string label)
    {
        var match = ReadFolder("shell:AppsFolder", label, 1024, AppId);
        if (match.Found)
            return match.Value is { } id ? TaskbarAppClick.IdentifyAppId(id) : null;
        // The Settings package is not always listed in AppsFolder.
        return IsSettingsLabel(label) && QuickLink(label) == StandardApp.Settings
            ? StandardApp.Settings
            : null;
    }

    internal static int RunStartWorker(int parent) => UiaWorker.Run(parent, _ => StartApps());

    private static Dictionary<string, StandardApp> StartApps()
    {
        object? shell = null,
            folder = null;
        try
        {
            shell = Create("Shell.Application");
            folder = ((dynamic)shell).NameSpace("shell:AppsFolder");
            if (folder is null)
                return new();
            var names = ReadAppNames(folder, ShellLaunchNames.Known);
            return names is null ? new() : BuildStartCatalog(names, QuickLink);
        }
        finally
        {
            Release(folder);
            Release(shell);
        }
    }

    internal static Dictionary<string, string?>? ReadAppNames(
        object folder,
        Func<string, bool>? include = null
    )
    {
        object? items = ((dynamic)folder).Items();
        try
        {
            return AppNames(items!, include);
        }
        finally
        {
            Release(items);
        }
    }

    private static Dictionary<string, string?>? AppNames(object items, Func<string, bool>? include)
    {
        var names = new Dictionary<string, string?>();
        int count = 0;
        foreach (object entry in (dynamic)items)
        {
            try
            {
                if (++count > 1024)
                    return null;
                AddAppName(names, entry, include);
            }
            finally
            {
                Release(entry);
            }
        }
        return names;
    }

    private static void AddAppName(
        Dictionary<string, string?> names,
        object entry,
        Func<string, bool>? include
    )
    {
        if (((dynamic)entry).Name is not string name)
            return;
        if (include?.Invoke(name) != false)
            names[name] = names.ContainsKey(name) ? null : AppId(entry);
    }

    internal static Dictionary<string, StandardApp> BuildStartCatalog(
        Dictionary<string, string?> names,
        Func<string, StandardApp?> quickLink
    )
    {
        var catalog = VerifiedStartNames(names);
        foreach (string settings in new[] { "設定", "Settings" })
            if (!names.ContainsKey(settings) && quickLink(settings) == StandardApp.Settings)
                catalog.Add(settings, StandardApp.Settings);
        return catalog;
    }

    private static Dictionary<string, StandardApp> VerifiedStartNames(
        Dictionary<string, string?> names
    ) =>
        names
            .Where(entry => entry.Value is not null)
            .Select(entry => (entry.Key, App: TaskbarAppClick.IdentifyAppId(entry.Value!)))
            .Where(entry => entry.App.HasValue)
            .ToDictionary(entry => entry.Key, entry => entry.App!.Value);

    internal static StandardApp? Desktop(string label) => DesktopInFolder(label, 0);

    internal static StandardApp? Desktop(string label, string directory) =>
        DesktopInFolder(label, directory);

    private static StandardApp? DesktopInFolder(string label, object folder)
    {
        if (ReadFolder(folder, label, 512, DesktopShortcut).Value is not { } path)
            return null;
        return IdentifyShortcut(path, label, quickLink: false);
    }

    private static CatalogMatch ReadFolder(
        object key,
        string label,
        int limit,
        Func<object, string?> readValue
    )
    {
        object? shell = null,
            folder = null,
            items = null;
        try
        {
            shell = Create("Shell.Application");
            folder = ((dynamic)shell).NameSpace((dynamic)key);
            if (folder is null)
                return CatalogMatch.Rejected;
            items = ((dynamic)folder).Items();
            return FindExact(items!, label, limit, readValue);
        }
        finally
        {
            Release(items);
            Release(folder);
            Release(shell);
        }
    }

    private static CatalogMatch FindExact(
        object items,
        string label,
        int limit,
        Func<object, string?> readValue
    )
    {
        var match = new CatalogMatch(false, null);
        int count = 0;
        foreach (object entry in (dynamic)items)
        {
            try
            {
                if (++count > limit)
                    return CatalogMatch.Rejected;
                if (((dynamic)entry).Name is not string name || name != label)
                    continue;
                if (match.Found || readValue(entry) is not { } value)
                    return CatalogMatch.Rejected;
                match = new(true, value);
            }
            finally
            {
                Release(entry);
            }
        }
        return match;
    }

    private static string? AppId(object entry) => ((dynamic)entry).Path as string;

    private static string? DesktopShortcut(object entry)
    {
        dynamic item = entry;
        return item.IsFileSystem == true && item.IsFolder != true && item.IsLink == true
            ? item.Path as string
            : null;
    }

    internal static StandardApp? QuickLink(string label)
    {
        string root = Path.Join(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            @"Microsoft\Windows\WinX"
        );
        return QuickLink(label, root);
    }

    internal static StandardApp? QuickLink(string label, string root)
    {
        string[] groups = Directory.EnumerateDirectories(root, "Group*").Take(9).ToArray();
        if (groups.Length is 0 or > 8)
            return null;
        string? path = ReadQuickLinkGroups(groups, label);
        return path is null ? null : IdentifyShortcut(path, label, quickLink: true);
    }

    private static string? ReadQuickLinkGroups(string[] groups, string label)
    {
        object shell = Create("Shell.Application");
        try
        {
            return UniqueQuickLink(groups.Select(group => ReadQuickLinkGroup(shell, group, label)));
        }
        finally
        {
            Release(shell);
        }
    }

    internal static string? UniqueQuickLink(IEnumerable<(bool Valid, string? Match)> groups)
    {
        string? match = null;
        foreach (var group in groups)
        {
            if (!group.Valid || (match is not null && group.Match is not null))
                return null;
            match ??= group.Match;
        }
        return match;
    }

    private static (bool Valid, string? Match) ReadQuickLinkGroup(
        object shell,
        string group,
        string label
    )
    {
        object? folder = ((dynamic)shell).NameSpace(group);
        if (folder is null)
            return (false, null);
        try
        {
            var paths = Directory.EnumerateFiles(group, "*.lnk").Take(65).ToArray();
            return MatchQuickLinkGroup(
                paths,
                path => QuickLinkCaption(QuickLinkName(folder, path), label)
            );
        }
        finally
        {
            Release(folder);
        }
    }

    internal static (bool Valid, string? Match) MatchQuickLinkGroup(
        string[] paths,
        Func<string, bool> matchesLabel
    )
    {
        if (paths.Length > 64)
            return (false, null);
        var matches = paths.Where(matchesLabel).Take(2).ToArray();
        return matches.Length <= 1 ? (true, matches.FirstOrDefault()) : (false, null);
    }

    private static StandardApp? IdentifyShortcut(string path, string label, bool quickLink)
    {
        var scripts = Create("WScript.Shell");
        try
        {
            var app = Identify(path, scripts, quickLink);
            return quickLink && IsSettingsLabel(label) && app != StandardApp.Settings ? null : app;
        }
        finally
        {
            Release(scripts);
        }
    }

    internal static bool QuickLinkCaption(string? catalog, string label) =>
        catalog == label
        || (IsSettingsLabel(label) && catalog is "コントロール パネル" or "Control Panel");

    private static bool IsSettingsLabel(string label) => label is "設定" or "Settings";

    private static string? QuickLinkName(object folder, string path)
    {
        object? item = ((dynamic)folder).ParseName(Path.GetFileName(path));
        try
        {
            string? caption = item is null
                ? null
                : ((dynamic)item).ExtendedProperty("System.ItemNameDisplayWithoutExtension")
                    as string;
            return caption is null ? null : NormalizeCaption(caption);
        }
        finally
        {
            Release(item);
        }
    }

    internal static string NormalizeCaption(string caption) =>
        CatalogPrefix().Replace(caption, "").Replace("&", "").Trim();

    [GeneratedRegex(@"^\d+\s*-\s*")]
    private static partial Regex CatalogPrefix();
}
