using System.IO;
using System.Runtime.InteropServices;
using static ShortcutExpert.Detection.LaunchShellLink;

namespace ShortcutExpert.Detection;

// An executable target alone could be a shortcut to a document, a URL or a
// specific page. Only a unique, argument-free Programs link proves app launch.
internal sealed class DesktopLaunchLinks(IEnumerable<string>? programs = null) : IDisposable
{
    private static readonly EnumerationOptions traversal = new()
    {
        RecurseSubdirectories = true,
        MaxRecursionDepth = 8,
        AttributesToSkip = FileAttributes.ReparsePoint,
        IgnoreInaccessible = false,
    };
    private Dictionary<string, string?>? paths;
    private object? scripts;

    internal string? DirectTarget(string label, string appId, string? expectedImage)
    {
        try
        {
            paths ??= ReadPrograms();
            var path = paths.GetValueOrDefault(label);
            if (path is null || !File.Exists(path))
                return null;
            scripts ??= Create("WScript.Shell");
            var link = ReadLink(scripts, path);
            if (link is not { Image: { } image, ArgumentFree: true })
                return null;
            if (Same(expectedImage, image) || Same(ReadRegistration(path), appId))
                return image;
            return null;
        }
        catch (Exception error)
            when (error is IOException or UnauthorizedAccessException or COMException)
        {
            return null;
        }
    }

    internal static TaskbarPinInventory? ReadPinInventory(string? directory = null)
    {
        using var links = new DesktopLaunchLinks();
        try
        {
            return new(links.ReadPins(directory));
        }
        catch (Exception error)
            when (error is IOException or UnauthorizedAccessException or COMException)
        {
            return null;
        }
    }

    private TaskbarPinEntry[] ReadPins(string? directory)
    {
        string root =
            directory
            ?? Path.Join(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar"
            );
        var links = Directory.EnumerateFiles(root, "*.lnk").Take(257).ToArray();
        if (links.Length > 256)
            throw new IOException("Pin inventory exceeds inspection limit");
        if (links.Length == 0)
            return [];
        object? shell = Create("Shell.Application");
        object? folder = null;
        try
        {
            folder = ((dynamic)shell).NameSpace(root);
            if (folder is null)
                throw new IOException("Pin folder unavailable");
            scripts ??= Create("WScript.Shell");
            return links.Select(path => ReadPin(folder, path)).ToArray();
        }
        finally
        {
            Release(folder);
            Release(shell);
        }
    }

    private TaskbarPinEntry ReadPin(object folder, string path)
    {
        object? entry = ((dynamic)folder).ParseName(Path.GetFileName(path));
        try
        {
            if (entry is null)
                throw new IOException("Pin registration unavailable");
            dynamic item = entry;
            var link = ReadLink(scripts!, path) ?? throw new IOException("Pin target unavailable");
            return link with
            {
                Id = item.ExtendedProperty("System.AppUserModel.ID") as string,
                CustomRelaunch = !string.IsNullOrEmpty(
                    item.ExtendedProperty("System.AppUserModel.RelaunchCommand") as string
                ),
            };
        }
        finally
        {
            Release(entry);
        }
    }

    private Dictionary<string, string?> ReadPrograms()
    {
        var roots = (programs ?? ProgramFolders())
            .Where(Directory.Exists)
            .Distinct(StringComparer.OrdinalIgnoreCase);
        var links = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        int count = 0;
        foreach (string root in roots)
        foreach (string path in Directory.EnumerateFiles(root, "*.lnk", traversal))
        {
            if (++count > 1024)
                return new();
            string label = Path.GetFileNameWithoutExtension(path);
            links[label] = links.ContainsKey(label) ? null : path;
        }
        return links;
    }

    private static IEnumerable<string> ProgramFolders() =>
        [
            Environment.GetFolderPath(Environment.SpecialFolder.Programs),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
        ];

    private static string? ReadRegistration(string path)
    {
        object shell = Create("Shell.Application");
        object? folder = null,
            entry = null;
        try
        {
            folder = ((dynamic)shell).NameSpace(Path.GetDirectoryName(path));
            if (folder is null)
                return null;
            entry = ((dynamic)folder).ParseName(Path.GetFileName(path));
            return entry is null
                ? null
                : ((dynamic)entry).ExtendedProperty("System.AppUserModel.ID") as string;
        }
        finally
        {
            Release(entry);
            Release(folder);
            Release(shell);
        }
    }

    private static TaskbarPinEntry? ReadLink(dynamic scripts, string path)
    {
        object? link = scripts.CreateShortcut(path);
        try
        {
            if (link is null)
                return null;
            dynamic shortcut = link;
            return new(null, shortcut.TargetPath as string, shortcut.Arguments is "");
        }
        finally
        {
            Release(link);
        }
    }

    public void Dispose() => Release(scripts);
}

internal sealed record TaskbarPinEntry(
    string? Id,
    string? Image,
    bool ArgumentFree,
    bool CustomRelaunch = false
);

internal sealed record TaskbarPinInventory(TaskbarPinEntry[] Entries)
{
    public TaskbarWindowGroup[] WindowGroups { get; init; } = [];
    public bool PresentedGroupsComplete { get; init; }

    internal string? Group(TaskbarWindow window) =>
        Array.Find(WindowGroups, source => source.Matches(window))?.AppId;

    internal bool HasPresentedCompetitor(
        TaskbarWindow window,
        string appId,
        IReadOnlySet<TaskbarWindow>? known = null
    ) =>
        WindowGroups.Any(source =>
            source.Presented
            && known?.Any(source.Matches) != true
            && !source.Matches(window)
            && Same(source.AppId, appId)
        );

    internal LaunchIdentity? Resolve(string id)
    {
        if (RegisteredLaunchApps.PackageEntry(id))
            return new(id.ToUpperInvariant(), true, id);
        var matches = Entries.Where(pin => Same(pin.Id, id)).Take(2).ToArray();
        if (matches.Length == 0 && PresentedGroupsComplete && GroupImage(id) is { } target)
            matches = Entries
                .Where(pin => string.IsNullOrEmpty(pin.Id) && Same(pin.Image, target))
                .Take(2)
                .ToArray();
        if (
            matches is not [{ Image: { } image }]
            || !Path.IsPathFullyQualified(image)
            || !image.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
        )
            return null;
        var identity = new LaunchIdentity(image.ToUpperInvariant(), false, id);
        return Verifies(identity) ? identity : null;
    }

    private string? GroupImage(string id)
    {
        var group = Array.Find(WindowGroups, g => g.Presented && Same(g.AppId, id));
        if (group is null)
            return null;
        var handle = (nint)group.Key.Handle;
        return TaskbarLaunchWindows.Identity(handle) is { } window && group.Matches(window)
            ? StandardAppWindow.Image(handle)
            : null;
    }

    internal bool Verifies(LaunchIdentity app)
    {
        var pins = Entries
            .Where(pin => Same(pin.Id, app.AppId) || Same(pin.Image, app.Value))
            .Take(2)
            .ToArray();
        if (app.Packaged)
            return pins.Length == 0;
        return pins is [var pin] && DirectDestination(pin, app);
    }

    private static bool DirectDestination(TaskbarPinEntry pin, LaunchIdentity app) =>
        Same(pin.Image, app.Value)
        && pin.ArgumentFree
        && (string.IsNullOrEmpty(pin.Id) || Same(pin.Id, app.AppId))
        && !pin.CustomRelaunch;
}
