using System.IO;
using System.Runtime.InteropServices;
using static ShortcutExpert.Detection.LaunchShellLink;

namespace ShortcutExpert.Detection;

// Per-view snapshot of Shell registrations. Neither the registration nor its label
// is sent to the application protocol.
internal sealed class RegisteredLaunchApps : IDisposable
{
    private object? shell;
    private object? folder;
    private Dictionary<string, string?>? names;
    private bool initialized;
    private readonly DesktopLaunchLinks desktop = new();

    internal LaunchIdentity? Start(string automationId, string caption)
    {
        string id = automationId.StartsWith("tile-", StringComparison.Ordinal)
            ? automationId[5..]
            : automationId;
        if (id.Length <= 2 || id[..2] is not ("P~" or "W~"))
            return null;
        var identity = ReadIdentity(id[2..], label => StartLabel(label, caption));
        return identity?.Packaged == (id[0] == 'P') ? identity : null;
    }

    internal LaunchIdentity? Search(string title)
    {
        if (ShellLaunchNames.ExactTitle(title) is not null)
            return null;
        names ??= ReadNames();
        return names.TryGetValue(title, out string? id) && id is not null
            ? ReadIdentity(id, label => label == title)
            : null;
    }

    private static bool StartLabel(string label, string caption) =>
        caption == label || caption == label + ", App" || caption == label + ", アプリ";

    private object? Folder()
    {
        if (initialized)
            return folder;
        initialized = true;
        shell = Create("Shell.Application");
        folder = ((dynamic)shell).NameSpace("shell:AppsFolder");
        return folder;
    }

    private Dictionary<string, string?> ReadNames()
    {
        object? items = null;
        try
        {
            if (Folder() is not { } apps)
                return new();
            items = ((dynamic)apps).Items();
            return ReadEntries(items!);
        }
        catch (COMException)
        {
            return new();
        }
        finally
        {
            Release(items);
        }
    }

    private static Dictionary<string, string?> ReadEntries(object items)
    {
        var apps = new Dictionary<string, string?>();
        int count = 0;
        foreach (object entry in (dynamic)items)
        {
            try
            {
                if (++count > 1024)
                    return new();
                dynamic item = entry;
                if (item.Name is string label)
                    apps[label] = apps.ContainsKey(label) ? null : item.Path as string;
            }
            finally
            {
                Release(entry);
            }
        }
        return apps;
    }

    private LaunchIdentity? ReadIdentity(string id, Func<string, bool> sameLabel)
    {
        object? entry = null;
        try
        {
            if (Folder() is not { } apps)
                return null;
            entry = ((dynamic)apps).ParseName(id);
            return entry is null ? null : ReadEntry(entry, id, sameLabel);
        }
        catch (COMException)
        {
            return null;
        }
        finally
        {
            Release(entry);
        }
    }

    private LaunchIdentity? ReadEntry(dynamic entry, string id, Func<string, bool> sameLabel)
    {
        if (entry.IsFolder is true || entry.Name is not string label || !sameLabel(label))
            return null;
        string? registeredId = entry.ExtendedProperty("System.AppUserModel.ID") as string;
        if (!id.Equals(registeredId, StringComparison.OrdinalIgnoreCase))
            return null;
        string? image = entry.ExtendedProperty("System.Link.TargetParsingPath") as string;
        var identity = Identity(id, image);
        return identity is { Packaged: false } && !desktop.OpensApp(label, identity.Value)
            ? null
            : identity;
    }

    public void Dispose()
    {
        desktop.Dispose();
        Release(folder);
        Release(shell);
    }

    internal static LaunchIdentity? Identity(string appId, string? image)
    {
        if (TaskbarAppClick.IdentifyAppId(appId) is not null)
            return null;
        if (PackageEntry(appId))
            return new(appId.ToUpperInvariant(), Packaged: true);
        if (
            image is null
            || !Path.IsPathFullyQualified(image)
            || !Path.GetExtension(image).Equals(".exe", StringComparison.OrdinalIgnoreCase)
        )
            return null;
        return new(image.ToUpperInvariant(), Packaged: false);
    }

    private static bool PackageEntry(string appId)
    {
        if (appId.Split('!') is not [var family, var app] || app.Length == 0)
            return false;
        int publisher = family.LastIndexOf('_');
        return publisher > 0
            && family.Length - publisher == 14
            && family.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '-');
    }
}
