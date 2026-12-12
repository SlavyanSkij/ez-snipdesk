using System;
using System.Drawing;

[Flags]
internal enum FrameGrip
{
    None = 0, Left = 1, Right = 2, Top = 4, Bottom = 8, Move = 16
}

internal static class SelectionGeometry
{
    internal static Rectangle FixedArea(Point center, Rectangle limit, Size size)
    {
        if (size.Width < 2 || size.Height < 2 || size.Width > limit.Width || size.Height > limit.Height)
            return Rectangle.Empty;
        return new Rectangle(Clamp(center.X - size.Width / 2, limit.Left, limit.Right - size.Width),
            Clamp(center.Y - size.Height / 2, limit.Top, limit.Bottom - size.Height), size.Width, size.Height);
    }

    internal static Rectangle Drag(Point anchor, Point end, Rectangle limit)
    {
        return Rectangle.Intersect(limit, Rectangle.FromLTRB(
            Math.Min(anchor.X, end.X), Math.Min(anchor.Y, end.Y),
            Math.Max(anchor.X, end.X), Math.Max(anchor.Y, end.Y)));
    }

    public static FrameGrip HitTest(Rectangle area, Point point, int margin, bool moveInside)
    {
        if (!Rectangle.Inflate(area, margin, margin).Contains(point))
            return FrameGrip.None;

        int left = Math.Abs(point.X - area.Left);
        int right = Math.Abs(point.X - (area.Right - 1));
        int top = Math.Abs(point.Y - area.Top);
        int bottom = Math.Abs(point.Y - (area.Bottom - 1));
        FrameGrip grip = FrameGrip.None;
        if (Math.Min(left, right) < margin)
            grip |= left <= right ? FrameGrip.Left : FrameGrip.Right;
        if (Math.Min(top, bottom) < margin)
            grip |= top <= bottom ? FrameGrip.Top : FrameGrip.Bottom;
        return grip == FrameGrip.None && moveInside ? FrameGrip.Move : grip;
    }

    public static Rectangle Adjust(Rectangle area, Rectangle limit, FrameGrip grip, Point delta)
    {
        if (grip == FrameGrip.Move)
            return new Rectangle(Clamp(area.X + delta.X, limit.Left, limit.Right - area.Width),
                Clamp(area.Y + delta.Y, limit.Top, limit.Bottom - area.Height), area.Width, area.Height);

        int left = area.Left, right = area.Right, top = area.Top, bottom = area.Bottom;
        if ((grip & FrameGrip.Left) != 0)
            left = Clamp(left + delta.X, limit.Left, right - 2);
        if ((grip & FrameGrip.Right) != 0)
            right = Clamp(right + delta.X, left + 2, limit.Right);
        if ((grip & FrameGrip.Top) != 0)
            top = Clamp(top + delta.Y, limit.Top, bottom - 2);
        if ((grip & FrameGrip.Bottom) != 0)
            bottom = Clamp(bottom + delta.Y, top + 2, limit.Bottom);
        return Rectangle.FromLTRB(left, top, right, bottom);
    }

    private static int Clamp(int value, int min, int max)
    {
        return Math.Max(min, Math.Min(value, max));
    }
}
