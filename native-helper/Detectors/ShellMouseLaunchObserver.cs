using static NativeMethods;
using Point = NativeMethods.Point;

namespace ShortcutExpert.Detection;

internal sealed class ShellMouseLaunchObserver(
    DetectionSession session,
    CandidateSink sink,
    Func<string, Task<ShellLaunchHit?>>? readShell = null,
    Func<long>? now = null,
    Func<nint, Task<StartMenuLaunchView?>>? readStart = null,
    Func<nint, Task<ShellSearchView?>>? readSearch = null
) : IDisposable
{
    private readonly Func<long> clock = now ?? (() => Environment.TickCount64);
    private const int FreshMs = 450;
    private const int VerifiedFreshMs = 900;
    private const int ReadDeadlineMs = 1000;
    private const int ReadIntervalMs = 125;
    private const int RightUp = 0x205;
    private const int MouseMove = 0x200;
    private const int DoubleClickWidth = 36;
    private const int DoubleClickHeight = 37;
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 50 };
    private readonly ShellLaunchClick click = new();
    private UiaWorker? worker;
    private StartMenuLaunchObserver? start;
    private ShellSearchLaunchObserver? search;
    private long searchPressRevision;
    private Task<ShellLaunchHit?>? reading;
    private long readAt,
        nextRead,
        cacheAt,
        contextAt;
    private ShellLaunchHit? hit;
    private nint hitRoot,
        readRoot;
    private Point rightPoint;
    private uint rightAt;
    private ShellContextSource context,
        rightSource,
        readContext;
    private int generation;
    internal Action<WindowDiagnosticReason>? Diagnostic { get; init; }
    internal bool Waiting => click.Waiting;
    internal bool WaitingForStandard => click.Waiting && click.PendingIdentity is null;

    internal void Start(int epoch)
    {
        Stop();
        generation = epoch;
        worker = new("--shell-launch-worker", 512);
        start = new(readStart, clock, Diagnostic);
        start.Start();
        search = new(clock, readSearch, Diagnostic);
        search.Foreground(GetForegroundWindow());
        if (GetPhysicalCursorPos(out Point point))
            start.Move(RootAt(point), point);
        timer.Tick += Tick;
        timer.Start();
    }

    internal void Stop()
    {
        timer.Stop();
        timer.Tick -= Tick;
        worker?.Dispose();
        worker = null;
        start?.Stop();
        start = null;
        search?.Dispose();
        search = null;
        reading = null;
        generation = 0;
        Reset();
    }

    internal void Reset()
    {
        ClearInput();
        hit = null;
        readRoot = 0;
        nextRead = 0;
        start?.Invalidate();
        search?.Invalidate();
    }

    internal void Key(bool down, uint flags)
    {
        if (down || (flags & (LLKHF_INJECTED | LLKHF_LOWER_IL_INJECTED)) != 0)
            Reset();
    }

    internal bool Mouse(nint message, MouseData data)
    {
        if (generation == 0)
            return false;
        if (message == MouseMove)
        {
            PointerMoved(data.Point);
            return false;
        }
        if ((data.Flags & (LLMHF_INJECTED | LLMHF_LOWER_IL_INJECTED)) != 0 || HasModifiers())
        {
            Reset();
            return false;
        }
        return DispatchButton(message, data);
    }

    private bool DispatchButton(nint message, MouseData data)
    {
        nint root = RootAt(data.Point);
        if (SearchAt(root) is { } found)
        {
            SearchButton(message, data, found);
            return true;
        }
        if (StartAt(root, data.Point) is { } menu)
        {
            StartButton(message, data, menu);
            return true;
        }
        var sample = CurrentHit(root);
        return message switch
        {
            WM_LBUTTONDOWN => PressLaunchItem(data, sample),
            WM_LBUTTONUP => ReleaseLaunchItem(data, sample, root),
            _ => ContextButton(message, data, sample),
        };
    }

    private void PointerMoved(Point point)
    {
        start?.Move(RootAt(point), point);
        if (hit?.Item is { } previous && !previous.Contains(point))
            hit = null;
    }

    private static nint RootAt(Point point) => GetAncestor(WindowFromPhysicalPoint(point), GA_ROOT);

    private ShellSearchLaunchObserver? SearchAt(nint root)
    {
        if (root == 0 || context != ShellContextSource.None)
            return null;
        return search?.Root == root ? search : null;
    }

    private StartMenuLaunchObserver? StartAt(nint root, Point point)
    {
        if (context != ShellContextSource.None || start is not { } menu || root == 0)
            return null;
        menu.Move(root, point);
        return root == menu.Root ? menu : null;
    }

    private void StartButton(nint message, MouseData data, StartMenuLaunchObserver menu)
    {
        var sample = menu.Hit(menu.Root, data.Point);
        if (message == WM_LBUTTONDOWN && sample is not null)
        {
            PressLaunchItem(data, sample);
            return;
        }
        if (message == WM_LBUTTONUP)
        {
            if (click.PressedItem?.Route == StandardAppLaunchRoute.StartClick)
            {
                ReleaseLaunchItem(data, sample, menu.Root);
                return;
            }
            if (click.StartResultPending)
                return;
        }
        // A non-launch click can expand a folder or switch views. Invalidate
        // on both edges so reads begun while it was down cannot be reused.
        InvalidateStart();
        click.Reset();
    }

    private void SearchButton(nint message, MouseData data, ShellSearchLaunchObserver menu)
    {
        var sample = menu.Hit(menu.Root, data.Point);
        if (message == WM_LBUTTONDOWN && sample is not null)
        {
            searchPressRevision = menu.Revision;
            PressLaunchItem(data, sample);
            return;
        }
        if (message == WM_LBUTTONUP && PressedSearch())
        {
            ReleaseLaunchItem(
                data,
                menu.Revision == searchPressRevision ? sample : null,
                menu.Root
            );
            return;
        }
        if (message == WM_LBUTTONUP && click.SearchResultPending)
            return;
        if (message == WM_LBUTTONDOWN)
            Diagnostic?.Invoke(WindowDiagnosticReason.SearchPressWithoutView);
        // Filter clicks and wheel input may change a row before UIA publishes
        // its new position or identity.
        menu.Invalidate();
        click.Reset();
    }

    private bool PressedSearch() => click.PressedItem?.Route == StandardAppLaunchRoute.SearchClick;

    internal void WindowEvent(Observer.WindowEvent notification)
    {
        search?.WindowEvent(notification);
        LaunchWindowLifecycle(notification);
        if (notification.Kind == EVENT_SYSTEM_FOREGROUND && PendingShellResult())
            LaunchForegroundEvent(notification);
        if (start is not { } menu)
            return;
        StartMenuEvent(menu, notification);
    }

    private void LaunchForegroundEvent(Observer.WindowEvent notification)
    {
        if (click.PendingIdentity is not { } identity)
        {
            ConfirmActive();
            return;
        }
        var window = notification.Window;
        uint thread = GetWindowThreadProcessId(window, out uint process);
        if (thread == 0 || thread != notification.Source.Thread)
            process = 0;
        var activation = new LaunchForeground(window, null, notification.Time, process);
        if (EndsInExistingWindow(activation, identity))
        {
            click.Reset();
            return;
        }
        click.ObserveForeground(window, notification.Time);
        ConfirmActive();
    }

    private bool EndsInExistingWindow(LaunchForeground activation, LaunchIdentity identity) =>
        click.ExistingActivation(activation)
        // If an old foreground window cannot be reopened, do not attribute a later
        // new window to this click after an unresolved competing activation.
        && (
            activation.MatchedProcess == 0
            || LaunchIdentityWindow.Matches(activation.Window, identity, requireVisible: false)
        );

    private void LaunchWindowLifecycle(Observer.WindowEvent notification)
    {
        if (click.PendingIdentity is null || !notification.IsWindow)
            return;
        var (kind, window, _, _) = notification;
        if (kind == EVENT_OBJECT_DESTROY)
            click.Destroyed(window);
        if (kind == EVENT_OBJECT_CREATE && GetAncestor(window, GA_ROOT) == window)
            TrackCreatedWindow(window, notification.Time);
    }

    private void TrackCreatedWindow(nint window, uint at)
    {
        if (GetWindowThreadProcessId(window, out var process) != 0)
            click.Created(window, process, at);
    }

    private bool PendingShellResult() => click.SearchResultPending || click.StartResultPending;

    private void StartMenuEvent(StartMenuLaunchObserver menu, Observer.WindowEvent notification)
    {
        switch (menu.Change(notification))
        {
            case StartMenuChange.Closed:
                menu.Close();
                CancelStartPress();
                break;
            case StartMenuChange.Opened:
                menu.Open(notification.Window);
                CancelStartPress();
                break;
            case StartMenuChange.Layout:
                InvalidateStart();
                break;
        }
    }

    private void InvalidateStart()
    {
        start?.Invalidate();
        CancelStartPress();
    }

    private void CancelStartPress()
    {
        if (click.PressedItem?.Route == StandardAppLaunchRoute.StartClick)
            click.Reset();
    }

    private bool ContextButton(nint message, MouseData data, ShellLaunchHit? sample)
    {
        if (message == WM_RBUTTONDOWN)
        {
            RecordStage(sample?.Stage);
            ClearInput();
            rightSource = sample?.Context ?? ShellContextSource.None;
            rightPoint = data.Point;
            rightAt = data.Time;
        }
        else if (message == RightUp)
            OpenContext(data);
        else
            Reset();
        return false;
    }

    private bool PressLaunchItem(MouseData data, ShellLaunchHit? sample)
    {
        Diagnostic?.Invoke(WindowDiagnosticReason.ShellLaunchLeftPressObserved);
        RecordStage(sample?.Stage);
        if (hit?.Item?.Contains(data.Point) is true)
            Diagnostic?.Invoke(WindowDiagnosticReason.ShellLaunchPressAtSampledItem);
        var item = HitItem(sample?.Item, data.Point);
        if (item is null)
        {
            if (context != ShellContextSource.None)
                Reset();
            click.Down(null);
            return false;
        }
        var baseline = item.Identity is null ? null : TaskbarLaunchWindows.Capture();
        if (item.Identity is not null && baseline is null)
        {
            click.Down(null);
            return false;
        }
        Diagnostic?.Invoke(WindowDiagnosticReason.ShellLaunchItemMatched);
        click.Down(
            new(
                item,
                baseline?.Foreground ?? GetForegroundWindow(),
                data.Time,
                DateTime.Now.ToString("yyyy-MM-dd"),
                data.Point,
                baseline
            )
        );
        return true;
    }

    private bool ReleaseLaunchItem(MouseData data, ShellLaunchHit? sample, nint root)
    {
        bool ownsPress = click.Pressed;
        if (!ownsPress && click.StartResultPending)
            return false;
        var item = sample?.Item;
        if (
            sample is null
            && click.PressedItem is { } pressed
            && pressed.Root == (long)root
            && pressed.Route
                is not (StandardAppLaunchRoute.StartClick or StandardAppLaunchRoute.SearchClick)
        )
            item = pressed;
        click.Up(
            HitItem(item, data.Point),
            data.Time,
            GetDoubleClickTime(),
            GetSystemMetrics(DoubleClickWidth),
            GetSystemMetrics(DoubleClickHeight)
        );
        if (click.Waiting)
            Diagnostic?.Invoke(WindowDiagnosticReason.ShellLaunchInputReleased);
        return ownsPress;
    }

    private void RecordStage(ShellReadStage? stage)
    {
        if (stage is >= ShellReadStage.Surface)
            Diagnostic?.Invoke(WindowDiagnosticReason.ShellLaunchSurfaceMatched);
        if (stage is >= ShellReadStage.Element)
            Diagnostic?.Invoke(WindowDiagnosticReason.ShellLaunchElementReached);
        if (stage is ShellReadStage.RecognizedCaption)
            Diagnostic?.Invoke(WindowDiagnosticReason.ShellLaunchUnverifiedCaption);
    }

    private static ShellLaunchItem? HitItem(ShellLaunchItem? item, Point point) =>
        item is not null
        && item.Contains(point)
        && GetWindowThreadProcessId((nint)item.Root, out uint process) != 0
        && process == item.Process
            ? item
            : null;

    private void OpenContext(MouseData data)
    {
        bool samePoint =
            Math.Abs(data.Point.X - rightPoint.X) <= 3
            && Math.Abs(data.Point.Y - rightPoint.Y) <= 3;
        bool timely = unchecked(data.Time - rightAt) <= 700;
        context = samePoint && timely ? rightSource : ShellContextSource.None;
        contextAt = clock();
        if (context != ShellContextSource.None)
            Diagnostic?.Invoke(WindowDiagnosticReason.ShellLaunchContextOpened);
        rightSource = ShellContextSource.None;
        hit = null;
        readRoot = 0;
        nextRead = 0;
    }

    private void ClearInput()
    {
        if (click.StartResultPending)
            Diagnostic?.Invoke(WindowDiagnosticReason.StartMenuResultCancelled);
        click.Reset();
        context = ShellContextSource.None;
        rightSource = ShellContextSource.None;
    }

    private ShellLaunchHit? CurrentHit(nint root) =>
        root != 0
        && root == hitRoot
        && clock() - cacheAt <= (hit?.Item is null ? FreshMs : VerifiedFreshMs)
            ? hit
            : null;

    private static bool HasModifiers() =>
        GetAsyncKeyState(VK_CONTROL) < 0
        || GetAsyncKeyState(VK_SHIFT) < 0
        || GetAsyncKeyState(VK_MENU) < 0
        || GetAsyncKeyState(VK_LWIN) < 0
        || GetAsyncKeyState(VK_RWIN) < 0;

    private void Tick(object? sender, EventArgs args) => Poll();

    internal void Poll()
    {
        long now = clock();
        start?.Poll();
        search?.Poll();
        if (context != ShellContextSource.None && now - contextAt > 10000)
            Reset();
        TakeSample(now);
        if (click.Waiting)
            ConfirmActive();
        PollShellReader(now);
    }

    private void PollShellReader(long now)
    {
        if (worker is not { } provider || reading is not null || now < nextRead)
            return;
        if (!GetPhysicalCursorPos(out Point point))
            return;
        readRoot = RootAt(point);
        if (HasSurfaceView(readRoot))
            return;
        readContext = context;
        readAt = now;
        nextRead = now + ReadIntervalMs;
        string request = $"{point.X} {point.Y} {context}";
        reading = readShell?.Invoke(request) ?? provider.Read<ShellLaunchHit>(request);
    }

    private bool HasSurfaceView(nint root)
    {
        if (context != ShellContextSource.None || root == 0)
            return false;
        return root == start?.Root || root == search?.Root;
    }

    private void TakeSample(long now)
    {
        if (reading is not { IsCompleted: true } sample)
            return;
        reading = null;
        long elapsed = now - readAt;
        var result = ValidSample(sample, elapsed);
        if (result is null && hitRoot == readRoot && now - cacheAt <= VerifiedFreshMs)
            return;
        hit = result;
        hitRoot = readRoot;
        cacheAt = now;
    }

    private ShellLaunchHit? ValidSample(Task<ShellLaunchHit?> sample, long elapsed)
    {
        if (!sample.IsCompletedSuccessfully || elapsed is < 0 or > ReadDeadlineMs)
            return null;
        if (readRoot == 0 || readContext != context)
            return null;
        var result = sample.Result;
        return result?.Item?.Route == StandardAppLaunchRoute.SearchClick ? null : result;
    }

    internal void ConfirmActive()
    {
        if (!click.Waiting)
            return;
        nint target = GetForegroundWindow();
        var actual = StandardAppWindow.Identify(target);
        uint matchedProcess = actual is null ? GenericMatch(target) : 0;
        if (GetForegroundWindow() != target)
            return;
        uint time = unchecked((uint)clock());
        if (
            click.Foreground(new(target, actual, time, matchedProcess), Diagnostic) is not { } match
        )
            return;
        Publish(match);
        Reset();
    }

    private void Publish(ShellLaunchClick.Match match)
    {
        Diagnostic?.Invoke(WindowDiagnosticReason.ShellLaunchResultMatched);
        int transaction = session.Allocator(generation)();
        if (transaction != 0)
            sink.Submit(
                new(
                    generation,
                    transaction,
                    match.Date,
                    "mouse",
                    "independent-results",
                    false,
                    false,
                    new IndependentResultsEvidence(true, true, true, [match.Proof])
                )
            );
    }

    private uint GenericMatch(nint target) =>
        click.PendingIdentity is { } identity
        && GetWindowThreadProcessId(target, out uint process) != 0
        && LaunchIdentityWindow.Matches(target, identity)
        && GetWindowThreadProcessId(target, out uint current) != 0
        && current == process
            ? process
            : 0;

    public void Dispose()
    {
        Stop();
        timer.Dispose();
    }
}
