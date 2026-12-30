using System.Text.Json;
using static NativeMethods;
using Point = NativeMethods.Point;

namespace ShortcutExpert.Detection;

internal sealed record StartMenuLaunchRequest(
    long Root,
    Dictionary<string, StandardApp> Apps,
    bool IncludeOtherApps = false,
    string[]? CandidateAppIds = null
);

internal readonly record struct StartMenuOverlap(int Left, int Top, int Right, int Bottom)
{
    internal bool Contains(Point point) =>
        point.X >= Left && point.X < Right && point.Y >= Top && point.Y < Bottom;
}

internal sealed record StartMenuActionStamp(string Fingerprint, StartMenuOverlap Bounds);

internal sealed record StartMenuLaunchView(
    long Root,
    ShellLaunchItem[] Items,
    StartMenuOverlap[]? Overlaps = null
)
{
    public string? Layout { get; init; }
    public StartMenuActionStamp[] Actions { get; init; } = [];

    internal ShellLaunchItem? At(Point point) =>
        Obstructed(point) ? null : Array.Find(Items, item => item.Contains(point));

    internal bool SharesAction(StartMenuLaunchView other) =>
        Layout == other.Layout || Actions.Intersect(other.Actions).Any();

    internal bool SameActionAt(StartMenuLaunchView other, Point point) =>
        !Obstructed(point)
        && !other.Obstructed(point)
        && (
            Layout == other.Layout || StampAt(point) is { } action && action == other.StampAt(point)
        );

    private bool Obstructed(Point point) =>
        Overlaps?.Any(overlap => overlap.Contains(point)) == true;

    private StartMenuActionStamp? StampAt(Point point) =>
        Array.Find(Actions, action => action.Bounds.Contains(point));
}

internal enum StartMenuChange
{
    None,
    Opened,
    Closed,
    Layout,
}

// This cache belongs to a visible Start view. A query can finish after the view
// changes, including when Windows reuses the same HWND for the next view.
internal sealed class StartMenuLaunchObserver(
    Func<nint, Task<StartMenuLaunchView?>>? read,
    Func<long> clock,
    Action<WindowDiagnosticReason>? diagnostic,
    Func<nint, Task<StartMenuLaunchView?>>? readSupplement = null,
    Func<string[]?>? eligibleApps = null
)
{
    private const int ReadDeadlineMs = 1000;
    private const int LayoutSettleMs = 75;
    private StartMenuLaunchView? view;
    private ShellLaunchItem? hovered;
    private nint pointerRoot;
    private nint lastPointerRoot;
    private Point pointer;
    private Rect rootBounds;
    private long requestedAt;
    private long revision;
    private long layoutRevision;
    private bool requested;
    private bool retry;
    private bool layoutRechecked;
    private bool scrolled;
    private (Task<StartMenuLaunchView?> Task, nint Root, long Revision, long At)? pending;
    private UiaWorker? worker;
    private SupplementalLaunchView<StartMenuLaunchView>? supplemental;
    private Task<StartMenuLaunchView?>? warming;
    private UiaWorker? catalogWorker;
    private Task<Dictionary<string, StandardApp>?>? readingCatalog;
    private Dictionary<string, StandardApp> apps = new();
    private string[] candidateAppIds = [];

    internal nint Root { get; private set; }

    internal void Start()
    {
        supplemental = CreateSupplemental();
        if (read is not null)
            return;
        worker = new("--start-launch-worker", 32768);
        supplemental!.Warm("ready");
        warming = worker.Read<StartMenuLaunchView>("ready");
        RequestCatalog();
    }

    private SupplementalLaunchView<StartMenuLaunchView>? CreateSupplemental() =>
        read is null ? new("--start-launch-worker", MatchesLayout)
        : readSupplement is not null ? new(_ => readSupplement(Root), MatchesLayout)
        : null;

    internal StartMenuChange Change(Observer.WindowEvent notification)
    {
        var (kind, window, _, _) = notification;
        if (notification.IsWindow && window == Root && Root != 0)
            return RootChange(kind);
        if (MayOpen(notification) && VisibleStart(window))
            return StartMenuChange.Opened;
        return IsDescendantLayout(kind, window) ? StartMenuChange.Layout : StartMenuChange.None;
    }

    private static bool MayOpen(Observer.WindowEvent notification) =>
        notification.IsWindow
        && notification.Kind
            is EVENT_OBJECT_SHOW
                or EVENT_OBJECT_UNCLOAKED
                or EVENT_SYSTEM_FOREGROUND;

    private bool IsDescendantLayout(uint kind, nint window) =>
        Root != 0
        && kind
            is EVENT_OBJECT_REORDER
                or EVENT_OBJECT_CONTENTSCROLLED
                or EVENT_OBJECT_LOCATIONCHANGE
                or EVENT_OBJECT_SHOW
                or EVENT_OBJECT_HIDE
                or EVENT_OBJECT_DESTROY
        && GetAncestor(window, GA_ROOT) == Root;

    private StartMenuChange RootChange(uint kind) =>
        kind switch
        {
            EVENT_OBJECT_HIDE or EVENT_OBJECT_DESTROY or EVENT_OBJECT_CLOAKED =>
                StartMenuChange.Closed,
            EVENT_OBJECT_LOCATIONCHANGE when BoundsChanged() => StartMenuChange.Layout,
            EVENT_OBJECT_REORDER or EVENT_OBJECT_CONTENTSCROLLED => StartMenuChange.Layout,
            _ => StartMenuChange.None,
        };

    private bool BoundsChanged()
    {
        var before = rootBounds;
        return !GetWindowRect(Root, out rootBounds) || !rootBounds.Equals(before);
    }

    internal static bool VisibleStart(nint root) =>
        root != 0
        && StandardAppWindow.WindowClass(root)
            is "Windows.UI.Core.CoreWindow"
                or "ApplicationFrameWindow"
        && IsWindowVisible(root)
        && DwmGetWindowAttribute(root, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0
        && cloaked == 0
        && ShellLaunchSurfacePolicy.IsStartImage(StandardAppWindow.Image(root));

    internal void Move(nint root, Point point)
    {
        pointerRoot = root;
        pointer = point;
        if (lastPointerRoot != root && root != Root && VisibleStart(root))
            Open(root);
        lastPointerRoot = root;
        var item = root == Root ? view?.At(point) : null;
        if (hovered is not null && item != hovered)
            Schedule(delay: 0);
        hovered = item;
    }

    internal ShellLaunchHit? Hit(nint root, Point point)
    {
        if (root == 0 || root != Root)
            return null;
        var item = view?.At(point) ?? OtherAppAt(point);
        return item is not null ? ShellLaunchHit.Verified(item) : null;
    }

    private ShellLaunchItem? OtherAppAt(Point point)
    {
        var other = supplemental?.AtRevision(layoutRevision);
        return
            other?.At(point) is { Identity: not null } item
            && view?.SameActionAt(other, point) == true
            ? item
            : null;
    }

    private bool MatchesLayout(StartMenuLaunchView other) =>
        view is not null && other.Root == view.Root && view.SharesAction(other);

    internal void Open(nint root)
    {
        scrolled = false;
        Root = root;
        GetWindowRect(root, out rootBounds);
        Invalidate(LayoutSettleMs);
    }

    internal void Close()
    {
        scrolled = false;
        Root = lastPointerRoot = pointerRoot = 0;
        Invalidate(LayoutSettleMs);
        RequestCatalog();
    }

    internal void Stop()
    {
        worker?.Dispose();
        worker = null;
        supplemental?.Dispose();
        supplemental = null;
        warming = null;
        catalogWorker?.Dispose();
        catalogWorker = null;
        readingCatalog = null;
        Close();
        pending = null;
    }

    internal void Invalidate(int delay = LayoutSettleMs)
    {
        layoutRevision++;
        layoutRechecked = false;
        if (view is not null)
            diagnostic?.Invoke(WindowDiagnosticReason.StartMenuViewInvalidated);
        view = null;
        hovered = null;
        Schedule(delay);
    }

    internal void Scroll()
    {
        scrolled = true;
        Invalidate();
    }

    private void Schedule(int delay)
    {
        revision++;
        requested = Root != 0;
        retry = requested;
        requestedAt = clock() + delay;
    }

    internal void Poll()
    {
        TakeCatalog();
        UpdateCandidates();
        if (warming is { IsCompleted: false })
            return;
        warming = null;
        if (pending is { Task.IsCompleted: true } completed)
        {
            pending = null;
            Accept(completed);
        }
        RestartSupersededScrollReads();
        if (view is not null)
            PollSupplement();
        if (pending is null && ReadyToRead())
        {
            requested = false;
            pending = (ReadView(), Root, revision, clock());
            supplemental?.Poll(
                layoutRevision,
                () => ViewRequest(includeOtherApps: true),
                firstOnly: true
            );
            diagnostic?.Invoke(WindowDiagnosticReason.StartMenuViewRequested);
        }
    }

    private bool ReadyToRead() => requested && clock() >= requestedAt;

    private void RestartSupersededScrollReads()
    {
        if (!scrolled || !ReadyToRead())
            return;
        scrolled = false;
        // A virtualized list can keep the old view's provider call busy long
        // after the wheel has settled. Reopen its pipe before reading the new view.
        if (pending is { } previous && previous.Revision != revision)
        {
            pending = null;
            if (worker is not null)
            {
                worker.Dispose();
                worker = new("--start-launch-worker", 32768);
            }
            diagnostic?.Invoke(WindowDiagnosticReason.StartMenuReplySuperseded);
        }
        if (supplemental?.HasPendingReplyBefore(layoutRevision) == true)
        {
            supplemental.Dispose();
            supplemental = CreateSupplemental();
        }
    }

    private void UpdateCandidates()
    {
        if (Root == 0 || eligibleApps?.Invoke() is not { } ids)
            return;
        if (candidateAppIds.SequenceEqual(ids, StringComparer.OrdinalIgnoreCase))
            return;
        candidateAppIds = ids;
        layoutRevision++;
    }

    private void PollSupplement()
    {
        if (supplemental is not { } other)
            return;
        if (!layoutRechecked && other.HasUnusableReply(layoutRevision))
        {
            layoutRechecked = true;
            Schedule(0);
        }
        other.Poll(layoutRevision, () => ViewRequest(includeOtherApps: true));
    }

    private Task<StartMenuLaunchView?> ReadView() =>
        read?.Invoke(Root)
        ?? worker!.Read<StartMenuLaunchView>(ViewRequest(includeOtherApps: false));

    private string ViewRequest(bool includeOtherApps) =>
        JsonSerializer.Serialize(
            new StartMenuLaunchRequest(
                Root.ToInt64(),
                apps,
                includeOtherApps,
                CandidateAppIds: eligibleApps != null ? candidateAppIds : null
            )
        );

    private void RequestCatalog()
    {
        if (worker is null || readingCatalog is not null || apps.Count != 0)
            return;
        catalogWorker = new("--start-catalog-worker", 2048);
        readingCatalog = catalogWorker.Read<Dictionary<string, StandardApp>>("catalog");
    }

    private void TakeCatalog()
    {
        if (readingCatalog is not { IsCompleted: true } sample)
            return;
        readingCatalog = null;
        catalogWorker?.Dispose();
        catalogWorker = null;
        if (!sample.IsCompletedSuccessfully || sample.Result is not { Count: > 0 } result)
            return;
        apps = result;
        Schedule(0);
    }

    private void Accept((Task<StartMenuLaunchView?> Task, nint Root, long Revision, long At) read)
    {
        if (read.Revision != revision || read.Root != Root)
        {
            diagnostic?.Invoke(WindowDiagnosticReason.StartMenuReplySuperseded);
            return;
        }
        var sample = read.Task.IsCompletedSuccessfully ? read.Task.Result : null;
        if (sample is null || sample.Root != Root.ToInt64() || clock() - read.At > ReadDeadlineMs)
        {
            diagnostic?.Invoke(WindowDiagnosticReason.StartMenuViewUnavailable);
            requested = retry;
            retry = false;
            requestedAt = clock() + LayoutSettleMs;
            return;
        }
        InstallView(sample);
    }

    private void InstallView(StartMenuLaunchView sample)
    {
        if (view is not null && view.Layout != sample.Layout)
            layoutRevision++;
        view = sample;
        diagnostic?.Invoke(WindowDiagnosticReason.StartMenuViewAccepted);
        if (pointerRoot == Root)
            hovered = sample.At(pointer);
    }
}
