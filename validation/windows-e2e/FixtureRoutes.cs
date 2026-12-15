using static FixtureAction;

internal static class FixtureRoutes
{
    internal static readonly IReadOnlyDictionary<string, FixtureAction> ByName =
        Enum.GetValues<FixtureAction>()
            .ToDictionary(
                a => System.Text.Json.JsonNamingPolicy.KebabCaseLower.ConvertName(a.ToString()),
                StringComparer.Ordinal
            );

    internal static FixtureAction GestureAction(this FixtureAction route) =>
        route switch
        {
            MoveDragUnknown => MoveDrag,
            CompoundMaxLeft
            or CompoundMaxRight
            or CompoundMaxUnknownLeft
            or CompoundMaxUnknownRight => CompoundMax,
            CompoundQuarterLeft or CompoundQuarterRight or CompoundQuarterUnknown =>
                CompoundQuarter,
            _ => route,
        };

    internal static bool MovesMonitor(this FixtureAction route) =>
        route.GestureAction()
            is MoveRight
                or MoveLeft
                or MoveUnaligned
                or MoveUnalignedLeft
                or MoveDrag
                or MoveDragRight
                or MoveDragLeft
                or CompoundMax
                or CompoundQuarter
                or DragReturn
                or DragCancel;

    internal static bool SwitchesWithAlt(this FixtureAction action) =>
        action is Switch or SwitchTwice or SwitchEscape or SwitchReturn;

    internal static bool IsTaskbar(this FixtureAction action) =>
        action is Taskbar or TaskbarClick or TaskbarModifier or TaskbarEmpty;

    internal static bool LeavesForeground(this FixtureAction action) =>
        action is Close or CloseButton or Minimize or MinimizeMax or MinimizeRepeat;

    internal static bool InitiallyMaximized(this FixtureAction action) =>
        action is Restore or RestoreButton or RestoreDouble or MinimizeMax or MinimizeRepeat;

    internal static CaptionButton? Caption(this FixtureAction action) =>
        action switch
        {
            Maximize or RestoreButton => CaptionButton.Maximize,
            Minimize or MinimizeMax => CaptionButton.Minimize,
            CloseButton => CaptionButton.Close,
            _ => null,
        };

    internal static bool FromCaption(this FixtureAction action) =>
        action
            is QuarterLeft
                or QuarterLeftBottom
                or QuarterRight
                or QuarterRightBottom
                or CompoundMax
                or CompoundQuarter
                or DragReturn
                or DragCancel
                or SnapCancel
                or MoveDrag
                or MoveDragLeft
                or MoveDragRight
                or MaximizeDrag
                or SnapDragLeft
                or SnapDragRight
                or MaximizeDouble
                or RestoreDouble;

    internal static bool RightSide(this FixtureAction action) =>
        action
            is SelectLayout
                or SnapRight
                or SnapDragRight
                or QuarterRight
                or QuarterRightBottom
                or QuarterKeyRight
                or QuarterKeyRightBottom;

    internal static bool BottomCorner(this FixtureAction action) =>
        action
            is SelectLayout
                or QuarterLeftBottom
                or QuarterRightBottom
                or QuarterKeyLeftBottom
                or QuarterKeyRightBottom;

    internal static bool TopCorner(this FixtureAction action) =>
        action is QuarterLeft or QuarterRight or QuarterKey or QuarterKeyRight or CompoundQuarter;
}
