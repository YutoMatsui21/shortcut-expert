using static NativeMethods;
using Point = NativeMethods.Point;

namespace ShortcutExpert.Detection;

// Message-thread state only. Polling completions are consumed here, never on a hook callback.
internal sealed class TaskbarInputObserver(
    TaskbarDetector detector,
    Func<long> now,
    Func<Task<TaskbarSnapshot>>? readSnapshot = null,
    Func<Task<int>>? readPins = null
) : IDisposable
{
    private readonly System.Windows.Forms.Timer timer = new()
    {
        Interval = TaskbarDetector.NeutralPollMilliseconds,
    };
    private TaskbarDetector.Query? readingIdentity;
    private TaskbarQuery? query;
    private Task<TaskbarSnapshot>? reading;
    private Task<int>? readingPin;
    private bool standardAppPresent;
    private int verifiedPins;
    private long readingPinAt;
    private long verifiedPinAt;
    private long nextPinQuery;
    private int generation;
    private long nextQuery;
    private static readonly int[] neutral =
    [
        0x5b,
        0x5c,
        0x10,
        0x11,
        0x12,
        0xa0,
        0xa1,
        0xa2,
        0xa3,
        0xa4,
        0xa5,
        0x30,
        0x31,
        0x32,
        0x33,
        0x34,
        0x35,
        0x36,
        0x37,
        0x38,
        0x39,
    ];

    internal void Start(int epoch)
    {
        Stop();
        generation = epoch;
        detector.Start(epoch);
        query = new();
        detector.Neutral(neutral.All(k => GetAsyncKeyState(k) >= 0));
        timer.Tick += Tick;
        timer.Start();
        nextQuery = now();
    }

    internal void Stop()
    {
        timer.Stop();
        timer.Tick -= Tick;
        generation = 0;
        query?.Dispose();
        query = null;
        reading = null;
        readingIdentity = null;
        readingPin = null;
        standardAppPresent = false;
        verifiedPins = 0;
        nextPinQuery = 0;
        detector.Stop();
    }

    internal void Key(uint key, bool down, uint flags)
    {
        if (generation == 0)
            return;
        bool injected = (flags & (LLKHF_INJECTED | LLKHF_LOWER_IL_INJECTED)) != 0;
        detector.Key(
            new(key, down, injected, OtherModifiers())
            {
                Shift = GetAsyncKeyState(VK_SHIFT) < 0,
                WinDown = key is >= 0x30 and <= 0x39 && WinDown(),
            }
        );
        if (down)
            nextQuery = now();
    }

    private static bool OtherModifiers() =>
        GetAsyncKeyState(VK_CONTROL) < 0 || GetAsyncKeyState(VK_MENU) < 0;

    private static bool WinDown() => GetAsyncKeyState(VK_LWIN) < 0 || GetAsyncKeyState(VK_RWIN) < 0;

    internal void DedicatedKeyLaunch(StandardApp app) => detector.DedicatedKeyLaunch(app);

    internal void Mouse(RawMouseEvent input)
    {
        var (_, _, message, point, flags, time, shellLaunch) = input;
        if (generation == 0)
            return;
        bool injected = (flags & (LLMHF_INJECTED | LLMHF_LOWER_IL_INJECTED)) != 0;
        nint root = message is WM_LBUTTONDOWN or WM_LBUTTONUP or 0x208
            ? GetAncestor(WindowFromPhysicalPoint(point), GA_ROOT)
            : 0;
        detector.Mouse(
            new(message, point, root, injected, OtherModifiers() || WinDown())
            {
                Shift = GetAsyncKeyState(VK_SHIFT) < 0,
                Time = time,
                TaskbarSurface = IsTaskbarSurface(root),
                ShellLaunch = shellLaunch,
            }
        );
        if (message == WM_LBUTTONUP)
            nextQuery = now();
    }

    private static bool IsTaskbarSurface(nint root) =>
        root != 0
        && (StandardAppWindow.WindowClass(root) is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
        && StandardAppWindow.ShellLaunchSurface(root);

    internal void WindowEvent(uint kind, nint window, uint time)
    {
        if (!detector.WaitingForApp)
            return;
        if (kind == EVENT_OBJECT_DESTROY)
        {
            detector.AppDestroyed(window, time);
            return;
        }
        if (kind == EVENT_OBJECT_CREATE)
        {
            if (
                GetAncestor(window, GA_ROOT) == window
                && TaskbarLaunchWindows.Identity(window) is { } created
            )
                detector.AppCreated(created, time);
            return;
        }
        if (
            kind
            is not (
                EVENT_SYSTEM_FOREGROUND
                or EVENT_OBJECT_SHOW
                or EVENT_OBJECT_UNCLOAKED
                or EVENT_SYSTEM_MINIMIZEEND
            )
        )
            return;
        nint active = GetForegroundWindow();
        if (
            active == 0
            || GetAncestor(window, GA_ROOT) != active
            || TaskbarLaunchWindows.Identity(active) is not { } target
        )
            return;
        var app = StandardAppWindow.Identify(active);
        if (GetForegroundWindow() == active)
            detector.AppForeground(target, app, time, visibleOnly: kind != EVENT_SYSTEM_FOREGROUND);
    }

    private void Tick(object? sender, EventArgs args) => Poll();

    internal void Poll()
    {
        if (generation == 0)
            return;
        detector.Neutral(neutral.All(k => GetAsyncKeyState(k) >= 0));
        long at = now();
        RefreshLaunchPins(at);
        if (reading is { IsCompleted: true })
        {
            var result = reading.IsCompletedSuccessfully ? reading.Result : TaskbarSnapshot.Unknown;
            reading = null;
            standardAppPresent = result.Items.Any(item =>
                TaskbarAppClick.IdentifyButton(item.Id) is not null
            );
            if (standardAppPresent && verifiedPins != 0 && at - verifiedPinAt is >= 0 and <= 750)
                result = result with
                {
                    VerifiedLaunchPins = verifiedPins,
                    LaunchPinsAt = verifiedPinAt,
                };
            GetWindowThreadProcessId((nint)result.Root, out uint process);
            if (readingIdentity is { } identity)
                detector.Complete(
                    identity,
                    result,
                    process,
                    DisplayContext.Monitor((nint)result.Root)
                );
            readingIdentity = null;
        }
        if (detector.NeedsAppSample)
            SampleAppForeground();
        if (query is { } provider)
            RequestSnapshot(provider, at);
    }

    private void RefreshLaunchPins(long at)
    {
        if (readingPin is { IsCompleted: true })
        {
            verifiedPins = readingPin.IsCompletedSuccessfully ? readingPin.Result : 0;
            verifiedPinAt = readingPinAt;
            readingPin = null;
        }
        if (query is { } provider && standardAppPresent && readingPin is null && at >= nextPinQuery)
        {
            nextPinQuery = at + 300;
            readingPinAt = at;
            readingPin = readPins?.Invoke() ?? Task.Run(provider.ReadLaunchPins);
        }
    }

    private void SampleAppForeground()
    {
        nint active = GetForegroundWindow();
        if (active == 0 || TaskbarLaunchWindows.Identity(active) is not { } target)
            return;
        var app = StandardAppWindow.Identify(active);
        if (GetForegroundWindow() == active)
            detector.AppForeground(target, app, unchecked((uint)Environment.TickCount));
    }

    private void RequestSnapshot(TaskbarQuery provider, long at)
    {
        if (reading is null && at >= nextQuery)
        {
            readingIdentity = detector.BeginQuery(at);
            nextQuery = at + 250;
            reading = readSnapshot?.Invoke() ?? Task.Run(() => provider.Read());
        }
    }

    public void Dispose()
    {
        Stop();
        timer.Dispose();
    }
}
