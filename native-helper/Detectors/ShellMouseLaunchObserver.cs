using static NativeMethods;
using Point = NativeMethods.Point;

namespace ShortcutExpert.Detection;

internal sealed class ShellMouseLaunchObserver(
    DetectionSession session,
    CandidateSink sink,
    Func<string, Task<ShellLaunchHit?>>? readShell = null,
    Func<long>? now = null,
    Func<nint, Task<StartMenuLaunchView?>>? readStart = null,
    Func<nint, Task<ShellSearchView?>>? readSearch = null,
    ShellTaskbarLaunchObserver? taskbarLaunch = null,
    Func<bool>? shiftOnly = null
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
    internal bool WaitingForStandard => Waiting && click.Taskbar is null;
    internal bool MenuInput { get; private set; }

    internal void Start(int epoch)
    {
        Stop();
        generation = epoch;
        worker = new("--shell-launch-worker", 512);
        start = new(
            readStart,
            clock,
            Diagnostic,
            eligibleApps: taskbarLaunch == null ? null : taskbarLaunch.StartCandidateIds
        );
        start.Start();
        pointerActiveUntil = clock() + 2000;
        taskbarLaunch?.PollPins(active: true);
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
        taskbarLaunch?.Dispose();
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
        MenuInput = false;
        if (generation == 0)
            return false;
        if (message == MouseMove)
        {
            PointerMoved(data.Point);
            return false;
        }
        bool injected = (data.Flags & (LLMHF_INJECTED | LLMHF_LOWER_IL_INJECTED)) != 0;
        if (injected)
            return CancelButton();
        if (message is WM_LBUTTONDOWN or WM_LBUTTONUP && ShiftClickAllowed())
            return ShiftButton(message, data);
        if (HasModifiers() || click.PressedItem?.Route == StandardAppLaunchRoute.TaskbarClick)
            return CancelButton();
        return DispatchButton(message, data);
    }

    private bool CancelButton()
    {
        Reset();
        return false;
    }

    private bool ShiftClickAllowed() =>
        shiftOnly?.Invoke() == true && GetAsyncKeyState(VK_SHIFT) < 0 && !OtherModifiers();

    private bool ShiftButton(nint message, MouseData data)
    {
        nint root = RootAt(data.Point);
        var item = taskbarLaunch?.ShiftItem(root, data.Point);
        if (item is null)
        {
            Reset();
            return false;
        }
        if (message == WM_LBUTTONDOWN)
            return PressItem(data, item, IndependentTaskbarRoute.TaskbarShiftClick);
        if (click.PressedItem != item)
        {
            Reset();
            return false;
        }
        return ReleaseLaunchItem(data, null, root) && click.Waiting;
    }

    private bool DispatchButton(nint message, MouseData data)
    {
        nint root = RootAt(data.Point);
        if (SearchAt(root) is { } found)
        {
            MenuInput = true;
            return SearchButton(message, data, found);
        }
        if (StartAt(root, data.Point) is { } menu)
        {
            MenuInput = true;
            return StartButton(message, data, menu);
        }
        var sample = CurrentHit(root);
        return message switch
        {
            WM_LBUTTONDOWN => PressLaunchItem(data, sample, null),
            WM_LBUTTONUP => ReleaseLaunchItem(data, sample, root),
            _ => ContextButton(message, data, sample),
        };
    }

    private long pointerActiveUntil;

    private void PointerMoved(Point point)
    {
        pointerActiveUntil = clock() + 750;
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

    private bool StartButton(nint message, MouseData data, StartMenuLaunchObserver menu)
    {
        if (message == WM_MOUSEWHEEL)
        {
            menu.Scroll();
            click.Reset();
            return false;
        }
        var sample = menu.Hit(menu.Root, data.Point);
        if (message == WM_LBUTTONDOWN && sample is not null)
            return PressLaunchItem(data, sample, IndependentTaskbarRoute.StartClick);
        if (message == WM_LBUTTONUP)
        {
            if (click.PressedItem?.Route == StandardAppLaunchRoute.StartClick)
                return ReleaseLaunchItem(data, sample, menu.Root);
            if (click.StartResultPending)
                return false;
        }
        // A non-launch click can expand a folder or switch views. Invalidate
        // on both edges so reads begun while it was down cannot be reused.
        InvalidateStart();
        click.Reset();
        return false;
    }

    private bool SearchButton(nint message, MouseData data, ShellSearchLaunchObserver menu)
    {
        var sample = menu.Hit(menu.Root, data.Point);
        if (message == WM_LBUTTONDOWN && sample is not null)
        {
            searchPressRevision = menu.Revision;
            return PressLaunchItem(data, sample, IndependentTaskbarRoute.SearchClick);
        }
        if (message == WM_LBUTTONUP && PressedSearch())
            return ReleaseLaunchItem(data, CurrentSearchHit(menu, sample), menu.Root);
        if (message == WM_LBUTTONUP && click.SearchResultPending)
            return false;
        if (message == WM_LBUTTONUP)
            taskbarLaunch?.CompetingShellClick();
        if (message == WM_LBUTTONDOWN)
            Diagnostic?.Invoke(WindowDiagnosticReason.SearchPressWithoutView);
        // Filter clicks and wheel input may change a row before UIA publishes
        // its new position or identity.
        menu.Invalidate();
        click.Reset();
        return false;
    }

    private ShellLaunchHit? CurrentSearchHit(
        ShellSearchLaunchObserver menu,
        ShellLaunchHit? sample
    ) => menu.Revision == searchPressRevision ? sample : null;

    private bool PressedSearch() => click.PressedItem?.Route == StandardAppLaunchRoute.SearchClick;

    internal void WindowEvent(Observer.WindowEvent notification)
    {
        search?.WindowEvent(notification);
        taskbarLaunch?.WindowChanged(notification);
        if (click.Taskbar is { } launch)
            ShellTaskbarLaunchObserver.WindowEvent(launch, notification);
        if (notification.Kind == EVENT_SYSTEM_FOREGROUND && PendingShellResult())
            ConfirmActive();
        if (start is not { } menu)
            return;
        StartMenuEvent(menu, notification);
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

    private bool PressLaunchItem(
        MouseData data,
        ShellLaunchHit? sample,
        IndependentTaskbarRoute? route
    )
    {
        Diagnostic?.Invoke(WindowDiagnosticReason.ShellLaunchLeftPressObserved);
        RecordStage(sample?.Stage);
        if (hit?.Item?.Contains(data.Point) is true)
            Diagnostic?.Invoke(WindowDiagnosticReason.ShellLaunchPressAtSampledItem);
        return PressItem(data, HitItem(sample?.Item, data.Point), route);
    }

    private bool PressItem(MouseData data, ShellLaunchItem? item, IndependentTaskbarRoute? route)
    {
        if (item is null)
        {
            if (context != ShellContextSource.None)
                Reset();
            click.Down(null);
            return false;
        }
        string date = DateTime.Now.ToString("yyyy-MM-dd");
        var launch =
            item.Identity is { } identity && route is { } confirmed
                ? taskbarLaunch?.Begin(identity, confirmed, data.Time, date)
                : null;
        if (item.Identity is not null && launch is null)
        {
            taskbarLaunch?.CompetingShellClick();
            click.Down(null);
            return false;
        }
        Diagnostic?.Invoke(WindowDiagnosticReason.ShellLaunchItemMatched);
        click.Down(new(item, GetForegroundWindow(), data.Time, date, data.Point, launch));
        return true;
    }

    private bool ReleaseLaunchItem(MouseData data, ShellLaunchHit? sample, nint root)
    {
        bool ownsPress = click.Pressed;
        bool menuPress =
            click.PressedItem?.Route
            is StandardAppLaunchRoute.StartClick
                or StandardAppLaunchRoute.SearchClick;
        if (!ownsPress && click.StartResultPending)
            return false;
        click.Up(
            HitItem(ReleaseItem(sample, root), data.Point),
            data.Time,
            GetDoubleClickTime(),
            GetSystemMetrics(DoubleClickWidth),
            GetSystemMetrics(DoubleClickHeight)
        );
        if (click.Waiting)
        {
            if (click.Taskbar is { } launch)
                taskbarLaunch?.Release(launch, data.Time);
            Diagnostic?.Invoke(WindowDiagnosticReason.ShellLaunchInputReleased);
        }
        else if (menuPress)
            taskbarLaunch?.CompetingShellClick();
        return ownsPress;
    }

    private ShellLaunchItem? ReleaseItem(ShellLaunchHit? sample, nint root)
    {
        if (sample is not null)
            return sample.Item;
        var item = click.PressedItem;
        return
            item?.Root == (long)root
            && item.Route
                is not (StandardAppLaunchRoute.StartClick or StandardAppLaunchRoute.SearchClick)
            ? item
            : null;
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

    private static bool HasModifiers() => OtherModifiers() || GetAsyncKeyState(VK_SHIFT) < 0;

    private static bool OtherModifiers() =>
        GetAsyncKeyState(VK_CONTROL) < 0
        || GetAsyncKeyState(VK_MENU) < 0
        || GetAsyncKeyState(VK_LWIN) < 0
        || GetAsyncKeyState(VK_RWIN) < 0;

    private void Tick(object? sender, EventArgs args) => Poll();

    internal void Poll()
    {
        long now = clock();
        start?.Poll();
        search?.Poll();
        taskbarLaunch?.PollPins(NeedsLaunchInventory(now));
        if (context != ShellContextSource.None && now - contextAt > 10000)
            Reset();
        TakeSample(now);
        if (click.Waiting)
            ConfirmActive();
        PollShellReader(now);
    }

    private bool NeedsLaunchInventory(long now) =>
        now <= pointerActiveUntil
        || shiftOnly?.Invoke() == true
        || click.Taskbar is not null
        || start is { Root: not 0 }
        || search is { Root: not 0 }
        || PointerOverButton();

    private bool PointerOverButton() =>
        GetPhysicalCursorPos(out Point point)
        && taskbarLaunch?.OverButton(RootAt(point), point) == true;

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
        if (click.Taskbar is { } launch)
        {
            ConfirmTaskbarLaunch(launch);
            return;
        }
        nint target = GetForegroundWindow();
        var actual = StandardAppWindow.Identify(target);
        if (GetForegroundWindow() != target)
            return;
        uint time = unchecked((uint)clock());
        if (click.Foreground(target, actual, time, Diagnostic) is not { } match)
            return;
        Publish(match.Proof, match.Date);
    }

    private void ConfirmTaskbarLaunch(ShellTaskbarLaunch launch)
    {
        uint time = unchecked((uint)clock());
        if (!click.Expire(time, Diagnostic) && taskbarLaunch?.Confirm(launch, time) is { } proof)
            Publish(proof, launch.Date);
    }

    private void Publish(IndependentProof proof, string date)
    {
        Diagnostic?.Invoke(WindowDiagnosticReason.ShellLaunchResultMatched);
        int transaction = session.Allocator(generation)();
        if (transaction != 0)
            sink.Submit(
                new(
                    generation,
                    transaction,
                    date,
                    "mouse",
                    "independent-results",
                    false,
                    false,
                    new IndependentResultsEvidence(true, true, true, [proof])
                )
            );
        Reset();
    }

    public void Dispose()
    {
        Stop();
        timer.Dispose();
    }
}
