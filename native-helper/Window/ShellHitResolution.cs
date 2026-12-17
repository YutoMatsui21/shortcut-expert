namespace ShortcutExpert.Detection;

// A click is usable only when the shell UI supplies one unambiguous target.
internal sealed class ShellHitResolution(ShellReadStage initialStage = ShellReadStage.Surface)
{
    internal ShellReadStage Stage { get; private set; } = initialStage;
    private ShellLaunchHit? resolved;

    internal void EnterElement() => Observe(ShellReadStage.Element);

    internal void Observe(ShellReadStage stage)
    {
        if (stage > Stage)
            Stage = stage;
    }

    internal bool Accept(ShellLaunchHit hit)
    {
        if (hit.Item is null || resolved is not null)
            return false;
        resolved = hit;
        return true;
    }

    internal ShellLaunchHit Complete(ShellLaunchTarget target) =>
        resolved is not null && target.IsCurrent ? resolved : ShellLaunchHit.Unresolved(Stage);
}
