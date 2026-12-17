internal sealed class TimedDrag(
    E2EWin32.Point start,
    E2EWin32.Point destination,
    FixtureAction action
)
{
    // One outstanding move per worker step. A matching position before
    // the worker schedules it is not evidence of our drag.
    private sealed record Motion(E2EWin32.Point Position, bool Held);

    private Motion? expected;

    private bool Schedule(E2EWin32.Point position, bool held) =>
        Interlocked.CompareExchange(ref expected, new(position, held), null) == null;

    private bool Move(E2EWin32.Point position, bool held) =>
        Schedule(position, held) && E2EWin32.SendPointer(position, 0);

    internal bool Consume(E2EWin32.MouseData input, bool held)
    {
        var move = Volatile.Read(ref expected);
        if (move == null || !input.UnmarkedInjection)
            return false;
        if (move.Held != held || !FixtureInput.Near(move.Position, input.Point))
            return false;
        return ReferenceEquals(Interlocked.CompareExchange(ref expected, null, move), move);
    }

    internal static bool TestMotion()
    {
        var drag = new TimedDrag(new(4, 6), new(210, 90), FixtureAction.DragReturn);
        var move = new E2EWin32.MouseData { Point = new(210, 90), Flags = 1 };
        return drag.Schedule(move.Point, true)
            && !drag.Consume(move, false)
            && !drag.Consume(move with { Point = new(40, 90) }, true)
            && !drag.Consume(move with { Flags = 0 }, true)
            && drag.Consume(move, true)
            && !drag.Consume(move, true);
    }

    internal uint Send(CancellationToken cancellation)
    {
        // On interruption the verifier stops this worker before releasing a
        // button. Only its low-level hook knows whether a press was admitted.
        if (!Ready(cancellation) || !Move(start, false))
            return 1;
        foreach (var step in Steps())
        {
            if (cancellation.WaitHandle.WaitOne(270))
                return 1;
            if (!Ready(cancellation) || !step())
                return 1;
        }
        return 0;
    }

    private static bool Ready(CancellationToken cancellation) =>
        !cancellation.IsCancellationRequested && E2EWin32.InputDesktopName() == "Default";

    private Func<bool>[] Steps() =>
        [
            () => E2EWin32.SendPointer(null, 2),
            () => Move(new(start.X + 32, start.Y), true),
            () => Move(destination, true),
            FinishDrag,
            () => E2EWin32.SendPointer(null, 4),
        ];

    private bool FinishDrag() =>
        action switch
        {
            FixtureAction.DragCancel or FixtureAction.SnapCancel => Cancel(),
            FixtureAction.DragReturn => Move(start, true),
            _ => false,
        };

    private static bool Cancel()
    {
        int accepted = E2EWin32.SendKeySequence([0x1b, -0x1b]);
        if (accepted == 1)
            E2EWin32.SendKeySequence([-0x1b]);
        return accepted == 2;
    }
}
