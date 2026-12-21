using System.Runtime.InteropServices;
using static NativeMethods;

namespace ShortcutExpert.Detection;

internal readonly record struct TaskbarWindowKey(long Handle, uint Process, uint Thread)
{
    internal TaskbarWindowKey(TaskbarWindow window)
        : this(window.Handle.ToInt64(), window.Process, window.Thread) { }
}

internal sealed record TaskbarWindowGroup(TaskbarWindowKey Key, string AppId)
{
    internal bool Matches(TaskbarWindow window) => Key == new TaskbarWindowKey(window);

    public bool Presented { get; init; }
}

// The Windows Shell resolver can report the group of a desktop HWND that exposes no
// public AppUserModelID. Its unpublished COM interface is used only in the worker.
internal sealed class TaskbarWindowGroups : IDisposable
{
    private static readonly Guid ResolverClass = new("660B90C8-73A9-4B58-8CAE-355B7F55341B");
    private IApplicationResolver? resolver;
    private bool initialized;

    internal TaskbarPinInventory? Read()
    {
        if (DesktopLaunchLinks.ReadPinInventory() is not { } pins)
            return null;
        var images = pins
            .Entries.Select(entry => entry.Image)
            .OfType<string>()
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (images.Count == 0 || TaskbarLaunchWindows.Capture() is not { } windows)
            return pins;
        // Other executables can share a button, so check all presented windows.
        // Hidden-window lookups are limited to potential pinned executables.
        var hidden = windows.Hidden.Where(window =>
            StandardAppWindow.Image(window.Handle) is { } image && images.Contains(image)
        );
        var presented = windows
            .Windows.Where(window => !StandardAppWindow.ShellLaunchSurface(window.Handle))
            .Select(window =>
                (
                    Visible: IsWindowVisible(window.Handle),
                    Group: ReadWindow(window, presented: true)
                )
            )
            .ToArray();
        var groups = presented
            .Select(entry => entry.Group)
            .Concat(hidden.Select(window => ReadWindow(window, presented: false)))
            .OfType<TaskbarWindowGroup>()
            .ToArray();
        return pins with
        {
            WindowGroups = groups,
            // Keep known minimized or cloaked competitors even without WS_VISIBLE.
            PresentedGroupsComplete = presented.All(entry =>
                !entry.Visible || entry.Group is not null
            ),
        };
    }

    private TaskbarWindowGroup? ReadWindow(TaskbarWindow window, bool presented)
    {
        var group = ReadGroup(window.Handle);
        return group is not null && TaskbarLaunchWindows.Identity(window.Handle) == window
            ? new(new(window), group) { Presented = presented }
            : null;
    }

    private string? ReadGroup(nint window)
    {
        nint value = 0;
        try
        {
            if (Resolver()?.GetAppIdForWindow(window, out value, 0, 0, 0) != 0)
                return null;
            return Marshal.PtrToStringUni(value) is { Length: > 0 and <= 256 } id ? id : null;
        }
        catch (COMException)
        {
            return null;
        }
        finally
        {
            Marshal.FreeCoTaskMem(value);
        }
    }

    private IApplicationResolver? Resolver()
    {
        if (initialized)
            return resolver;
        initialized = true;
        if (Type.GetTypeFromCLSID(ResolverClass) is not { } type)
            return null;
        var instance = Activator.CreateInstance(type);
        resolver = instance as IApplicationResolver;
        if (resolver is null)
            LaunchShellLink.Release(instance);
        return resolver;
    }

    public void Dispose() => LaunchShellLink.Release(resolver);

    [ComImport]
    [Guid("DE25675A-72DE-44B4-9373-05170450C140")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IApplicationResolver
    {
        [PreserveSig]
        int GetAppIdForShortcut();

        [PreserveSig]
        int GetAppIdForShortcutObject();

        [PreserveSig]
        int GetAppIdForWindow(
            nint window,
            out nint appId,
            nint pinnable,
            nint preventPinning,
            nint explicitId
        );
    }
}
