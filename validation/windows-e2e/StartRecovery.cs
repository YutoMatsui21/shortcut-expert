using static E2EWin32;

// A rejected digit can leave only Win down/up visible to the shell. This
// evidence exists only for this CLI invocation, never for an existing menu.
internal sealed class StartRecovery(int[] expected, nint anchor, ShellControls shell)
{
    private const uint Limit = 4000;
    private StartListRead? reading;
    private int next;
    private uint last;
    private nint foreground,
        panel;
    private bool requested;
    internal string? Activation { get; private set; }
    internal string? Result { get; private set; }

    internal void Revoke()
    {
        next = -1;
        // A missing release can keep Stop from polling this object again.
        reading?.Cancel();
    }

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
            return FinishRead();
        if (!Quiet())
            return Done("start-input-changed");
        if (Age >= Limit)
            return Done(TimeoutReason());
        if (Age < 350)
            return false;
        return Advance();
    }

    private uint Age => unchecked((uint)Environment.TickCount - last);

    private string TimeoutReason()
    {
        if (requested)
            return "start-return-timeout";
        return reading == null ? "start-panel-timeout" : "start-list-timeout";
    }

    private bool Advance()
    {
        if (requested)
            return ConfirmReturn();
        return reading == null ? Inspect() : ReturnToFixture();
    }

    private bool Inspect()
    {
        nint current = GetForegroundWindow();
        if (foreground != 0 && current != foreground)
            return Done("start-owner-changed");
        if (current == anchor)
            return ObserveSource();
        foreground = current;
        if (ShellSurface.Owner(foreground) is not (ShellSurface.Search or ShellSurface.Start))
            return Done("start-owner-changed");
        panel = ShellSurface.Menu(ShellSurface.Start);
        return panel != 0 && ReadList();
    }

    private bool ObserveSource()
    {
        if (!ShellSurface.MenusClosed())
            return Done("start-owner-changed");
        return Age >= 800 && Done("start-absent");
    }

    private bool ReadList()
    {
        uint age = Age;
        if (age >= Limit)
            return Done("start-panel-timeout");
        reading = new(
            (int)(Limit - age),
            token => shell.VisibleRoot(panel, ShellRoot.AppsList, token)
        );
        return false;
    }

    private bool ReturningToSameMenu() =>
        GetForegroundWindow() == foreground
        && IsWindowVisible(panel)
        && !Cloaked(panel)
        && FixturePresent();

    private bool ReturnToFixture()
    {
        if (!ReturningToSameMenu())
            return Done("start-ownership-changed");
        if (!reading!.Ready)
            return false;
        if (reading.Failure(Age >= Limit) is { } problem)
            return Done(problem);
        if (!CanReturn())
            return Done("start-ownership-changed");
        // No extra chord or Esc. Activate only the still-owned inert source.
        requested = true;
        if (SetForegroundWindow(anchor))
            Activation = "accepted";
        else
            RecoverDeniedFocus();
        return false;
    }

    // Windows can deny foreground transfer while Start owns focus.
    // Retry once on the same verified pair without sending another key.
    private void RecoverDeniedFocus()
    {
        Activation = "denied";
        if (!CanReturn())
            return;
        if (Age >= Limit - 40 || !Responsive(foreground))
        {
            Activation = "denied-no-response";
            return;
        }
        if (!CanReturn())
            return;
        Activation = "denied-attached-attempt";
        Target.ActivateWithThread(anchor, foreground, CanReturn);
    }

    private bool CanReturn()
    {
        if (!FixturePresent())
            return false;
        if (ShellSurface.Owner(foreground) is not (ShellSurface.Search or ShellSurface.Start))
            return false;
        return ShellSurface.Menu(ShellSurface.Start) == panel
            && GetForegroundWindow() == foreground
            && Quiet()
            && Age < Limit;
    }

    private bool FixturePresent() => ForegroundSnapshot.Owns(anchor) && IsWindowVisible(anchor);

    private bool ConfirmReturn()
    {
        if (GetForegroundWindow() != anchor || !FixturePresent())
            return false;
        if (!ShellSurface.MenusClosed() || !Quiet())
            return false;
        return Done("start-restored");
    }

    private bool Done(string result)
    {
        Result = result;
        return FinishRead();
    }

    private bool FinishRead()
    {
        if (reading?.Finish() == false)
            return false;
        reading = null;
        return true;
    }

    internal static bool TestReadCancellation()
    {
        var pending = new TaskCompletionSource<bool>();
        var guard = new StartRecovery([], 0, new(""));
        CancellationToken token = default;
        guard.reading = new(
            Timeout.Infinite,
            t =>
            {
                token = t;
                return pending.Task;
            }
        );
        guard.Revoke();
        // Cancellation must work even if a refused input never releases and Poll is skipped.
        if (!token.IsCancellationRequested || guard.Poll())
            return false;
        pending.SetResult(false);
        return guard.Poll() && guard.reading == null && !guard.requested;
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
