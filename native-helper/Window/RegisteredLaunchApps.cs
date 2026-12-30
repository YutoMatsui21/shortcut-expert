using System.IO;
using System.Runtime.InteropServices;
using static ShortcutExpert.Detection.LaunchShellLink;

namespace ShortcutExpert.Detection;

// Per-view snapshot of Shell registrations. Neither the registration nor its label
// is sent to the application protocol.
internal sealed class RegisteredLaunchApps(
    Func<object>? createShell = null,
    DesktopLaunchLinks? desktopLinks = null
) : IDisposable
{
    private object? shell;
    private object? folder;
    private Dictionary<string, string?>? names;
    private bool initialized;
    private readonly DesktopLaunchLinks desktop = desktopLinks ?? new();

    internal LaunchIdentity? Start(
        string automationId,
        string caption,
        IReadOnlySet<string>? candidateAppIds = null
    )
    {
        if (StartRegistration(automationId) is not { } registration)
            return null;
        if (candidateAppIds?.Contains(registration.Id) == false)
            return null;
        var identity = ReadIdentity(registration.Id, label => StartLabel(label, caption));
        return identity?.Packaged == registration.Packaged ? identity : null;
    }

    internal static (string Id, bool Packaged)? StartRegistration(string automationId)
    {
        string id = automationId.StartsWith("tile-", StringComparison.Ordinal)
            ? automationId[5..]
            : automationId;
        return id.Length > 2 && id[..2] is "P~" or "W~" ? (id[2..], id[0] == 'P') : null;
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
        caption == label
        || caption == label + ", 新規"
        || caption.StartsWith(label, StringComparison.Ordinal)
            && caption[label.Length..].TrimStart(',', '、', '，', ' ') is "App" or "アプリ";

    private object? Folder()
    {
        if (initialized)
            return folder;
        initialized = true;
        shell = createShell?.Invoke() ?? Create("Shell.Application");
        folder = ((dynamic)shell).NameSpace("shell:AppsFolder");
        return folder;
    }

    private Dictionary<string, string?> ReadNames()
    {
        try
        {
            if (Folder() is not { } apps)
                return new();
            return ShellLaunchCatalog.ReadAppNames(apps) ?? new();
        }
        catch (COMException)
        {
            return new();
        }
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
        string? label = entry.IsFolder is true ? null : entry.Name as string;
        if (label is null || !sameLabel(label))
            return null;
        string? registeredId = entry.ExtendedProperty("System.AppUserModel.ID") as string;
        if (!id.Equals(registeredId, StringComparison.OrdinalIgnoreCase))
            return null;
        string? image = entry.ExtendedProperty("System.Link.TargetParsingPath") as string;
        return ResolveEntry(id, label, image);
    }

    public void Dispose()
    {
        desktop.Dispose();
        Release(folder);
        Release(shell);
    }

    private LaunchIdentity? ResolveEntry(string appId, string label, string? image)
    {
        if (TaskbarAppClick.IdentifyAppId(appId) is not null)
            return null;
        if (PackageEntry(appId))
            return new(appId.ToUpperInvariant(), Packaged: true, appId);
        string? target = desktop.DirectTarget(label, appId, image);
        return target is not null && IsExecutable(target)
            ? new(target.ToUpperInvariant(), Packaged: false, appId)
            : null;
    }

    private static bool IsExecutable(string path) =>
        Path.IsPathFullyQualified(path)
        && Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase);

    internal static bool PackageEntry(string appId) =>
        appId.Split('!') is [var family, { Length: > 0 }] && ValidPackageFamily(family);

    private static bool ValidPackageFamily(string family)
    {
        int publisher = family.LastIndexOf('_');
        return publisher > 0
            && family.Length - publisher == 14
            && family.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '-');
    }
}
