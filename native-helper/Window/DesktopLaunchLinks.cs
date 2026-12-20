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

    internal bool OpensApp(string label, string image)
    {
        try
        {
            paths ??= ReadPrograms();
            if (!paths.TryGetValue(label, out string? path) || path is null || !File.Exists(path))
                return false;
            scripts ??= Create("WScript.Shell");
            return ReadLink(scripts, path, image);
        }
        catch (Exception error)
            when (error is IOException or UnauthorizedAccessException or COMException)
        {
            return false;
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

    private static bool ReadLink(dynamic scripts, string path, string image)
    {
        object? link = scripts.CreateShortcut(path);
        try
        {
            if (link is null)
                return false;
            dynamic shortcut = link;
            return IsDirect(shortcut.TargetPath as string, shortcut.Arguments as string, image);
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
