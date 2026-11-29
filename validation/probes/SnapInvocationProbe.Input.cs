namespace ShortcutExpert.Validation
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Drawing;
    using System.IO;
    using System.Runtime.InteropServices;
    using System.Text;
    using System.Web.Script.Serialization;
    using System.Windows.Forms;
    using Microsoft.Win32;
    using PointDrawing = System.Drawing.Point;

    partial class SnapInvocationProbe
    {
        struct DwellSample
        {
            public readonly IntPtr Target;
            public readonly long At;
            public readonly int Threshold;
            public readonly bool KnownExit;

            public DwellSample(IntPtr target, long at, int threshold, bool knownExit = true)
            {
                Target = target;
                At = at;
                Threshold = threshold;
                KnownExit = knownExit;
            }
        }

        // A gap or a different target ends a dwell; one continuous dwell emits at most once.
        class Dwell
        {
            public IntPtr Target,
                Latched;
            public long Since,
                Last = -1;

            public bool Step(DwellSample sample)
            {
                if (GapSinceLastSample(sample))
                    Target = IntPtr.Zero;
                Last = sample.At;
                if (sample.Target == IntPtr.Zero)
                {
                    Leave(sample);
                    return false;
                }
                TrackTarget(sample);
                if (!Ready(sample))
                    return false;
                Latched = sample.Target;
                return true;
            }

            void TrackTarget(DwellSample sample)
            {
                if (sample.Target != Target)
                {
                    Target = sample.Target;
                    Since = sample.At;
                }
                if (Latched != IntPtr.Zero && sample.Target != Latched)
                    Latched = IntPtr.Zero;
            }

            bool Ready(DwellSample sample)
            {
                return sample.Target != Latched && sample.At - Since >= sample.Threshold;
            }

            bool GapSinceLastSample(DwellSample sample)
            {
                return Last >= 0 && (sample.At < Last || sample.At - Last > 200);
            }

            void Leave(DwellSample sample)
            {
                Target = IntPtr.Zero;
                Since = sample.At;
                if (sample.KnownExit)
                    Latched = IntPtr.Zero;
            }
        }

        struct KeySample
        {
            public readonly uint Key;
            public readonly bool Down,
                Injected;

            public KeySample(uint key, bool down, bool injected)
            {
                Key = key;
                Down = down;
                Injected = injected;
            }
        }

        class Keys
        {
            bool left,
                right,
                z,
                tainted;
            readonly HashSet<uint> modifiers = new HashSet<uint>();

            public void ObserveNeutral(bool allReleased)
            {
                if (!allReleased)
                    return;
                left = right = z = tainted = false;
                modifiers.Clear();
            }

            public bool Step(KeySample sample)
            {
                if (sample.Injected)
                {
                    tainted = true;
                    return false;
                }
                UpdateModifier(sample);
                TrackWindowsKey(sample);
                if (sample.Key != 0x5a)
                    return false;
                bool firstDown = sample.Down && !z;
                bool fire = firstDown && ChordAvailable();
                z = sample.Down;
                return fire;
            }

            void TrackWindowsKey(KeySample sample)
            {
                if (sample.Key == 0x5b)
                    left = sample.Down;
                if (sample.Key == 0x5c)
                    right = sample.Down;
            }

            static readonly HashSet<uint> modifierKeys = new HashSet<uint>
            {
                0x10,
                0x11,
                0x12,
                0xa0,
                0xa1,
                0xa2,
                0xa3,
                0xa4,
                0xa5,
            };

            void UpdateModifier(KeySample sample)
            {
                if (!modifierKeys.Contains(sample.Key))
                    return;
                if (sample.Down)
                    modifiers.Add(sample.Key);
                else
                    modifiers.Remove(sample.Key);
            }

            bool ChordAvailable()
            {
                bool winHeld = left || right;
                return winHeld && modifiers.Count == 0 && !tainted;
            }
        }
    }
}
