using static NativeMethods;
using Point = NativeMethods.Point;

// Pure state and geometry rules, shared by the observer and isolated native tests.
internal sealed class SnapDwell
{
    private (nint Window, uint Process) target,
        latched;
    private long since,
        last = -1;

    internal long Duration(long now) => now - since;

    internal nint Resident => latched.Window != 0 ? latched.Window : target.Window;

    internal void Reset()
    {
        target = latched = default;
        last = -1;
    }

    internal readonly record struct Target(
        nint Window,
        uint Process = 0,
        bool KnownExit = false,
        bool Verified = true
    );

    internal readonly record struct HoverInput(bool Buttons, bool Physical, bool? Enabled)
    {
        internal bool Active => !Buttons && Physical && Enabled == true;
    }

    internal readonly record struct Observation(Target Target, long At);

    internal bool Sample(Observation observation, HoverInput input)
    {
        if (!input.Active)
        {
            bool knownExit = observation.Target.KnownExit && input.Physical;
            return Step(observation with { Target = new Target(0, KnownExit: knownExit) });
        }
        return Step(observation);
    }

    internal bool Step(nint next, long now) => Step(new(new Target(next), now));

    internal bool Step(Observation observation)
    {
        AdvanceClock(observation);
        if (!observation.Target.Verified)
            return Leave(observation with { Target = new Target(0) });
        return observation.Target.Window == 0 ? Leave(observation) : Dwell(observation);
    }

    private void AdvanceClock(Observation observation)
    {
        if (last >= 0 && IsTimingGap(observation))
            target = default;
        last = observation.At;
    }

    private bool IsTimingGap(Observation observation) =>
        observation.At < last || observation.At - last > 200;

    private bool Leave(Observation observation)
    {
        target = default;
        since = observation.At;
        if (observation.Target.KnownExit)
            latched = default;
        return false;
    }

    private bool Dwell(Observation observation)
    {
        var identity = (observation.Target.Window, observation.Target.Process);
        if (identity != target)
        {
            target = identity;
            since = observation.At;
        }
        if (latched.Window != 0 && identity != latched)
            latched = default;
        if (identity == latched || observation.At - since < 500)
            return false;
        latched = identity;
        return true;
    }
}

internal sealed class SnapKeys
{
    private bool left,
        right,
        z,
        tainted = true;
    private readonly HashSet<uint> modifiers = new();

    internal void ObserveNeutral(bool released)
    {
        if (!released)
            return;
        left = right = z = tainted = false;
        modifiers.Clear();
    }

    internal readonly record struct KeyInput(uint Key, bool Down, bool Injected);

    internal bool Step(KeyInput input)
    {
        if (input.Injected)
        {
            tainted = true;
            return false;
        }
        switch (input.Key)
        {
            case 0x10 or 0x11 or 0x12 or >= 0xa0 and <= 0xa5:
                TrackModifier(input);
                break;
            case 0x5b:
                left = input.Down;
                break;
            case 0x5c:
                right = input.Down;
                break;
            case 0x5a:
                return ObserveZ(input);
        }
        return false;
    }

    private void TrackModifier(KeyInput input)
    {
        if (input.Down)
            modifiers.Add(input.Key);
        else
            modifiers.Remove(input.Key);
    }

    private bool ObserveZ(KeyInput input)
    {
        bool fire = input.Down && !z && HasCleanWinChord();
        z = input.Down;
        return fire;
    }

    private bool HasCleanWinChord() => (left || right) && modifiers.Count == 0 && !tainted;
}

internal readonly record struct SnapSettings(bool? Key, bool? Hover)
{
    internal static SnapSettings Resolve(bool? spi, object? arrangement, object? flyout)
    {
        if (spi is null || !SettingsAgree(spi.Value, arrangement))
            return new(null, null);
        if (spi == false)
            return new(false, false);
        return new(true, flyout is int value && value is 0 or 1 ? value == 1 : null);
    }

    private static bool SettingsAgree(bool spi, object? arrangement) =>
        arrangement is string text && text is "0" or "1" && spi == (text == "1");
}

internal static class SnapGeometry
{
    internal static bool Nonempty(Rect r) => r.Right > r.Left && r.Bottom > r.Top;

    internal static bool Empty(Rect r) =>
        r.Left == 0 && r.Top == 0 && r.Right == 0 && r.Bottom == 0;

    internal static bool Contains(Rect r, Point p) =>
        p.X >= r.Left && p.X < r.Right && p.Y >= r.Top && p.Y < r.Bottom;

    private static bool Within(Rect a, Rect b) =>
        a.Left >= b.Left && a.Top >= b.Top && a.Right <= b.Right && a.Bottom <= b.Bottom;

    private static bool Overlaps(Rect a, Rect b) =>
        a.Left < b.Right && b.Left < a.Right && a.Top < b.Bottom && b.Top < a.Bottom;

    internal static string? Source(Rect min, Rect max, Rect close, Rect window)
    {
        if (AllEmpty(min, max, close))
            return "hit-fallback";
        if (!Nonempty(window) || !ValidRequiredButtons(max, close, window))
            return null;
        return ValidMinimizeButton(min, max, close, window) ? "title-rect" : null;
    }

    private static bool AllEmpty(Rect min, Rect max, Rect close) =>
        Empty(min) && Empty(max) && Empty(close);

    private static bool ValidButton(Rect button, Rect window) =>
        Nonempty(button) && Within(button, window);

    private static bool ValidRequiredButtons(Rect max, Rect close, Rect window) =>
        ValidButton(max, window) && ValidButton(close, window) && !Overlaps(max, close);

    private static bool ValidMinimizeButton(Rect min, Rect max, Rect close, Rect window) =>
        Empty(min) || (ValidButton(min, window) && !Overlaps(min, max) && !Overlaps(min, close));
}
