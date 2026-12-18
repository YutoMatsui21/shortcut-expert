namespace ShortcutExpert.Detection;

internal static class ShellSearchApp
{
    internal static StandardApp? Identify(string name, IReadOnlyList<string> text)
    {
        if (text.Count < 2 || text[1] is not ("System" or "App" or "システム" or "アプリ"))
            return null;
        var parts = Parts(name);
        if (parts.Length < 2 || parts[0] != text[0] || parts[1] != text[1])
            return null;
        return App(text[0]);
    }

    internal static bool HasTargetName(string name) => App(Parts(name)[0]) is not null;

    private static string[] Parts(string name) =>
        name.Split([',', '、', '，', '\n', '\r'], StringSplitOptions.TrimEntries);

    private static StandardApp? App(string title) =>
        title switch
        {
            "File Explorer" or "エクスプローラー" => StandardApp.Explorer,
            "Settings" or "設定" => StandardApp.Settings,
            "Task Manager" or "タスク マネージャー" => StandardApp.TaskManager,
            _ => null,
        };
}
