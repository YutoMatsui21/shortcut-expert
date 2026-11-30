// General window eligibility is independent of executable names. The category is fixed wire data.
internal static class WindowTargetPolicy
{
    internal const string ApplicationCategory = "ordinary-window";

    internal readonly record struct Facts(
        (long? Style, long? Extended) Styles,
        bool Owned,
        bool? Cloaked,
        string? WindowClass,
        bool Ordinary
    );

    // Only a live Win+Up candidate supplies expectedProcess. Caption may disappear on maximization.
    internal static bool AllowsMaximizeResult(
        uint process,
        uint expectedProcess,
        uint selfProcess,
        Facts facts
    ) => process == expectedProcess && Allows(process, selfProcess, facts);

    internal static bool Allows(uint process, uint selfProcess, Facts facts) =>
        process != 0
        && process != selfProcess
        && IsOrdinaryWindow(facts)
        && HasEligibleStyles(facts.Styles);

    private static bool HasEligibleStyles((long? Style, long? Extended) styles) =>
        styles is (long style, long extended)
        && (style & 0x40000000) == 0
        && (extended & (0x80 | 0x08000000)) == 0;

    private static bool IsOrdinaryWindow(Facts facts) =>
        facts.Ordinary
        && !facts.Owned
        && facts.Cloaked == false
        && IsApplicationClass(facts.WindowClass);

    private static bool IsApplicationClass(string? windowClass) =>
        !string.IsNullOrEmpty(windowClass)
        && windowClass
            is not (
                "Shell_TrayWnd"
                or "Shell_SecondaryTrayWnd"
                or "Progman"
                or "WorkerW"
                or "XamlExplorerHostIslandWindow"
                or "MultitaskingViewFrame"
            );
}
