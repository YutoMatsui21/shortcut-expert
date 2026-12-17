using static NativeMethods;

namespace ShortcutExpert.Detection;

[Flags]
internal enum LaunchModifiers
{
    None = 0,
    Win = 1,
    Control = 2,
    Shift = 4,
    Alt = 8,
}

internal sealed class StandardAppLaunchPolicy(Func<string>? date = null)
{
    internal const int ResultDeadlineMs = 5000;

    internal sealed record Confirmation(StandardAppLaunchProof Proof, string Date);

    private sealed record Input(
        uint Key,
        nint PreviousForeground,
        uint Time,
        StandardApp App,
        StandardAppLaunchRoute Route
    );

    private readonly HashSet<uint> modifiersDown = new();
    private Input? input;
    private bool released;
    private nint target;
    private uint? unresolvedLaunch;
    private string? inputDate;

    internal StandardApp? AwaitingKeyResult => input?.App;

    internal void Reset()
    {
        modifiersDown.Clear();
        unresolvedLaunch = null;
        Cancel();
    }

    internal void Cancel()
    {
        input = null;
        target = 0;
        released = false;
        inputDate = null;
    }

    internal void CompetingLaunch(uint time)
    {
        Cancel();
        unresolvedLaunch = time;
    }

    internal Confirmation? Key(
        uint key,
        bool down,
        bool injected,
        bool repeat,
        LaunchModifiers held,
        nint foreground,
        uint time
    )
    {
        if (injected)
        {
            modifiersDown.Clear();
            Cancel();
            return null;
        }
        if (Modifier(key) != LaunchModifiers.None)
        {
            if (down && modifiersDown.Add(key))
                Cancel();
            if (!down)
                modifiersDown.Remove(key);
            return null;
        }
        if (!down)
            return Release(key, foreground, time);
        Cancel();
        if (key is >= 0x30 and <= 0x39 && held.HasFlag(LaunchModifiers.Win))
            unresolvedLaunch = time;
        if (repeat || foreground == 0 || held != PhysicalModifiers())
            return null;
        if (Recognize(key, held, foreground, time) is not { } candidate)
            return null;
        if (unresolvedLaunch is not { } previous || Age(time, previous) > ResultDeadlineMs)
        {
            input = candidate;
            inputDate = (date ?? LocalDate)();
        }
        unresolvedLaunch = time;
        return null;
    }

    private static string LocalDate() => DateTime.Now.ToString("yyyy-MM-dd");

    private static Input? Recognize(uint key, LaunchModifiers held, nint foreground, uint time) =>
        (key, held) switch
        {
            (0x45, LaunchModifiers.Win) => new(
                key,
                foreground,
                time,
                StandardApp.Explorer,
                StandardAppLaunchRoute.WinE
            ),
            (0x49, LaunchModifiers.Win) => new(
                key,
                foreground,
                time,
                StandardApp.Settings,
                StandardAppLaunchRoute.WinI
            ),
            (0x1B, LaunchModifiers.Control | LaunchModifiers.Shift) => new(
                key,
                foreground,
                time,
                StandardApp.TaskManager,
                StandardAppLaunchRoute.CtrlShiftEsc
            ),
            _ => null,
        };

    private LaunchModifiers PhysicalModifiers()
    {
        var flags = LaunchModifiers.None;
        foreach (uint key in modifiersDown)
            flags |= Modifier(key);
        return flags;
    }

    private static LaunchModifiers Modifier(uint key) =>
        key switch
        {
            VK_LWIN or VK_RWIN => LaunchModifiers.Win,
            VK_CONTROL or VK_LCONTROL or VK_RCONTROL => LaunchModifiers.Control,
            VK_SHIFT or VK_LSHIFT or VK_RSHIFT => LaunchModifiers.Shift,
            VK_MENU or VK_LMENU or VK_RMENU => LaunchModifiers.Alt,
            _ => LaunchModifiers.None,
        };

    private Confirmation? Release(uint key, nint foreground, uint time)
    {
        if (input?.Key != key)
            return null;
        released = true;
        return Finish(foreground, time);
    }

    internal bool CanConfirm(nint foreground, uint time) =>
        input is { } pending
        && foreground != 0
        && foreground != pending.PreviousForeground
        && Age(time, pending.Time) is >= 0 and <= ResultDeadlineMs;

    internal Confirmation? Foreground(nint window, StandardApp? app, uint time)
    {
        if (!CanConfirm(window, time))
            return null;
        target = input!.App == app ? window : 0;
        return Finish(window, time);
    }

    private Confirmation? Finish(nint foreground, uint time)
    {
        if (!released || target != foreground || !CanConfirm(foreground, time))
            return null;
        var pending = input!;
        string day = inputDate!;
        Cancel();
        unresolvedLaunch = null;
        var proof = new StandardAppLaunchProof(
            pending.App,
            pending.Route,
            StandardAppLaunchResult.ForegroundConfirmed,
            Age(time, pending.Time)
        );
        return new(proof, day);
    }

    private static int Age(uint time, uint start) => unchecked((int)(time - start));
}
