namespace ShortcutExpert.Validation
{
    using System;
    using System.Drawing;
    using System.Runtime.InteropServices;
    using System.Windows.Forms;

    partial class EightOperationProbe
    {
        class Snapshot
        {
            public string state = "unknown",
                shape = "unknown";
            public bool? arranged;
            public bool visible;

            // Monitor identity and coordinates are memory-only, never serialized.
            public IntPtr monitor;
            public Rect rect;
            public string monitorRole = "unknown"; // Fixed role only; no device identifier or coordinates.

            public object Safe()
            {
                return new
                {
                    state,
                    shape,
                    arranged,
                    visible,
                    monitorRole,
                };
            }
        }

        static string MonitorRole(Screen screen)
        {
            if (screen.Primary)
                return "primary";
            int i = 0;
            foreach (Screen s in Screen.AllScreens)
                if (!s.Primary)
                {
                    i++;
                    if (s.DeviceName == screen.DeviceName)
                        return "secondary-" + i;
                }
            return "unknown";
        }

        static Snapshot Read()
        {
            if (destroyed)
                return new Snapshot
                {
                    state = "closed",
                    shape = "none",
                    visible = false,
                };
            var s = new Snapshot();
            var p = new Placement();
            p.Length = (uint)Marshal.SizeOf(p);
            if (!GetWindowPlacement(targetHandle, ref p))
                return s;
            s.state = PlacementState(p);
            s.visible = IsWindowVisible(targetHandle);
            s.monitor = MonitorFromWindow(targetHandle, 0);
            s.monitorRole = MonitorRole(Screen.FromHandle(targetHandle));
            if (arrangedApi != null)
                s.arranged = arrangedApi(targetHandle) != 0;
            Rect r;
            if (DwmGetWindowAttribute(targetHandle, 9, out r, Marshal.SizeOf(typeof(Rect))) == 0)
            {
                s.rect = r;
                Rectangle w = Screen.FromHandle(targetHandle).WorkingArea;
                s.shape = s.state == "normal" ? Shape(r, w) : "none";
            }
            return s;
        }

        static string PlacementState(Placement placement)
        {
            switch (placement.Show)
            {
                case 3:
                    return "maximized";
                case 2:
                case 6:
                case 7:
                    return "minimized";
                case 1:
                    return "normal";
                default:
                    return "other";
            }
        }

        static void Sample()
        {
            Snapshot next = Read();
            if (last != null)
                CountTransitions(next);
            last = next;
            previousShape = next.shape;
        }

        static void CountTransitions(Snapshot next)
        {
            if (MonitorChanged(last, next))
                monitorTransitions++;
            if (next.state != last.state)
                CountShowTransition(next);
            if (next.shape != previousShape)
                CountShapeTransition(next);
        }

        static bool MonitorChanged(Snapshot before, Snapshot after)
        {
            return before.monitor != IntPtr.Zero
                && after.monitor != IntPtr.Zero
                && before.monitor != after.monitor;
        }

        static void CountShowTransition(Snapshot next)
        {
            if (next.state == "maximized")
                maximizeTransitions++;
            if (next.state == "minimized")
                minimizeTransitions++;
            if (last.state == "maximized" && next.state == "normal")
                restoreTransitions++;
        }

        static void CountShapeTransition(Snapshot next)
        {
            if (next.shape.StartsWith("half-"))
                halfTransitions++;
            if (next.shape.StartsWith("quarter-"))
                quarterTransitions++;
        }
    }
}
