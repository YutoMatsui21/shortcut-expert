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

    internal static bool HasGenericAppType(string caption) =>
        Parts(caption) is [_, "App" or "アプリ"];

    internal static string? GenericTitle(string caption, IReadOnlyList<string> text) =>
        text.Count == 2 && HasGenericAppType(caption) && SameLabel(Parts(caption), text)
            ? text[0]
            : null;

    internal static string? GenericCardTitle(string caption, ShellSearchSection section) =>
        CardLabel(caption, section) is { Title: { Length: > 0 } title, Kind: "App" or "アプリ" }
            ? title
            : null;

    internal static ShellSearchSection Section(nint parent) =>
        parent != 0
        && ShellAutomationTree.Type(parent) == 50026
        && NativeUia.Text(parent, 45) == "group"
            ? ShellAutomationTree.Label(parent) switch
            {
                "Recent" or "新着順" => ShellSearchSection.Recent,
                "Top apps" or "トップ アプリ" => ShellSearchSection.TopApps,
                _ => ShellSearchSection.Results,
            }
            : ShellSearchSection.Results;

    internal static StandardApp? CardApp(string caption, ShellSearchSection section) =>
        CardLabel(caption, section) is { Title: var title, Kind: "System" or "システム" }
            ? App(title)
            : null;

    private static (string Title, string Kind)? CardLabel(
        string caption,
        ShellSearchSection section
    ) =>
        Parts(caption) switch
        {
            [var title, var kind] => (title, kind),
            [var prefix, var title, var kind]
                when section == ShellSearchSection.Recent
                    && prefix.Length > 0
                    && App(prefix) is null => (title, kind),
            _ => null,
        };

    internal static StandardApp? TitleApp(string title) => App(title.Trim());

    // The three Windows tools were exposed as System in both search views.
    // A generic App result can be a user shortcut with the same name.
    private static bool HasAppType(IReadOnlyList<string> text) =>
        text.Count >= 2 && text[1] is "System" or "システム";

    private static bool SameLabel(string[] parts, IReadOnlyList<string> text) =>
        parts is [var title, var type, ..] && title == text[0] && type == text[1];

    private static string[] Parts(string name) =>
        name.Split([',', '、', '，', '\n', '\r'], StringSplitOptions.TrimEntries);

    private static StandardApp? App(string title) => ShellLaunchNames.ExactTitle(title);
}
