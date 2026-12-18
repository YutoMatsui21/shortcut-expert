namespace ShortcutExpert.Detection;

internal static class ShellSearchApp
{
    internal static StandardApp? Identify(string name, IReadOnlyList<string> text)
    {
        if (!HasAppType(text))
            return null;
        var parts = Parts(name);
        return SameLabel(parts, text) ? App(text[0]) : null;
    }

    internal static bool HasTargetName(string name) => App(Parts(name)[0]) is not null;

    // The three Windows tools were exposed as System in both search views.
    // A generic App result can be a user shortcut with the same name.
    private static bool HasAppType(IReadOnlyList<string> text) =>
        text.Count >= 2 && text[1] is "System" or "システム";

    private static bool SameLabel(string[] parts, IReadOnlyList<string> text) =>
        parts is [var title, var type, ..] && title == text[0] && type == text[1];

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
