using static NativeMethods;

internal static partial class Program
{
    private static (WindowState Before, WindowState After) RepositionSnapshots(
        WindowState start,
        RepositionCase test
    )
    {
        var (operation, mode) = test;
        var before =
            operation == "max" ? start with { Show = SW_SHOWMAXIMIZED, Arranged = false }
            : operation == "quarter" ? start with { Frame = new(0, 0, 960, 520) }
            : start;
        var after = operation switch
        {
            "max" => before with
            {
                Monitor = new(1920, 0, 1920, 1080),
                Work = new(1920, 0, 1920, 1040),
            },
            "half" => start with { Frame = new(0, 0, 960, 1040) },
            _ => start with { Frame = new(960, 0, 960, 520) },
        };
        if (mode == "same")
            after = before;
        if (mode == "unknown")
            before = before with { Arranged = true, Frame = null };
        if (mode == "unknown-arranged")
            before = before with { Arranged = null };
        return (before, MutateRepositionResult(before, after, test));
    }

    private static WindowState MutateRepositionResult(
        WindowState before,
        WindowState after,
        RepositionCase test
    )
    {
        var mode = test.Mode;
        if (mode == "layout")
            after = after with { DisplayLayout = "changed" };
        if (mode == "process")
            after = after with { Process = 99 };
        if (mode == "work-change")
            after = after with { Work = after.Work! with { height = 1000 } };
        if (mode is "dpi-change" or "mixed-dpi")
            after = after with { Dpi = 144 };
        // An unknown-hit ordinary resize changes size, not monitor/show/arranged placement.
        if (mode == "custom-resize")
            after = before with { Frame = new(100, 100, 700, 600), Arranged = false };
        return after;
    }
}
