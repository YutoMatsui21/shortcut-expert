namespace ShortcutExpert.Detection;

internal static class ShellLaunchNames
{
    internal static bool Known(string caption) =>
        caption.Split(',', StringSplitOptions.TrimEntries)[0]
            is "Settings"
                or "設定"
                or "File Explorer"
                or "エクスプローラー"
                or "Task Manager"
                or "タスク マネージャー";

    internal static StandardApp? Registered(string caption) =>
        Known(caption) ? ShellLaunchCatalog.RegisteredApp(caption) : null;

    internal static StandardApp? DeclaredApp(string id) =>
        TaskbarAppClick.IdentifyButton(id) ?? TaskbarAppClick.IdentifyAppId(id);

    internal static StandardApp? SearchApp(
        string id,
        string label,
        Func<string, StandardApp?> findApp
    )
    {
        if (
            label.Split(',', StringSplitOptions.TrimEntries)
            is not [var name, "アプリ" or "App", ..]
        )
            return null;
        return DeclaredApp(id)
            ?? (id.Contains(name, StringComparison.OrdinalIgnoreCase) ? findApp(name) : null);
    }
}
