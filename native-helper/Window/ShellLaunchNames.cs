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
}
