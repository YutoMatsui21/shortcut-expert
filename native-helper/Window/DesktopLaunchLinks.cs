using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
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

    private record Link(string? Id, string? Image, string? Arguments, string? Relaunch = null);

    private Link[]? pins;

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
            if (link is not { Image: { } image, Arguments: "" })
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

    internal bool HasDirectPin(LaunchIdentity app)
    {
        try
        {
            pins ??= ReadPins();
            var matching = pins.Where(pin => Same(pin.Id, app.AppId) || Same(pin.Image, app.Value))
                .Take(2)
                .ToArray();
            if (app.Packaged)
                return matching.Length == 0;
            return matching is [var pin]
                && (string.IsNullOrEmpty(pin.Id) || Same(pin.Id, app.AppId))
                && string.IsNullOrEmpty(pin.Relaunch)
                && IsDirect(pin.Image, pin.Arguments, app.Value);
        }
        catch (Exception error)
            when (error is IOException or UnauthorizedAccessException or COMException)
        {
            return false;
        }
    }

    internal static bool VerifyPin(string json)
    {
        var app = JsonSerializer.Deserialize<LaunchIdentity>(json);
        using var links = new DesktopLaunchLinks();
        return links.HasDirectPin(app);
    }

    private Link[] ReadPins()
    {
        string root = Path.Join(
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

    private Link ReadPin(object folder, string path)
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
                Relaunch = item.ExtendedProperty("System.AppUserModel.RelaunchCommand") as string,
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

    private static Link? ReadLink(dynamic scripts, string path)
    {
        object? link = scripts.CreateShortcut(path);
        try
        {
            if (link is null)
                return null;
            dynamic shortcut = link;
            return new(null, shortcut.TargetPath as string, shortcut.Arguments as string);
        }
        finally
        {
            Release(link);
        }
    }

    internal static bool IsDirect(string? target, string? arguments, string image) =>
        Same(target, image) && arguments == "";

    public void Dispose() => Release(scripts);
}
