using System.IO;
using static ShortcutExpert.Detection.LaunchShellLink;

namespace ShortcutExpert.Detection;

internal static class TaskbarLaunchIdentity
{
    internal static LaunchIdentity? Resolve(this TaskbarPinInventory inventory, TaskbarItem item)
    {
        if (
            ShellTaskbarSlot.AppId(item.Id) is not { } id
            || TaskbarAppClick.IdentifyAppId(id) is not null
        )
            return null;
        if (RegisteredLaunchApps.PackageEntry(id))
            return new(id.ToUpperInvariant(), true, id);
        if (MatchingPins(inventory, id) is not [var pin] || Executable(pin) is not { } image)
            return null;
        var identity = new LaunchIdentity(image.ToUpperInvariant(), false, id);
        return inventory.Verifies(identity) ? identity : null;
    }

    private static string? Executable(TaskbarPinEntry pin)
    {
        if (pin.Image is not { } image || !Path.IsPathFullyQualified(image))
            return null;
        return image.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? image : null;
    }

    private static TaskbarPinEntry[] MatchingPins(TaskbarPinInventory inventory, string id)
    {
        var matches = inventory.Entries.Where(pin => Same(pin.Id, id)).Take(2).ToArray();
        if (matches.Length > 0 || !inventory.PresentedGroupsComplete)
            return matches;
        var group = Array.Find(inventory.WindowGroups, g => g.Presented && Same(g.AppId, id));
        if (GroupImage(group) is not { } target)
            return [];
        return inventory
            .Entries.Where(pin => string.IsNullOrEmpty(pin.Id) && Same(pin.Image, target))
            .Take(2)
            .ToArray();
    }

    private static string? GroupImage(TaskbarWindowGroup? group)
    {
        if (group is null)
            return null;
        var handle = (nint)group.Key.Handle;
        return TaskbarLaunchWindows.Identity(handle) is { } window && group.Matches(window)
            ? StandardAppWindow.Image(handle)
            : null;
    }
}
