using static E2EWin32;

// A rejected digit can leave only Win down/up visible to the shell. This
// evidence exists only for this CLI invocation, never for an existing menu.
internal sealed class StartRecovery(int[] expected, nint anchor, ShellControls shell)
{
    private int next;
    private uint last;
    private nint foreground,
        panel;
    private Task<bool>? visible;
    private bool requested;
    internal string? Result { get; private set; }

    internal void Revoke() => next = -1;

    internal void Observe(KeyData packet, bool blocked)
    {
        if (!Matches(packet, blocked))
        {
            Revoke();
            return;
        }
        next++;
        last = packet.Time;
    }

    private bool Matches(KeyData packet, bool blocked)
    {
        if (!packet.UnmarkedInjection || (uint)next >= expected.Length)
            return false;
        int key = packet.OrderedCode;
        // All and only the digit packets were blocked. Any other input,
        // including a successful digit, permanently disarms recovery.
        bool digit = Math.Abs(key) is >= 0x30 and <= 0x39;
        return key == expected[next] && blocked == digit;
    }

    private bool Complete => next == expected.Length;

    private bool Quiet() =>
        Complete && InputDesktopName() == "Default" && Neutral() && LastInputTick() == last;

    internal bool Poll()
    {
        if (!Complete || Result != null)
            return true;
        uint age = unchecked((uint)Environment.TickCount - last);
        if (!Quiet() || age > 4000)
            return Done("start-ownership-unconfirmed");
        if (age < 350)
            return false;
        return Advance();
    }

    private bool Advance()
    {
        if (requested)
            return ConfirmReturn();
        return visible == null ? Inspect() : ReturnToFixture();
    }

    private bool Inspect()
    {
        foreground = GetForegroundWindow();
        if (foreground == anchor && ShellSurface.MenusClosed())
            return Done("start-absent");
        if (ShellSurface.Owner(foreground) is not (ShellSurface.Search or ShellSurface.Start))
            return Done("start-owner-changed");
        panel = ShellSurface.Menu(ShellSurface.Start);
        if (panel == 0)
            return Done("start-unconfirmed");
        visible = shell.VisibleRoot(panel, ShellRoot.AppsList);
        return false;
    }

    private bool ReturnToFixture()
    {
        if (!visible!.IsCompleted)
            return false;
        if (!visible.IsCompletedSuccessfully || !visible.Result)
            return Done("start-list-unconfirmed");
        if (!CanReturn())
            return Done("start-ownership-changed");
        // No extra chord or Esc. Activate only the still-owned inert source.
        requested = true;
        SetForegroundWindow(anchor);
        return false;
    }

    private bool CanReturn()
    {
        if (!FixturePresent())
            return false;
        return ShellSurface.Menu(ShellSurface.Start) == panel
            && GetForegroundWindow() == foreground
            && Quiet();
    }

    private bool FixturePresent() => ForegroundSnapshot.Owns(anchor) && IsWindowVisible(anchor);

    private bool ConfirmReturn()
    {
        if (GetForegroundWindow() != anchor || !ShellSurface.MenusClosed())
            return false;
        return Done("start-restored");
    }

    private bool Done(string result)
    {
        Result = result;
        return true;
    }

    internal static bool TestSequence()
    {
        int[] chord = [0x5b, 0x31, -0x31, -0x5b];
        bool Armed(string mode)
        {
            var guard = new StartRecovery(chord, 0, new(""));
            foreach (int key in chord)
            {
                int flags = key < 0 ? 0x90 : 0x10;
                if (mode == "physical" && key == 0x31)
                    flags = 0;
                bool denied = Math.Abs(key) == 0x31 && mode != "accepted";
                guard.Observe(new() { Key = (uint)Math.Abs(key), Flags = (uint)flags }, denied);
                if (mode == "pointer")
                    guard.Revoke();
            }
            return guard.Complete;
        }
        return Armed("blocked") && !Armed("accepted") && !Armed("physical") && !Armed("pointer");
    }
}
