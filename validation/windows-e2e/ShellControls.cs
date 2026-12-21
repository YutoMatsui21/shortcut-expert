using System.Diagnostics;
using System.Text;
using System.Text.Json;
using static E2EWin32;

internal sealed class ShellNode
{
    public string? Name { get; init; }
    public string? Type { get; init; }
    public string? Selector { get; init; }
    public string? AutomationId { get; init; }
    public string? ClassName { get; init; }
    public bool? IsOffscreen { get; init; }
    public bool IsEnabled { get; init; }
    public bool IsInvokable { get; init; }
    public bool HasMoreChildren { get; init; }
    public double X { get; init; }
    public double Y { get; init; }
    public double Width { get; init; }
    public double Height { get; init; }
    public ShellNode[]? Children { get; init; }

    internal bool Visible => IsOffscreen == false && Width > 0 && Height > 0;

    internal bool InWindow(nint window) =>
        Visible && GetAncestor(WindowFromPhysicalPoint(Center), 2) == window;

    internal E2EWin32.Point Center =>
        new((int)Math.Floor(X + Width / 2), (int)Math.Floor(Y + Height / 2));

    internal IEnumerable<ShellNode> Tree() =>
        (Children ?? []).SelectMany(n => n.Tree()).Prepend(this);

    internal static bool OtherName(string? name) => name is "Other" or "その他" or "その他のアプリ";

    internal bool IsOtherCategory =>
        Type == "Button"
        && ClassName == "Button"
        && IsEnabled
        && IsInvokable
        && Visible
        && OtherName(Name);

    private bool SelectableItem => Type == "ListItem" && IsEnabled && IsInvokable && Visible;

    internal bool VisibleText => Type == "Text" && Visible;
    internal bool ShapeIsButton => Type == "Button" && Visible && IsEnabled && IsInvokable;

    internal bool IsStartItem(string label) =>
        SelectableItem
        && Name?.Contains(label, StringComparison.Ordinal) == true
        && Tree().Any(n => n.VisibleText && n.Name == label);

    internal bool IsSearchItem(string label)
    {
        if (!SelectableItem)
            return false;
        if (AutomationId?.Contains(label, StringComparison.OrdinalIgnoreCase) != true)
            return false;
        return Name?.Split(',', StringSplitOptions.TrimEntries) is [var name, "アプリ" or "App", ..]
            && name == label;
    }
}

// WinApp inspection output can contain unrelated desktop data. Keep it in memory.
// No tree, selector, exception message or command line goes into reports.
internal enum ShellRoot
{
    AppsList,
    SnapAssistRoot,
    NotificationCenterGrid,
}

internal sealed class ShellControls(string cli)
{
    private sealed record Snapshot(long Hwnd, ShellNode[] Elements);

    private sealed record Root(Snapshot[] Windows);

    private static readonly JsonSerializerOptions json = new(JsonSerializerDefaults.Web)
    {
        MaxDepth = 80,
    };

    internal Task<bool> IsSnapAssist(nint window) => VisibleRoot(window, ShellRoot.SnapAssistRoot);

    internal async Task<bool> VisibleRoot(
        nint window,
        ShellRoot root,
        CancellationToken cancellation = default
    )
    {
        string id = root.ToString();
        try
        {
            var elements = await Inspect(window, id, 0, cancellation).ConfigureAwait(false);
            return elements is [{ AutomationId: var found, Visible: true }] && found == id;
        }
        catch (Exception)
        {
            return false;
        }
    }

    internal async Task<ShellNode[]> Read(nint window, int depth = 12)
    {
        var elements = await Inspect(window, null, depth);
        return elements.SelectMany(n => n.Tree()).ToArray();
    }

    private async Task<ShellNode[]> Inspect(
        nint window,
        string? id,
        int depth,
        CancellationToken cancellation = default
    )
    {
        string[] selector = id == null ? [] : [id];
        string buffer = await Run(
                window,
                ["inspect", .. selector, "--depth", depth.ToString()],
                cancellation
            )
            .ConfigureAwait(false);
        var response = JsonSerializer.Deserialize<Root>(buffer, json);
        return response?.Windows.SingleOrDefault(w => w.Hwnd == window.ToInt64())?.Elements ?? [];
    }

    internal async Task<bool> Selected(nint window, ShellNode tab)
    {
        var body = await Run(
            window,
            [
                "get-property",
                tab.Selector ?? throw new InvalidOperationException(),
                "--type",
                "TabItem",
            ]
        );
        using var result = JsonDocument.Parse(body);
        return bool.Parse(
            result.RootElement.GetProperty("properties").GetProperty("IsSelected").ToString()
        );
    }

    internal Task<string> Invoke(nint window, ShellNode item) =>
        Run(window, ["invoke", item.Name!, "--action", "invoke", "--type", item.Type!]);

    internal async Task<bool> ScrollIntoView(nint window, ShellNode item)
    {
        try
        {
            var selector = string.IsNullOrEmpty(item.AutomationId) ? item.Name! : item.AutomationId;
            await Run(window, ["scroll-into-view", selector, "--type", "ListItem"]);
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private async Task<string> Run(
        nint window,
        string[] args,
        CancellationToken cancellation = default
    )
    {
        var info = new ProcessStartInfo(cli)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        info.ArgumentList.Add("ui");
        foreach (string arg in args)
            info.ArgumentList.Add(arg);
        info.ArgumentList.Add("-w");
        info.ArgumentList.Add(window.ToString());
        info.ArgumentList.Add("--json");
        info.Environment["WINAPP_CLI_TELEMETRY_OPTOUT"] = "1";
        cancellation.ThrowIfCancellationRequested();
        using var command = Process.Start(info)!;
        var text = command.StandardOutput.ReadToEndAsync();
        var errors = command.StandardError.ReadToEndAsync();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(5000);
        try
        {
            await command.WaitForExitAsync(limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!command.HasExited)
                    command.Kill();
            }
            finally
            {
                await command.WaitForExitAsync().ConfigureAwait(false);
            }
            throw;
        }
        await errors;
        if (command.ExitCode != 0)
        {
            throw new InvalidOperationException();
        }
        return await text;
    }
}
