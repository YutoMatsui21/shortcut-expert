internal sealed class HeldKeys(FixtureGesture gesture, int[] batches)
{
    private int batch,
        sent;
    private long next;
    private uint? result;

    internal bool NeedsPreview(long now)
    {
        if (sent == 0)
            return false;
        if (result != null || now < next)
            return false;
        return !gesture.CancelsSwitch || gesture.Events[sent] == 0x1b;
    }

    internal string? PlanNext(bool highlighted)
    {
        return gesture.Events[sent] switch
        {
            0x1b => highlighted ? null : "switch-cancel-target-unconfirmed",
            9 => highlighted ? "switch-preview-baseline-unconfirmed" : null,
            -0x12 when highlighted => null,
            -0x12 => PlanCycle(),
            _ => "switch-sequence-invalid",
        };
    }

    private string? PlanCycle()
    {
        if (!gesture.AppendTab())
            return "switch-rim-unconfirmed";
        // Repeat the same two-event Tab batch before the final Alt release.
        batch--;
        return null;
    }

    internal uint? Poll(long now)
    {
        if (result is not null || now < next)
            return result;
        int length = batches[batch++];
        int accepted = E2EWin32.SendKeySequence(gesture.Events.Skip(sent).Take(length));
        sent += accepted;
        if (accepted != length)
            return result = 1;
        if (batch == batches.Length)
            return result = 0;
        // Leave room for Windows to create the switcher or settle the initial snap.
        next = now + 360;
        return null;
    }
}
