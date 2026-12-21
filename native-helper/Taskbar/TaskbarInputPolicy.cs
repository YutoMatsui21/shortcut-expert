using ShortcutExpert.Detection;
using static NativeMethods;
using Point = NativeMethods.Point;

// Identities and geometry are ephemeral; neither belongs in candidate JSON or storage.
internal sealed record TaskbarItem(string Id, double X, double Y, double W, double H);

internal sealed record TaskbarLaunchLayout(
    TaskbarSnapshot Snapshot,
    long ObservedAt,
    long Revision,
    uint Process,
    MonitorBounds? Monitor
);

internal sealed record ShellTaskbarSlot(TaskbarLaunchLayout Before, int Slot, long PressedAt)
{
    internal static ShellTaskbarSlot? Bind(TaskbarLaunchLayout layout, string appId, long at)
    {
        if (
            layout.Process == 0
            || layout.Snapshot is not { Error: null, Root: not 0 }
            || at - layout.ObservedAt is < 0 or > 750
        )
            return null;
        var items = layout.Snapshot.Items;
        var matching = items
            .Select((item, index) => (item.Id, Slot: index + 1))
            .Where(item =>
                item.Id.StartsWith("Appid:", StringComparison.OrdinalIgnoreCase)
                && item.Id.AsSpan(6).TrimStart().Equals(appId, StringComparison.OrdinalIgnoreCase)
            )
            .Take(2)
            .ToArray();
        return matching is [{ Slot: <= 10 } item] ? new(layout, item.Slot, at) : null;
    }

    internal IndependentTaskbarProof? Confirm(
        TaskbarLaunchLayout after,
        long releasedAt,
        long now,
        IndependentTaskbarRoute route,
        ShellTaskbarResult result
    )
    {
        if (
            now - PressedAt is < 0 or > LaunchWindowResult.ResultDeadlineMs
            || after.ObservedAt <= releasedAt
            || now - after.ObservedAt is < 0 or > 750
            || after.Revision != Before.Revision
            || after.Process != Before.Process
            || !Before.Snapshot.Same(after.Snapshot)
        )
            return null;
        return new(route, Slot, true, PressedAt - Before.ObservedAt, now - PressedAt, after.Monitor)
        {
            result = result,
        };
    }
}

internal sealed record TaskbarSnapshot(
    string? Error,
    long Root,
    double X,
    double Y,
    double W,
    double H,
    TaskbarItem[] Items
)
{
    internal int VerifiedLaunchPins { get; init; }
    internal long LaunchPinsAt { get; init; }

    internal bool VerifiesLaunch(StandardApp app) => (VerifiedLaunchPins & PinFlag(app)) != 0;

    internal bool HasConflictingPin(StandardApp app) =>
        (VerifiedLaunchPins & ConflictingPinFlag(app)) != 0;

    internal static int PinFlag(StandardApp app) => 1 << (int)app;

    internal static int ConflictingPinFlag(StandardApp app) => PinFlag(app) << 8;

    internal static TaskbarSnapshot Unknown => new("unknown", 0, 0, 0, 0, 0, []);

    internal bool Same(TaskbarSnapshot other) =>
        Error is null
        && other.Error is null
        && Geometry == other.Geometry
        && Items.SequenceEqual(other.Items);

    internal bool SameItem(TaskbarSnapshot other, int slot) =>
        Error is null
        && other.Error is null
        && Geometry == other.Geometry
        && slot > 0
        && slot <= Items.Length
        && slot <= other.Items.Length
        && Items[slot - 1] == other.Items[slot - 1];

    internal bool SameApp(long root, StandardApp app) =>
        Error is null
        && Root == root
        && Items.Count(item => TaskbarAppClick.IdentifyButton(item.Id) == app) == 1;

    private (long Root, double X, double Y, double Width, double Height) Geometry =>
        (Root, X, Y, W, H);

    internal int Hit(Point point)
    {
        if (Error is not null)
            return 0;
        for (int i = 0; i < Math.Min(10, Items.Length); i++)
        {
            var item = Items[i];
            if (Contains(item, point))
                return i + 1;
        }
        return 0;
    }

    private static bool Contains(TaskbarItem item, Point point) =>
        point.X >= item.X
        && point.X < item.X + item.W
        && point.Y >= item.Y
        && point.Y < item.Y + item.H;
}

internal sealed class TaskbarKeys
{
    private readonly HashSet<uint> held = new(),
        synthetic = new();
    private bool tainted = true;
    private bool HasHeldWin => held.Contains(0x5b) || held.Contains(0x5c);
    internal bool ProtectsWinPress => !tainted && HasHeldWin;

    internal bool Neutral(bool released)
    {
        if (!released)
            return false;
        bool clearedHeld = held.Count != 0;
        held.Clear();
        synthetic.Clear();
        tainted = false;
        return clearedHeld;
    }

    internal static bool Relevant(uint key) =>
        key is 0x5b or 0x5c or 0x10 or 0x11 or 0x12
        || key is >= 0x30 and <= 0x39
        || key is >= 0xa0 and <= 0xa5;

    internal int Step(uint key, bool down, bool injected)
    {
        if (injected)
            tainted = true;
        if (!Relevant(key))
            return 0;
        if (injected)
        {
            UpdateHeld(synthetic, key, down);
            return 0;
        }
        bool repeat = held.Contains(key);
        UpdateHeld(held, key, down);
        return down && !repeat && CanActivateSlot() ? Slot(key) : 0;
    }

    private static void UpdateHeld(HashSet<uint> keys, uint key, bool down)
    {
        if (down)
            keys.Add(key);
        else
            keys.Remove(key);
    }

    private bool CanActivateSlot()
    {
        bool modifiers = held.Any(k => k is 0x10 or 0x11 or 0x12 || k is >= 0xa0 and <= 0xa5);
        return !tainted && !modifiers && HasHeldWin;
    }

    private static int Slot(uint key) =>
        key switch
        {
            0x30 => 10,
            >= 0x31 and <= 0x39 => (int)key - 0x30,
            _ => 0,
        };
}

internal sealed record TaskbarPending(
    int Transaction,
    string Date,
    string Origin,
    int Slot,
    long At,
    long SnapshotAt,
    TaskbarSnapshot Snapshot
);

internal sealed class TaskbarConfirmation
{
    private readonly List<TaskbarPending> pending = new();

    internal void Clear() => pending.Clear();

    internal static bool Valid(TaskbarPending value) => Fresh(value) && ValidSlot(value);

    internal static bool EmptyNumber(TaskbarPending value) =>
        value.Origin == "key" && value.Slot is >= 1 and <= 10 && BeyondEnd(value);

    private static bool BeyondEnd(TaskbarPending value) =>
        Fresh(value) && value.Snapshot.Items.Length > 0 && value.Slot > value.Snapshot.Items.Length;

    private static bool Fresh(TaskbarPending value) =>
        KnownSnapshot(value.Snapshot) && value.At - value.SnapshotAt is >= 0 and <= 750;

    private static bool KnownSnapshot(TaskbarSnapshot snapshot) =>
        snapshot.Error is null && snapshot.Root != 0;

    private static bool ValidSlot(TaskbarPending value) =>
        value.Slot >= 1 && value.Slot <= Math.Min(10, value.Snapshot.Items.Length);

    internal void Add(TaskbarPending value)
    {
        if (!Valid(value))
            return;
        if (pending.Count >= 16)
        {
            pending.Clear();
            return;
        }
        pending.Add(value);
    }

    internal TaskbarPending[] Confirm(TaskbarSnapshot snapshot, long queryAt, long now)
    {
        var accepted = pending
            .Where(p =>
                p.Snapshot.Same(snapshot) && queryAt > p.At && now - p.At is >= 0 and <= 2500
            )
            .ToArray();
        pending.RemoveAll(p =>
            !p.Snapshot.Same(snapshot) || now - p.At is < 0 or > 2500 || queryAt > p.At
        );
        return accepted;
    }
}
