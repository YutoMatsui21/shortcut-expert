using System.Security.Cryptography;
using static E2EWin32;

// Track the matching up event, independent of interruption. A wheel or a
// different button interrupts the trial but cannot take over this press.
internal sealed class FixtureButtons
{
    private MouseMessage? owned;
    private MouseMessage? suppressed;

    // On Windows 11 the mouse hook can receive only the low 32 bits of a
    // pointer-sized tag. Compare every bit on receipt.
    private nuint recoveryTag;

    internal nuint BeginRecovery() =>
        recoveryTag = (uint)RandomNumberGenerator.GetInt32(1, int.MaxValue);

    internal bool IsRecovery(MouseMessage message, MouseData packet) =>
        recoveryTag != 0
        && message is MouseMessage.LeftUp or MouseMessage.RightUp
        && packet.Extra == recoveryTag
        && (packet.Flags & 3) == 1;

    internal bool OwnsLeft => owned == MouseMessage.LeftUp;
    internal bool Empty => !owned.HasValue;

    private static MouseMessage? ReleaseOf(MouseMessage message) =>
        message switch
        {
            MouseMessage.LeftDown or MouseMessage.LeftUp => MouseMessage.LeftUp,
            MouseMessage.RightDown or MouseMessage.RightUp => MouseMessage.RightUp,
            _ => null,
        };

    internal void Press(MouseMessage message) => owned = ReleaseOf(message);

    internal void External(MouseMessage message)
    {
        if (owned == null || ReleaseOf(message) != owned)
            return;
        suppressed = owned;
        owned = null;
    }

    internal void DenyDrag() => suppressed = MouseMessage.LeftUp;

    internal bool BlockRelease(MouseMessage message)
    {
        if (owned == message)
            owned = null;
        if (suppressed != message)
            return false;
        suppressed = null;
        return true;
    }

    internal bool BlockRecovery(MouseMessage message)
    {
        if (message != owned)
            return true;
        owned = null;
        return false;
    }

    internal static bool TestRecovery()
    {
        var buttons = new FixtureButtons();
        buttons.Press(MouseMessage.LeftDown);
        buttons.External(MouseMessage.RightDown);
        if (!buttons.BlockRecovery(MouseMessage.RightUp))
            return false;
        if (buttons.BlockRecovery(MouseMessage.LeftUp))
            return false;
        buttons.Press(MouseMessage.RightDown);
        buttons.External(MouseMessage.RightDown);
        return buttons.BlockRecovery(MouseMessage.RightUp)
            && buttons.BlockRelease(MouseMessage.RightUp)
            && buttons.Empty;
    }

    internal static bool TestMarker()
    {
        var buttons = new FixtureButtons();
        var release = MouseMessage.LeftUp;
        var up = new MouseData { Flags = 1 };
        if (buttons.IsRecovery(release, up))
            return false;
        up.Extra = (uint)buttons.BeginRecovery();
        return up.Extra != 0
            && buttons.IsRecovery(release, up)
            && !buttons.IsRecovery(release, up with { Extra = up.Extra | ((nuint)1 << 32) })
            && !buttons.IsRecovery(release, up with { Flags = 3 })
            && !buttons.IsRecovery(MouseMessage.LeftDown, up);
    }

    internal bool Release()
    {
        if (owned is not { } message)
            return true;
        int button = message == MouseMessage.LeftUp ? 1 : 2;
        if (GetAsyncKeyState(button) < 0)
            return InputDesktopName() == "Default" && SendButtonRelease(button, BeginRecovery());
        owned = null;
        return true;
    }
}
