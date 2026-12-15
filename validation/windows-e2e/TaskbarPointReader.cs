using System.Windows.Forms;
using ShortcutExpert.Detection;
using static E2EWin32;
using Point = E2EWin32.Point;

internal enum ShellPoint
{
    Taskbar,
    Start,
    OtherCategory,
}

internal readonly record struct TaskbarNumber(int Slot, bool Empty)
{
    internal bool Valid => Slot is >= 1 and <= 10 && (!Empty || Slot == 10);
}

internal readonly record struct ShellHit(
    nint Window,
    Point Position,
    ShellFixture App,
    bool Prepare
);

internal sealed class TaskbarPointReader(string appId, ShellPoint target = ShellPoint.Taskbar)
    : IDisposable
{
    internal const string WorkerMode = "--native-taskbar-point-worker";
    private const string AppPrefix = "local.shortcut-expert-e2e.";
    private readonly UiaWorker worker = new(WorkerMode, 96);
    private bool ready;
    private bool abandoned;

    private nint numberBar;
    private Task<(string? Problem, long ConfirmedAt)>? numberCheck;

    internal string? PrepareNumber(TaskbarNumber choice)
    {
        numberBar = FindWindowW("Shell_TrayWnd", null);
        if (numberBar == 0 || !choice.Valid)
            return "taskbar-number-unconfirmed";
        var command =
            $"number {numberBar.ToInt64()} {choice.Slot} {(choice.Empty ? 1 : 0)} {appId}";
        if (Run(command, true) is { } problem)
            return problem;
        // Listing all buttons can take longer than a hook may wait. Begin the
        // second read before launching the CLI and expire it on slow launches.
        numberCheck = Task.Run(async () =>
        {
            var reply = await worker.Read<string>(command, startIfMissing: false);
            var issue = reply == "matched" ? null : reply ?? "taskbar-number-unconfirmed";
            return (issue, Environment.TickCount64);
        });
        return null;
    }

    internal string? CheckNumber()
    {
        if (numberCheck == null || !numberCheck.Wait(110))
            return "taskbar-number-pending";
        var (problem, at) = numberCheck.Result;
        if (Environment.TickCount64 - at > 600 || FindWindowW("Shell_TrayWnd", null) != numberBar)
            return "taskbar-number-expired";
        return problem;
    }

    internal string? Prepare(nint tray, Point point)
    {
        string? issue = Run(PointCommand(tray, point, "prepare"), true);
        ready = issue is null;
        return issue;
    }

    internal string? Problem(nint tray, Point point) =>
        ready ? Run(PointCommand(tray, point, "press"), false) : "taskbar-point-worker-unconfirmed";

    private string PointCommand(nint window, Point point, string phase)
    {
        var prefix = target switch
        {
            ShellPoint.Start => "start-",
            ShellPoint.OtherCategory => "category-",
            _ => "",
        };
        return $"{prefix}{phase} {window.ToInt64()} {point.X} {point.Y} {appId}";
    }

    private string? Run(string command, bool preflight)
    {
        if (abandoned)
            return "taskbar-point-worker-unconfirmed";
        // No startup, pipe continuation or worker retirement runs on the hook thread.
        var query = Task.Run(() => worker.Read<string>(command, startIfMissing: preflight));
        if (!query.Wait(preflight ? 1500 : 110))
        {
            abandoned = true;
            return preflight ? "taskbar-point-preflight-timeout" : "taskbar-point-press-timeout";
        }
        return QueryFailure(query.Result);
    }

    private static string? QueryFailure(string? reply) =>
        reply == "matched" ? null : reply ?? "taskbar-point-worker-unconfirmed";

    public void Dispose() => worker.Dispose();

    internal static int RunWorker(int parentId)
    {
        // WPF UI Automation changes which proxy the tray point query uses in this process.
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        NativeTaskbarPoint? native = null;
        return UiaWorker.Run(
            parentId,
            command => Inspect(native ??= new(), command),
            () => native?.Dispose()
        );
    }

    private const string Invalid = "taskbar-point-invalid-request";

    private static string Inspect(NativeTaskbarPoint native, string command)
    {
        if (command.Split(' ') is not [var mode, var handle, var first, var second, var id])
            return Invalid;
        if (!nint.TryParse(handle, out nint window))
            return Invalid;
        if (ParseFixture(id) is not { } app)
            return Invalid;
        if (mode == "number")
            return CheckNumber(native, window, app, (first, second));
        if (!int.TryParse(first, out int x) || !int.TryParse(second, out int y))
            return Invalid;
        var hit = new ShellHit(
            window,
            new(x, y),
            app,
            mode.EndsWith("prepare", StringComparison.Ordinal)
        );
        return InspectPoint(native, mode, hit);
    }

    private static ShellFixture? ParseFixture(string appId)
    {
        if (!appId.StartsWith(AppPrefix, StringComparison.Ordinal))
            return null;
        return Guid.TryParseExact(appId.AsSpan(AppPrefix.Length), "N", out var id)
            ? new ShellFixture(id)
            : null;
    }

    private static string CheckNumber(
        NativeTaskbarPoint native,
        nint bar,
        ShellFixture app,
        (string Slot, string Empty) request
    )
    {
        if (!int.TryParse(request.Slot, out int slot) || request.Empty is not ("0" or "1"))
            return Invalid;
        var choice = new TaskbarNumber(slot, request.Empty == "1");
        if (!choice.Valid)
            return Invalid;
        if (!IsTray(bar))
            return "taskbar-number-unconfirmed";
        return native.NumberProblem(bar, choice, app) ?? "matched";
    }

    private static string InspectPoint(NativeTaskbarPoint native, string mode, ShellHit hit) =>
        mode switch
        {
            "start-prepare" or "start-press" => CheckStart(native, hit, ShellPoint.Start),
            "category-prepare" or "category-press" => CheckStart(
                native,
                hit,
                ShellPoint.OtherCategory
            ),
            "prepare" or "press" => CheckButton(native, hit),
            _ => Invalid,
        };

    private static string CheckStart(NativeTaskbarPoint native, ShellHit hit, ShellPoint target)
    {
        bool SameSurface() =>
            ShellSurface.Owner(hit.Window) == ShellSurface.Start
            && NativeHitRoot(hit.Position) == hit.Window;
        if (!SameSurface())
            return "start-surface-changed";
        return native.StartProblem(hit, target)
            ?? (SameSurface() ? "matched" : "start-surface-changed");
    }

    private static string CheckButton(NativeTaskbarPoint native, ShellHit hit)
    {
        if (!TargetsTray(hit))
            return "taskbar-point-recipient-changed";
        try
        {
            return native.Problem(hit)
                ?? (TargetsTray(hit) ? "matched" : "taskbar-point-recipient-changed");
        }
        catch (Exception)
        {
            return "taskbar-point-worker-unconfirmed";
        }
    }

    private static bool IsTray(nint window) =>
        window != 0 && window == FindWindowW("Shell_TrayWnd", null);

    private static bool TargetsTray(ShellHit hit) =>
        IsTray(hit.Window) && NativeHitRoot(hit.Position) == hit.Window;

    private static nint NativeHitRoot(Point point) =>
        GetAncestor(WindowFromPhysicalPoint(point), 2);
}
