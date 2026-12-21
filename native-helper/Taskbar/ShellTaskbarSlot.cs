namespace ShortcutExpert.Detection;

internal sealed record TaskbarLaunchLayout(
    TaskbarSnapshot Snapshot,
    long ObservedAt,
    long Revision,
    uint Process,
    MonitorBounds? Monitor
)
{
    internal bool Fresh(long at) => Process != 0 && at - ObservedAt is >= 0 and <= 750;

    internal bool SameMapping(TaskbarLaunchLayout other) =>
        Revision == other.Revision && Process == other.Process && Snapshot.Same(other.Snapshot);
}

internal sealed record ShellTaskbarSlot(TaskbarLaunchLayout Before, int Slot, long PressedAt)
{
    internal static ShellTaskbarSlot? Bind(TaskbarLaunchLayout layout, string appId, long at)
    {
        if (!layout.Fresh(at) || layout.Snapshot is not { Error: null, Root: not 0 })
            return null;
        var items = layout.Snapshot.Items;
        var matching = items
            .Select((item, index) => (item.Id, Slot: index + 1))
            .Where(item =>
                AppId(item.Id)?.Equals(appId, StringComparison.OrdinalIgnoreCase) == true
            )
            .Take(2)
            .ToArray();
        return matching is [{ Slot: <= 10 } item] ? new(layout, item.Slot, at) : null;
    }

    internal static string? AppId(string id) =>
        id.StartsWith("Appid:", StringComparison.OrdinalIgnoreCase) ? id[6..].TrimStart() : null;

    internal IndependentTaskbarProof? Confirm(
        TaskbarLaunchLayout after,
        (long ReleasedAt, long Now) timing,
        IndependentTaskbarRoute route,
        ShellTaskbarResult result
    )
    {
        long age = timing.Now - PressedAt;
        if (
            age is < 0 or > LaunchWindowResult.ResultDeadlineMs
            || after.ObservedAt <= timing.ReleasedAt
        )
            return null;
        if (!after.Fresh(timing.Now) || !Before.SameMapping(after))
            return null;
        return new(route, Slot, true, PressedAt - Before.ObservedAt, age, after.Monitor)
        {
            result = result,
        };
    }
}
