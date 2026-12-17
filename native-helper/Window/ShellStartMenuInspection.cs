using System.Runtime.InteropServices;
using System.Windows.Automation;
using Rect = System.Windows.Rect;

namespace ShortcutExpert.Detection;

internal sealed class ShellStartMenuInspection
{
    private static readonly OrCondition actionable = new(
        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem),
        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button)
    );
    private readonly Dictionary<string, (StandardApp App, long At)> catalog = new();

    internal ShellLaunchHit Read(ShellLaunchTarget target)
    {
        var resolution = new ShellHitResolution();
        try
        {
            var surface = AutomationElement.FromHandle(target.Root);
            var entries = surface.FindAll(TreeScope.Descendants, actionable);
            return ReadCandidates(target, CandidatesAt(target, entries), resolution, StartApp);
        }
        catch (ElementNotAvailableException) { }
        catch (COMException) { }
        return ShellLaunchHit.Unresolved(resolution.Stage);
    }

    internal readonly record struct Entry(string Id, string Caption, Rect Bounds);

    internal static ShellLaunchHit ReadCandidates(
        ShellLaunchTarget target,
        IEnumerable<Entry> entries,
        ShellHitResolution resolution,
        Func<string, StandardApp?> findApp
    )
    {
        foreach (var entry in entries)
        {
            resolution.EnterElement();
            var app = ShellLaunchNames.DeclaredApp(entry.Id) ?? findApp(entry.Caption);
            if (app is null)
                return ShellLaunchHit.Unresolved(
                    ShellLaunchNames.Known(entry.Caption)
                        ? ShellReadStage.RecognizedCaption
                        : resolution.Stage
                );
            var item = target.Item(
                ToScreenRectangle(entry.Bounds),
                app.Value,
                StandardAppLaunchRoute.StartClick
            );
            if (!resolution.Accept(ShellLaunchHit.Verified(item)))
                return ShellLaunchHit.Unresolved(resolution.Stage);
        }
        return resolution.Complete(target);
    }

    private static IEnumerable<Entry> CandidatesAt(
        ShellLaunchTarget target,
        AutomationElementCollection entries
    )
    {
        var position = new System.Windows.Point(target.Point.X, target.Point.Y);
        foreach (AutomationElement element in entries)
        {
            var details = element.Current;
            if (
                SelectableAt(details, target.Process, position)
                && element.TryGetCurrentPattern(InvokePattern.Pattern, out _)
            )
                yield return new(details.AutomationId, details.Name, details.BoundingRectangle);
        }
    }

    private static bool SelectableAt(
        AutomationElement.AutomationElementInformation details,
        uint owner,
        System.Windows.Point position
    ) =>
        details.ProcessId == (int)owner
        && !details.IsOffscreen
        && details.IsEnabled
        && IsHit(details.BoundingRectangle, position);

    internal static bool IsHit(Rect bounds, System.Windows.Point point) =>
        !bounds.IsEmpty && bounds.Width >= 1 && bounds.Height >= 1 && bounds.Contains(point);

    internal static Rectangle ToScreenRectangle(Rect bounds) =>
        Rectangle.FromLTRB(
            (int)Math.Ceiling(bounds.Left),
            (int)Math.Ceiling(bounds.Top),
            (int)Math.Ceiling(bounds.Right),
            (int)Math.Ceiling(bounds.Bottom)
        );

    private StandardApp? StartApp(string caption)
    {
        long now = Environment.TickCount64;
        if (catalog.TryGetValue(caption, out var known) && now - known.At <= 2000)
            return known.App;
        var app = ShellLaunchNames.Registered(caption);
        if (app is { } confirmed)
            catalog[caption] = (confirmed, now);
        return app;
    }
}
