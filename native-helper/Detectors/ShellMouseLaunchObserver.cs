using ShortcutExpert.Detection;
using static NativeMethods;
using Point = NativeMethods.Point;

internal sealed class ShellMouseLaunchObserver(DetectionSession session, CandidateSink sink)
    : IDisposable
{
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

    internal void Start(int epoch)
    {
        Stop();
        generation = epoch;
        worker = new("--shell-launch-worker", 512);
        timer.Tick += Tick;
        timer.Start();
    }

    internal void Stop()
    {
        timer.Stop();
        timer.Tick -= Tick;
        worker?.Dispose();
        worker = null;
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
            if (hit?.Item is { } previous && !previous.Contains(data.Point))
                hit = null;
            return false;
        }
        if ((data.Flags & (LLMHF_INJECTED | LLMHF_LOWER_IL_INJECTED)) != 0 || HasModifiers())
        {
            Reset();
            return false;
        }
        nint root = GetAncestor(WindowFromPhysicalPoint(data.Point), GA_ROOT);
        var sample = CurrentHit(root);
        if (message == WM_LBUTTONDOWN)
        {
            Diagnostic?.Invoke(WindowDiagnosticReason.ShellLaunchLeftPressObserved);
            if (hit?.Item?.Contains(data.Point) is true)
                Diagnostic?.Invoke(WindowDiagnosticReason.ShellLaunchPressAtSampledItem);
        }
        if (message is WM_LBUTTONDOWN or WM_RBUTTONDOWN)
            RecordStage(sample?.Stage);
        switch ((int)message)
        {
            case WM_RBUTTONDOWN:
                ClearInput();
                rightSource = sample?.Context ?? ShellContextSource.None;
                rightPoint = data.Point;
                rightAt = data.Time;
                return false;
            case RightUp:
                OpenContext(data);
                return false;
            case WM_LBUTTONDOWN:
                var item = HitItem(sample, data.Point);
                if (item is not null)
                    Diagnostic?.Invoke(WindowDiagnosticReason.ShellLaunchItemMatched);
                else if (context != ShellContextSource.None)
                    Reset();
                click.Down(
                    item is null
                        ? null
                        : new(
                            item,
                            GetForegroundWindow(),
                            data.Time,
                            DateTime.Now.ToString("yyyy-MM-dd"),
                            data.Point
                        )
                );
                return item is not null;
            case WM_LBUTTONUP:
                bool ownsPress = click.Pressed;
                var release = HitItem(sample, data.Point);
                if (
                    sample is null
                    && click.PressedItem is { } pressed
                    && pressed.Root == (long)root
                )
                    release = HitItem(new(pressed, ShellContextSource.None), data.Point);
                click.Up(
                    release,
                    data.Time,
                    GetDoubleClickTime(),
                    GetSystemMetrics(DoubleClickWidth),
                    GetSystemMetrics(DoubleClickHeight)
                );
                if (click.Waiting)
                    Diagnostic?.Invoke(WindowDiagnosticReason.ShellLaunchInputReleased);
                return ownsPress;
            default:
                Reset();
                return false;
        }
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

    private static ShellLaunchItem? HitItem(ShellLaunchHit? sample, Point point) =>
        sample?.Item is { } item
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
        contextAt = Environment.TickCount64;
        if (context != ShellContextSource.None)
            Diagnostic?.Invoke(WindowDiagnosticReason.ShellLaunchContextOpened);
        rightSource = ShellContextSource.None;
        hit = null;
        readRoot = 0;
        nextRead = 0;
    }

    private void ClearInput()
    {
        click.Reset();
        context = ShellContextSource.None;
        rightSource = ShellContextSource.None;
    }

    private ShellLaunchHit? CurrentHit(nint root) =>
        root != 0
        && root == hitRoot
        && Environment.TickCount64 - cacheAt <= (hit?.Item is null ? FreshMs : VerifiedFreshMs)
            ? hit
            : null;

    private static bool HasModifiers() =>
        GetAsyncKeyState(VK_CONTROL) < 0
        || GetAsyncKeyState(VK_SHIFT) < 0
        || GetAsyncKeyState(VK_MENU) < 0
        || GetAsyncKeyState(VK_LWIN) < 0
        || GetAsyncKeyState(VK_RWIN) < 0;

    private void Tick(object? sender, EventArgs args)
    {
        long now = Environment.TickCount64;
        if (context != ShellContextSource.None && now - contextAt > 10000)
            Reset();
        TakeSample(now);
        if (click.Waiting)
            ConfirmActive();
        if (
            worker is { } provider
            && reading is null
            && now >= nextRead
            && GetPhysicalCursorPos(out Point point)
        )
        {
            readRoot = GetAncestor(WindowFromPhysicalPoint(point), GA_ROOT);
            readContext = context;
            readAt = now;
            nextRead = now + ReadIntervalMs;
            reading = provider.Read<ShellLaunchHit>($"{point.X} {point.Y} {context}");
        }
    }

    private void TakeSample(long now)
    {
        if (reading is not { IsCompleted: true } sample)
            return;
        reading = null;
        long elapsed = now - readAt;
        var result =
            sample.IsCompletedSuccessfully
            && readRoot != 0
            && readContext == context
            && elapsed is >= 0 and <= ReadDeadlineMs
                ? sample.Result
                : null;
        if (result is null && hitRoot == readRoot && now - cacheAt <= VerifiedFreshMs)
            return;
        hit = result;
        hitRoot = readRoot;
        cacheAt = now;
    }

    internal void ConfirmActive()
    {
        if (!click.Waiting)
            return;
        nint target = GetForegroundWindow();
        var actual = StandardAppWindow.Identify(target);
        if (GetForegroundWindow() != target)
            return;
        uint time = unchecked((uint)Environment.TickCount);
        if (click.Foreground(target, actual, time) is not { } match)
            return;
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
        Reset();
    }

    public void Dispose()
    {
        Stop();
        timer.Dispose();
    }
}
