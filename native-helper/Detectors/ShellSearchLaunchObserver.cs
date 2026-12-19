using static NativeMethods;
using Point = NativeMethods.Point;

namespace ShortcutExpert.Detection;

internal sealed class ShellSearchLaunchObserver : IDisposable
{
    private const int LayoutSettleMs = 75;
    private const int PressReadBudgetMs = 75;
    private const int ReadDeadlineMs = 1000;
    private static readonly int[] RetryDelaysMs = [75, 250, 500];
    private readonly Guid signalId = Guid.NewGuid();
    private readonly Func<long> clock;
    private readonly Func<nint, Task<ShellSearchView?>>? read;
    private readonly Action<Task, int> waitForRead;
    private readonly Action<WindowDiagnosticReason>? diagnostic;
    private readonly UiaWorker? worker;
    private readonly EventWaitHandle? changed;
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
        Action<WindowDiagnosticReason>? diagnostic = null,
        Action<Task, int>? waitForRead = null
    )
    {
        this.clock = clock;
        this.read = read;
        this.waitForRead = waitForRead ?? ((task, budget) => Task.WaitAny([task], budget));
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

    internal ShellLaunchHit? Hit(nint root, Point point, bool pressing = false)
    {
        ReadCurrentView();
        if (root == 0 || root != Root)
            return null;
        if (view is not null)
            return VerifiedHit(view.At(point));
        if (!pressing)
            return null;
        return VerifiedHit(RecentAtPress(point));
    }

    private static ShellLaunchHit? VerifiedHit(ShellLaunchItem? item) =>
        item is null ? null : ShellLaunchHit.Verified(item);

    private void ReadCurrentView()
    {
        ReadChanges();
        TakeReply();
        ReadChanges();
    }

    // A click can arrive after the layout has settled, while the worker is
    // still reading the current revision or before the next polling tick.
    private ShellLaunchItem? RecentAtPress(Point point)
    {
        long now = clock();
        if (now < readyAt)
            return null;
        long deadline = now + PressReadBudgetMs;
        if (pending is { } previous && !MatchesRequest(previous))
            WaitForReply(previous, deadline);
        if (clock() >= deadline)
            return null;
        RequestIfReady();
        if (pending is { } current && MatchesRequest(current))
            WaitForReply(current, deadline);
        return clock() < deadline ? view?.At(point, ShellSearchSection.Recent) : null;
    }

    private void WaitForReply(Pending reply, long deadline)
    {
        long remaining = Math.Min(deadline, reply.At + ReadDeadlineMs) - clock();
        if (remaining > 0)
            waitForRead(reply.Task, (int)remaining);
        ReadCurrentView();
    }

    internal void Poll()
    {
        ReadCurrentView();
        if (pending is not null)
            return;
        if (detach)
        {
            detach = false;
            if (worker is not null)
                pending = new(Read(0), revision, clock(), 0);
            return;
        }
        RequestIfReady();
    }

    private void RequestIfReady()
    {
        if (pending is not null || !requested)
            return;
        if (clock() < readyAt)
            return;
        requested = false;
        started = true;
        pending = new(Read(Root), revision, clock(), Root);
        diagnostic?.Invoke(WindowDiagnosticReason.SearchViewRequested);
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

    private async Task<ShellSearchView?> Read(nint root)
    {
        if (read is not null)
            return await read(root).ConfigureAwait(false);
        var reply = await Task.Run(() =>
                worker!.Read<ShellSearchInspection.Reply>(
                    $"{root.ToInt64()} {signalId:N}",
                    startIfMissing: root != 0
                )
            )
            .ConfigureAwait(false);
        return reply?.View;
    }

    public void Dispose()
    {
        worker?.Dispose();
        changed?.Dispose();
    }
}
