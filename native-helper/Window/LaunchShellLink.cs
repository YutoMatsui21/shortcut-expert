using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace ShortcutExpert.Detection;

// No resolution or activation. All file names, arguments and parsing names stay in this worker.
internal static partial class LaunchShellLink
{
    private const string ExplorerRoot = "::{52205FD8-5DFB-447D-801A-D0B52F2E83E1}";
    internal const string SettingsId =
        "windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel";
    private const string AppsFolder = "::{4234d49b-0245-4df3-b780-3893943456e1}\\";
    private static readonly string windows = Environment.GetFolderPath(
        Environment.SpecialFolder.Windows
    );

    internal static StandardApp? Identify(string path, object scripts, bool quickLink = false)
    {
        string extension = Path.GetExtension(path);
        if (extension.Equals(".url", StringComparison.OrdinalIgnoreCase))
            return InternetSettings(path) ? StandardApp.Settings : null;
        if (!extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase))
            return null;
        object? shortcut = ((dynamic)scripts).CreateShortcut(path);
        try
        {
            if (shortcut is null)
                return null;
            string? target = ((dynamic)shortcut).TargetPath as string;
            string? arguments = ((dynamic)shortcut).Arguments as string;
            if (
                Same(target, Path.Join(windows, @"System32\Taskmgr.exe"))
                && (arguments == "" || (quickLink && arguments == "/0"))
            )
                return StandardApp.TaskManager;
            if (
                Same(target, Path.Join(windows, "explorer.exe"))
                && (arguments == "" || (quickLink && Same(arguments, "shell:" + ExplorerRoot)))
            )
                return StandardApp.Explorer;
            if (arguments != "")
                return null;
            string? name = ParsingName(path);
            if (Same(name, ExplorerRoot))
                return StandardApp.Explorer;
            return Same(name, AppsFolder + SettingsId) || Same(name, SettingsId)
                ? StandardApp.Settings
                : null;
        }
        finally
        {
            Release(shortcut);
        }
    }

    private static bool InternetSettings(string path)
    {
        // The Windows URL shortcut reader can retain the previous URI across file rewrites.
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length is 0 or > 65536)
            return false;
        using var reader = new StreamReader(stream);
        return Same(ReadShortcutUrl(reader), "ms-settings:");
    }

    private static string? ReadShortcutUrl(TextReader reader)
    {
        bool inShortcut = false,
            sectionSeen = false;
        string? url = null;
        while (reader.ReadLine() is { } line)
        {
            var field = line.AsSpan().Trim();
            if (field.StartsWith("[", StringComparison.Ordinal))
            {
                inShortcut = field.Equals("[InternetShortcut]", StringComparison.OrdinalIgnoreCase);
                if (inShortcut && sectionSeen)
                    return null;
                sectionSeen |= inShortcut;
                continue;
            }
            if (!inShortcut || UrlField(field) is not { } value)
                continue;
            if (url is not null)
                return null;
            url = value;
        }
        return url;
    }

    private static string? UrlField(ReadOnlySpan<char> field)
    {
        int separator = field.IndexOf('=');
        return
            separator >= 0
            && field[..separator].Trim().Equals("URL", StringComparison.OrdinalIgnoreCase)
            ? field[(separator + 1)..].Trim().ToString()
            : null;
    }

    private static string? ParsingName(string path)
    {
        object? link = null;
        nint item = 0,
            name = 0;
        try
        {
            link = CreateClass("00021401-0000-0000-C000-000000000046");
            ((IPersistFile)link).Load(path, 0);
            return
                ((IShellLinkIdList)link).GetIdList(out item) == 0
                && item != 0
                && SHGetNameFromIDList(item, 0x80028000, out name) == 0
                ? Marshal.PtrToStringUni(name)
                : null;
        }
        finally
        {
            Marshal.FreeCoTaskMem(name);
            Marshal.FreeCoTaskMem(item);
            Release(link);
        }
    }

    internal static object Create(string name) =>
        Activator.CreateInstance(Type.GetTypeFromProgID(name, true)!)!;

    private static object CreateClass(string id) =>
        Activator.CreateInstance(Type.GetTypeFromCLSID(new(id), true)!)!;

    internal static bool Same(string? value, string expected) =>
        string.Equals(value, expected, StringComparison.OrdinalIgnoreCase);

    internal static void Release(object? value)
    {
        if (value is not null && Marshal.IsComObject(value))
            Marshal.FinalReleaseComObject(value);
    }

    [
        ComImport,
        Guid("000214F9-0000-0000-C000-000000000046"),
        InterfaceType(ComInterfaceType.InterfaceIsIUnknown)
    ]
    private interface IShellLinkIdList
    {
        [PreserveSig]
        int GetPath(nint path, int count, nint data, uint flags);

        [PreserveSig]
        int GetIdList(out nint item);
    }

    [LibraryImport("shell32.dll")]
    private static partial int SHGetNameFromIDList(nint item, uint format, out nint name);
}
