using static E2EWin32;

// The CLI cannot stamp an escape with a private extra-info value. Require
// both packets at our hook, with the proof still valid at the actual press.
internal sealed class StartDismissal(Func<uint, bool> sameMenu)
{
    private const int Escape = 0x1b;
    private readonly nuint tag = FixtureKeys.NewTag();
    private bool attempted,
        pressed;
    internal uint? ReleasedAt { get; private set; }
    internal string Status =>
        ReleasedAt.HasValue ? "esc-released"
        : pressed ? "esc-pressed"
        : attempted ? "esc-blocked"
        : "esc-unobserved";

    internal void Send()
    {
        int sent = SendKeySequence([Escape, -Escape], tag);
        if (sent == 1)
            SendRecoveryRelease(Escape, tag);
    }

    internal bool? Filter(KeyData packet)
    {
        if (packet.Extra != tag || packet.Key != Escape)
            return null;
        if ((packet.Flags & 0x12) != 0x10)
            return null;
        if (packet.Released)
            return BlockRelease(packet.Time);
        if (attempted)
            return true;
        attempted = true;
        pressed = sameMenu(packet.Time);
        return !pressed;
    }

    private bool BlockRelease(uint tick)
    {
        if (!pressed)
            return true;
        pressed = false;
        ReleasedAt = tick;
        return false;
    }

    internal static bool Test()
    {
        bool owns = false;
        var stale = new StartDismissal(_ => owns);
        var press = new KeyData
        {
            Key = Escape,
            Flags = 0x10,
            Extra = stale.tag,
        };
        if (stale.Filter(press) != true)
            return false;
        owns = true;
        if (stale.Filter(press) != true || stale.Filter(press with { Flags = 0x90 }) != true)
            return false;
        return TestPair(press);
    }

    private static bool TestPair(KeyData press)
    {
        var current = new StartDismissal(tick => tick == 10);
        press.Time = 10;
        press.Extra = current.tag;
        var up = press with { Flags = 0x90, Time = 20 };
        return current.IgnoresUnrelated(press)
            && current.Filter(up) == true
            && current.Filter(press) == false
            && current.Filter(up) == false
            && current.Filter(press) == true
            && current.Filter(up) == true
            && current.ReleasedAt == 20;
    }

    private bool IgnoresUnrelated(KeyData press) =>
        Filter(press with { Extra = 0 }) == null
        && Filter(press with { Flags = 0 }) == null
        && Filter(press with { Key = 0x5b }) == null;
}
