using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Point = E2EWin32.Point;

// Drives one real Search click through the isolated helper. The observer and
// the inspection worker are separate so that the test never primes its cache.
internal sealed class SearchLaunchAcceptance : IDisposable
{
    private readonly string helper;
    private readonly string scope = $@"Local\ShortcutExpertE2E-{Guid.NewGuid():N}";
    private readonly EventWaitHandle armed;
    private Process? observer;
    private Process? scanner;
    private EventWaitHandle? changed;
    private readonly Guid scannerId = Guid.NewGuid();
    private bool resultsChanged;
    private readonly List<JsonElement> candidates = [];
    internal Dictionary<string, int> DiagnosticCounts { get; } = new();

    internal static string? Tool(string route) =>
        route.Split('-') switch
        {
            ["search", .. var app, "click"] when KnownTool(app) is { } known => known,
            ["start", "all" or "pinned", .. var app, "click"] => KnownTool(app),
            _ => null,
        };

    private static string? KnownTool(string[] app) =>
        app switch
        {
            ["recent" or "top", .. var tool] => StandardTool(tool),
            _ => StandardTool(app),
        };

    private static string? StandardTool(string[] app) =>
        app switch
        {
            ["explorer"] => "explorer",
            ["settings"] => "settings",
            ["task", "manager"] => "task-manager",
            _ => null,
        };

    internal static int Section(string route) =>
        route.Split('-') switch
        {
            ["search", "recent", ..] => 1,
            ["search", "top", ..] => 2,
            _ => 0,
        };

    internal static bool TaskbarRoute(string route)
    {
        if (route is "shift-key-taskbar-additional-click" or "shift-mouse-taskbar-additional-click")
            return true;
        var surface =
            route.EndsWith("-taskbar-cold-click", StringComparison.Ordinal) ? route[..^19]
            : route.EndsWith("-taskbar-existing-click", StringComparison.Ordinal) ? route[..^23]
            : route.EndsWith("-taskbar-additional-click", StringComparison.Ordinal) ? route[..^25]
            : "";
        return surface
            is "search"
                or "search-recent"
                or "search-top"
                or "start-all"
                or "start-pinned";
    }

    internal SearchLaunchAcceptance()
    {
        helper = Environment.GetEnvironmentVariable("COACH_E2E_SEARCH_HELPER") ?? "";
        if (!Path.IsPathFullyQualified(helper) || Path.GetFileName(helper) != "WindowObserver.exe")
            throw new InvalidOperationException("search-test-helper-required");
        armed = new(true, EventResetMode.ManualReset, scope);
    }

    internal async Task Start()
    {
        var start = StartInfo("--window-validation-consented");
        start.Environment["COACH_E2E_SCOPE"] = scope;
        start.Environment["COACH_E2E_FIXTURE_PID"] = Environment.ProcessId.ToString();
        start.Environment["COACH_TEST_DATA_DIR"] = Path.GetDirectoryName(helper);
        observer = Process.Start(start) ?? throw new InvalidOperationException();
        await ReadUntil("ready");
        await observer.StandardInput.WriteLineAsync(
            """{"command":"start","protocolVersion":2,"generation":1,"requestId":1}"""
        );
        await ReadUntil("started");
    }

    internal async Task<JsonElement[]> Finish()
    {
        if (observer is null)
            return [];
        await observer.StandardInput.WriteLineAsync("""{"command":"stop","requestId":2}""");
        await ReadUntil("stopped");
        return candidates.ToArray();
    }

    internal EventWaitHandle? Permit(nint host, Point point) =>
        SearchClickPermit.Issue(scope, host, point.X, point.Y);

    internal sealed record TargetApp(string AppId, int Section, bool Taskbar = false);

    internal Task<Point?> Locate(nint host, string app, int section) =>
        Locate(host, new TargetApp(app, section));

    internal async Task<Point?> Locate(nint host, TargetApp target)
    {
        changed ??= new EventWaitHandle(
            false,
            EventResetMode.AutoReset,
            $@"Local\ShortcutExpert-Search-{scannerId:N}"
        );
        scanner ??=
            Process.Start(StartInfo($"--search-launch-worker {Environment.ProcessId}"))
            ?? throw new InvalidOperationException();
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (!deadline.IsCancellationRequested)
            {
                _ = changed.WaitOne(0);
                resultsChanged = false;
                var mode = target.Taskbar ? " generic" : "";
                await scanner.StandardInput.WriteLineAsync($"{host.ToInt64()} {scannerId:N}{mode}");
                var line = await scanner.StandardOutput.ReadLineAsync(deadline.Token);
                if (line is null || line.Length > 32768)
                    return null;
                using var response = JsonDocument.Parse(line);
                if (
                    Target(response.RootElement, target.AppId, target.Section) is { } match
                    && Current()
                )
                    return match;
                await Task.Delay(100, deadline.Token);
            }
            return null;
        }
        catch (OperationCanceledException)
        {
            StopScanner();
            return null;
        }
    }

    internal bool Current()
    {
        resultsChanged |= changed?.WaitOne(0) == true;
        return !resultsChanged && scanner is { HasExited: false };
    }

    private void StopScanner()
    {
        if (scanner is null)
            return;
        Stop(scanner);
        scanner.Dispose();
        scanner = null;
    }

    private static Point? Target(JsonElement response, string app, int section)
    {
        var view = response.GetProperty("View");
        if (view.ValueKind != JsonValueKind.Object)
            return null;
        var rows = view.GetProperty("Rows").EnumerateArray().Select(ReadRow).ToArray();
        var wanted = rows.Where(row =>
                string.Equals(row.App, app, StringComparison.OrdinalIgnoreCase)
                && row.Section == section
            )
            .Take(2)
            .ToArray();
        if (wanted is not [var item])
            return null;
        var bounds = item.LaunchBounds ?? item.Bounds;
        var point = new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
        return rows.Count(row => row.Bounds.Contains(point.X, point.Y)) == 1 ? point : null;
    }

    private static (Rectangle Bounds, string? App, Rectangle? LaunchBounds, int Section) ReadRow(
        JsonElement row
    )
    {
        var card = row.GetProperty("Card");
        bool hasCard = card.ValueKind == JsonValueKind.Object;
        string? app = row.GetProperty("App").GetString();
        if (
            row.TryGetProperty("Identity", out var identity)
            && identity.ValueKind == JsonValueKind.Object
        )
            app = identity.GetProperty("AppId").GetString();
        return (
            ReadBounds(row.GetProperty("Bounds")),
            app,
            hasCard ? ReadBounds(card.GetProperty("Bounds")) : null,
            hasCard ? card.GetProperty("Section").GetInt32() : 0
        );
    }

    private static Rectangle ReadBounds(JsonElement bounds) =>
        Rectangle.FromLTRB(
            bounds.GetProperty("Left").GetInt32(),
            bounds.GetProperty("Top").GetInt32(),
            bounds.GetProperty("Right").GetInt32(),
            bounds.GetProperty("Bottom").GetInt32()
        );

    private async Task ReadUntil(string marker)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        while (
            await observer!.StandardOutput.ReadLineAsync(deadline.Token) is { Length: < 32768 } line
        )
        {
            using var message = JsonDocument.Parse(line);
            var type = message.RootElement.GetProperty("type").GetString();
            if (type == marker)
                return;
            if (type is "candidate" && candidates.Count < 8)
                candidates.Add(message.RootElement.Clone());
            if (type == "window-diagnostics")
                ReadDiagnosticCounts(message.RootElement);
        }
        throw new InvalidOperationException("search-test-observer-stopped");
    }

    private void ReadDiagnosticCounts(JsonElement message)
    {
        if (!message.TryGetProperty("counts", out var counts))
            return;
        foreach (var count in counts.EnumerateObject().Where(count => SearchDiagnostic(count.Name)))
            if (count.Value.TryGetInt32(out int value) && value > 0)
                DiagnosticCounts[count.Name] = value;
    }

    private static bool SearchDiagnostic(string key) =>
        key.StartsWith("Search", StringComparison.Ordinal)
        || key.StartsWith("ShellLaunch", StringComparison.Ordinal)
        || key.StartsWith("StartMenu", StringComparison.Ordinal)
        || key is "E2EMouseProcessed" or "InjectedButtonObserved";

    private ProcessStartInfo StartInfo(string arguments) =>
        new(helper, arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
        };

    private static void Stop(Process process)
    {
        process.StandardInput.Close();
        if (!process.WaitForExit(1000))
            process.Kill();
        process.WaitForExit();
    }

    public void Dispose()
    {
        StopScanner();
        changed?.Dispose();
        if (observer is not null)
        {
            Stop(observer);
            observer.Dispose();
        }
        armed.Dispose();
    }
}
