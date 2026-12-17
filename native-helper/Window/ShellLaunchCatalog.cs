using System.IO;
using System.Text.RegularExpressions;
using static ShortcutExpert.Detection.LaunchShellLink;

namespace ShortcutExpert.Detection;

internal static partial class ShellLaunchCatalog
{
    internal static StandardApp? RegisteredApp(string label)
    {
        object? shell = null,
            folder = null,
            items = null;
        try
        {
            shell = Create("Shell.Application");
            folder = ((dynamic)shell).NameSpace("shell:AppsFolder");
            if (folder is null)
                return null;
            items = ((dynamic)folder).Items();
            StandardApp? app = null;
            bool matched = false;
            int count = 0;
            foreach (object entry in (dynamic)items!)
            {
                try
                {
                    if (++count > 1024)
                        return null;
                    dynamic item = entry;
                    if (item.Name is not string name || name != label)
                        continue;
                    if (matched)
                        return null;
                    matched = true;
                    if (item.Path is string appId)
                        app = TaskbarAppClick.IdentifyAppId(appId);
                }
                finally
                {
                    Release(entry);
                }
            }
            if (matched)
                return app;
            // Settings can be hidden from AppsFolder enumeration. Its localized
            // stock Win+X link supplies the exact launcher and package identity.
            return label is "設定" or "Settings" && QuickLink(label) == StandardApp.Settings
                ? StandardApp.Settings
                : null;
        }
        finally
        {
            Release(items);
            Release(folder);
            Release(shell);
        }
    }

    internal static StandardApp? Desktop(string label)
    {
        object? shell = null,
            folder = null,
            scripts = null,
            items = null;
        try
        {
            shell = Create("Shell.Application");
            folder = ((dynamic)shell).NameSpace(0);
            if (folder is null)
                return null;
            scripts = Create("WScript.Shell");
            items = ((dynamic)folder).Items();
            string? path = null;
            int count = 0;
            foreach (object entry in (dynamic)items!)
            {
                try
                {
                    if (++count > 512)
                        return null;
                    dynamic item = entry;
                    if (item.Name is not string name || name != label)
                        continue;
                    if (
                        path is not null
                        || item.IsFileSystem != true
                        || item.IsFolder == true
                        || item.IsLink != true
                    )
                        return null;
                    path = item.Path as string;
                    if (path is null)
                        return null;
                }
                finally
                {
                    Release(entry);
                }
            }
            return path is null ? null : Identify(path, scripts);
        }
        finally
        {
            Release(items);
            Release(scripts);
            Release(folder);
            Release(shell);
        }
    }

    internal static StandardApp? QuickLink(string label)
    {
        object? shell = null,
            scripts = null;
        try
        {
            string root = Path.Join(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                @"Microsoft\Windows\WinX"
            );
            var groups = Directory.EnumerateDirectories(root, "Group*").Take(9).ToArray();
            if (groups.Length is 0 or > 8)
                return null;
            shell = Create("Shell.Application");
            scripts = Create("WScript.Shell");
            string? match = null;
            foreach (string group in groups)
            {
                object? folder = ((dynamic)shell).NameSpace(group);
                if (folder is null)
                    return null;
                try
                {
                    string[] links = Directory.EnumerateFiles(group, "*.lnk").Take(65).ToArray();
                    if (links.Length > 64)
                        return null;
                    foreach (string link in links)
                    {
                        if (!QuickLinkCaption(QuickLinkName(folder, link), label))
                            continue;
                        if (match is not null)
                            return null;
                        match = link;
                    }
                }
                finally
                {
                    Release(folder);
                }
            }
            if (match is null)
                return null;
            var result = Identify(match, scripts, quickLink: true);
            return IsSettingsLabel(label) && result != StandardApp.Settings ? null : result;
        }
        finally
        {
            Release(scripts);
            Release(shell);
        }
    }

    private static bool QuickLinkCaption(string? catalog, string label) =>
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
            return caption is null
                ? null
                : CatalogPrefix().Replace(caption, "").Replace("&", "").Trim();
        }
        finally
        {
            Release(item);
        }
    }

    [GeneratedRegex(@"^\d+\s*-\s*")]
    private static partial Regex CatalogPrefix();
}
