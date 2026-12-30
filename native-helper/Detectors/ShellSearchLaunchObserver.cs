using static NativeMethods;
using Point = NativeMethods.Point;

namespace ShortcutExpert.Detection;

internal sealed class ShellSearchLaunchObserver : IDisposable
{
    private const int LayoutSettleMs = 75;
    private const int ReadDeadlineMs = 1000;
    private static readonly int[] RetryDelaysMs = [75, 250, 500];
    private readonly Guid signalId = Guid.NewGuid();
    private readonly Func<long> clock;
    private readonly Func<nint, Task<ShellSearchView?>>? read;
    private readonly Action<WindowDiagnosticReason>? diagnostic;
    private readonly UiaWorker? worker;
    private readonly EventWaitHandle? changed;
    private SupplementalLaunchView<ShellSearchInspection.Reply>? supplemental;
    private ShellSearchView? view;
    private long readyAt;
    private long revision;
    private bool requested;
    private int retry;
    private bool detach;
    private bool started;
    private int? lastWorkerExit;
    private Pending? pending;
    internal nint Root { get; private set; }
    internal long Revision => revision;

    private sealed record Pending(Task<ShellSearchView?> Task, long Revision, long At, nint Root);

    internal ShellSearchLaunchObserver(
        Func<long> clock,
        Func<nint, Task<ShellSearchView?>>? read,
        Action<WindowDiagnosticReason>? diagnostic = null
    )
    {
        this.clock = clock;
        this.read = read;
        this.diagnostic = diagnostic;
        if (read is null)
        {
            worker = new("--search-launch-worker", 32768);
            changed = new(false, EventResetMode.AutoReset, ShellSearchChanges.SignalName(signalId));
        }
    }

    internal static bool IsSearch(nint root) =>
        root != 0
        && IsWindowVisible(root)
        && ShellLaunchSurfacePolicy.IsSearchImage(StandardAppWindow.Image(root));

    internal void Foreground(nint root)
    {
        if (root == Root)
            return;
        var next = IsSearch(root) ? root : 0;
        if (next != Root)
        {
            detach = next == 0 && started;
            supplemental?.Dispose();
            supplemental =
                next != 0 && worker is not null
                    ? new("--search-launch-worker", reply => reply.View is not null)
                    : null;
            Root = next;
            Invalidate();
        }
    }

    internal void WindowEvent(Observer.WindowEvent notification)
    {
        var (kind, window, _, _) = notification;
        if (kind == EVENT_SYSTEM_FOREGROUND)
        {
            Foreground(window);
            return;
        }
        if (Root == 0)
            return;
        if (ClosesSearch(notification))
        {
            Foreground(0);
            return;
        }
        if (ChangesView(kind) && InSearch(window))
            Invalidate();
    }

    private bool ClosesSearch(Observer.WindowEvent notification) =>
        notification.IsWindow
        && notification.Window == Root
        && notification.Kind is EVENT_OBJECT_HIDE or EVENT_OBJECT_CLOAKED or EVENT_OBJECT_DESTROY;

    private bool InSearch(nint window) => window == Root || GetAncestor(window, GA_ROOT) == Root;

    private static bool ChangesView(uint kind) =>
        kind
            is EVENT_OBJECT_VALUECHANGE
                or EVENT_OBJECT_REORDER
                or EVENT_OBJECT_CONTENTSCROLLED
                or EVENT_OBJECT_SHOW
                or EVENT_OBJECT_HIDE
                or EVENT_OBJECT_LOCATIONCHANGE;

    internal void Invalidate()
    {
        revision++;
        if (view is not null)
            diagnostic?.Invoke(WindowDiagnosticReason.SearchViewInvalidated);
        view = null;
        requested = Root != 0;
        retry = 0;
        readyAt = clock() + LayoutSettleMs;
    }

    internal ShellLaunchHit? Hit(nint root, Point point)
    {
        ReadChanges();
        TakeReply();
        ReadChanges();
        if (root == 0 || root != Root)
            return null;
        var item = view?.At(point) ?? OtherAppAt(point);
        return item is not null ? ShellLaunchHit.Verified(item) : null;
    }

    private ShellLaunchItem? OtherAppAt(Point point)
    {
        var other = supplemental?.AtRevision(revision)?.View;
        if (other?.Root != Root.ToInt64())
            return null;
        return other.At(point) is { Identity: not null } item ? item : null;
    }

    internal void Poll()
    {
        ReadChanges();
        TakeReply();
        if (view is not null)
            supplemental?.Poll(revision, () => $"{Root.ToInt64()} {signalId:N} supplement");
        if (pending is not null)
            return;
        if (detach)
        {
            detach = false;
            if (worker is not null)
                pending = new(Read(0), revision, clock(), 0);
            return;
        }
        if (requested && clock() >= readyAt)
        {
            requested = false;
            started = true;
            pending = new(Read(Root), revision, clock(), Root);
            diagnostic?.Invoke(WindowDiagnosticReason.SearchViewRequested);
        }
    }

    private void ReadChanges()
    {
        if (Root == 0)
            return;
        if (changed?.WaitOne(0) == true || WorkerExited())
            Invalidate();
    }

    private bool WorkerExited()
    {
        if (worker?.ExitedProcess is not { } exited || exited == lastWorkerExit)
            return false;
        lastWorkerExit = exited;
        return true;
    }

    private void TakeReply()
    {
        if (pending is not { Task.IsCompleted: true } reply)
            return;
        pending = null;
        if (!MatchesRequest(reply))
            return;
        if (Accept(reply))
            return;
        diagnostic?.Invoke(WindowDiagnosticReason.SearchViewUnavailable);
        // An update can arrive before Search's provider is ready to answer.
        // Bound retries to this revision; a quiet cached view never polls UIA.
        requested = retry < RetryDelaysMs.Length;
        if (requested)
            readyAt = clock() + RetryDelaysMs[retry++];
    }

    private bool MatchesRequest(Pending reply) =>
        Root != 0 && reply.Root == Root && reply.Revision == revision;

    private bool Accept(Pending reply)
    {
        if (clock() - reply.At is < 0 or > ReadDeadlineMs)
            return false;
        if (!reply.Task.IsCompletedSuccessfully)
            return false;
        if (reply.Task.Result is { } result && result.Root == Root.ToInt64())
        {
            view = result;
            diagnostic?.Invoke(WindowDiagnosticReason.SearchViewAccepted);
            return true;
        }
        return false;
    }

    private async Task<ShellSearchView?> Read(nint root) =>
        read is not null
            ? await read(root)
            : (
                await worker!.Read<ShellSearchInspection.Reply>(
                    $"{root.ToInt64()} {signalId:N}",
                    startIfMissing: root != 0
                )
            )?.View;

    public void Dispose()
    {
        supplemental?.Dispose();
        worker?.Dispose();
        changed?.Dispose();
    }
}
