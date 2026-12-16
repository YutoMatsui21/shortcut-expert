internal sealed class HeldKeys(FixtureGesture gesture, int[] batches)
{
    private int batch,
        sent;
    private long next;
    private uint? result;
    private bool confirmingReturn;

    internal void Settle(long now) => next = now + 360;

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

    // Selecting the original window can leave the hidden XAML host
    // foregrounded if Alt is released as soon as the rim appears.
    // Do not authorize release until a second fresh selection is checked.
    internal bool DeferReturn(bool highlighted, long now)
    {
        if (!gesture.CycleToSource || confirmingReturn)
            return false;
        if (!highlighted || gesture.Events[sent] != -0x12)
            return false;
        confirmingReturn = true;
        next = now + 450;
        return true;
    }

    private string? PlanCycle()
    {
        if (confirmingReturn)
            return "switch-return-selection-changed";
        if (!gesture.AppendTab())
            return "switch-rim-unconfirmed";
        // Repeat the same two-event Tab batch before the final Alt release.
        batch--;
        return null;
    }

    internal uint? Poll(long now) => Poll(now, E2EWin32.SendKeySequence);

    internal uint? Poll(long now, Func<IEnumerable<int>, int> send)
    {
        if (result is not null || now < next)
            return result;
        int length = batches[batch++];
        int accepted = send(gesture.Events.Skip(sent).Take(length));
        sent += accepted;
        if (accepted != length)
            return result = 1;
        if (batch == batches.Length)
            return result = 0;
        // Leave room for Windows to create the switcher or settle the initial snap.
        Settle(now);
        return null;
    }
}
