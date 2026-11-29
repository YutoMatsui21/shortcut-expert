namespace ShortcutExpert.Validation
{
    using System;
    using System.Drawing;

    partial class EightOperationProbe
    {
        static string Shape(Rect frame, Rectangle work)
        {
            string side = HorizontalSide(frame, work);
            string vertical = VerticalBand(frame, work);
            if (side == null)
                return "other";
            if (vertical == "full")
                return "half-" + side;
            return vertical == null ? "other" : "quarter-" + vertical + "-" + side;
        }

        static string HorizontalSide(Rect frame, Rectangle work)
        {
            int mid = work.Left + work.Width / 2;
            bool left = Near(frame.L, work.Left) && Near(frame.R, mid);
            bool right = Near(frame.L, mid) && Near(frame.R, work.Right);
            return left ? "left"
                : right ? "right"
                : null;
        }

        static string VerticalBand(Rect frame, Rectangle work)
        {
            int mid = work.Top + work.Height / 2;
            bool top = Near(frame.T, work.Top) && Near(frame.B, mid);
            bool bottom = Near(frame.T, mid) && Near(frame.B, work.Bottom);
            if (top)
                return "top";
            if (bottom)
                return "bottom";
            return Near(frame.T, work.Top) && Near(frame.B, work.Bottom) ? "full" : null;
        }

        static bool Near(int left, int right)
        {
            return Math.Abs(left - right) <= 3;
        }
    }
}
