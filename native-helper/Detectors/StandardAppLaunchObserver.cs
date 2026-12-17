using static NativeMethods;

namespace ShortcutExpert.Detection;

internal sealed class StandardAppLaunchObserver(
    DetectionSession session,
    CandidateSink sink,
    Action<StandardApp> confirmed
)
{
    private readonly StandardAppLaunchPolicy policy = new();

    internal void Reset() => policy.Reset();

    internal void Mouse(nint message, MouseData mouse, bool explicitLaunch)
    {
        if (
            message == WM_LBUTTONUP
            && explicitLaunch
            && (mouse.Flags & (LLMHF_INJECTED | LLMHF_LOWER_IL_INJECTED)) == 0
        )
            policy.CompetingLaunch(mouse.Time);
        else if (message != 0x200) // WM_MOUSEMOVE does not compete with an invocation.
            policy.Cancel();
    }

    internal StandardApp? Key(int generation, KeyData key, bool down)
    {
        if (down && key.Key == 0x0D && StandardAppWindow.ShellLaunchSurface(GetForegroundWindow()))
            policy.CompetingLaunch(key.Time);
        bool trigger = key.Key is 0x45 or 0x49 or 0x1B;
        bool slot = key.Key is >= 0x30 and <= 0x39;
        bool injected = (key.Flags & (LLKHF_INJECTED | LLKHF_LOWER_IL_INJECTED)) != 0;
        var proof = policy.Key(
            key.Key,
            down,
            injected,
            trigger && down && Pressed((int)key.Key),
            (trigger || slot) && down ? HeldModifiers() : LaunchModifiers.None,
            trigger ? GetForegroundWindow() : 0,
            key.Time
        );
        Publish(generation, proof);
        return trigger && down ? policy.AwaitingKeyResult : null;
    }

    internal void Shown(int generation, nint window, uint time)
    {
        nint foreground = GetForegroundWindow();
        if (policy.CanConfirm(foreground, time) && GetAncestor(window, GA_ROOT) == foreground)
            Foreground(generation, foreground, time);
    }

    internal void Foreground(int generation, nint window, uint time)
    {
        uint now = unchecked((uint)Environment.TickCount);
        if (!policy.CanConfirm(window, time) || !policy.CanConfirm(window, now))
            return;
        if (GetForegroundWindow() != window)
            return;
        var app = StandardAppWindow.Identify(window);
        if (GetForegroundWindow() == window)
            Publish(generation, policy.Foreground(window, app, time));
    }

    private static bool Pressed(int key) => GetAsyncKeyState(key) < 0;

    private static LaunchModifiers HeldModifiers()
    {
        var held = LaunchModifiers.None;
        if (Pressed(VK_LWIN) || Pressed(VK_RWIN))
            held |= LaunchModifiers.Win;
        if (Pressed(VK_CONTROL))
            held |= LaunchModifiers.Control;
        if (Pressed(VK_SHIFT))
            held |= LaunchModifiers.Shift;
        if (Pressed(VK_MENU))
            held |= LaunchModifiers.Alt;
        return held;
    }

    private void Publish(int generation, StandardAppLaunchPolicy.Confirmation? result)
    {
        if (result is null)
            return;
        confirmed(result.Proof.app);
        int transaction = session.Allocator(generation)();
        if (transaction == 0)
            return;
        sink.Submit(
            new(
                generation,
                transaction,
                result.Date,
                "key",
                "independent-results",
                false,
                false,
                new IndependentResultsEvidence(true, true, true, [result.Proof])
            )
        );
    }
}
