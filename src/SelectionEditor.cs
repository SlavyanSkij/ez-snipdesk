using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;

internal enum AnnotationTool
{
    Pen,
    Arrow,
    Rectangle
}

internal sealed class SelectionEditor : IDisposable
{
    private readonly CaptureFrame frame;
    private readonly Rectangle area;
    private readonly List<Mark> marks = new List<Mark>();
    private Bitmap canvas;
    private Mark pending;

    public AnnotationTool Tool { get; set; }
    public bool CanUndo { get { return marks.Count != 0; } }
    public bool Drawing { get { return pending != null; } }

    public SelectionEditor(CaptureFrame frame, Rectangle area)
    {
        this.frame = frame;
        this.area = area;
        canvas = frame.Crop(area);
    }

    public Rectangle Begin(Point position)
    {
        pending = new Mark(Tool, ToCanvas(position));
        return ToOverlay(pending.Bounds);
    }

    public Rectangle Move(Point position)
    {
        Rectangle dirty = pending.Move(ToCanvas(position));
        return ToOverlay(dirty);
    }

    public Rectangle Finish(Point position)
    {
        Move(position);
        Rectangle dirty = ToOverlay(pending.Bounds);
        if (pending.HasInk)
        {
            using (Graphics graphics = Graphics.FromImage(canvas))
                pending.Draw(graphics);
            marks.Add(pending);
        }
        pending = null;
        return dirty;
    }

    public Rectangle CancelStroke()
    {
        Rectangle dirty = ToOverlay(pending.Bounds);
        pending = null;
        return dirty;
    }

    public Rectangle Undo()
    {
        Mark removed = marks[marks.Count - 1];
        marks.RemoveAt(marks.Count - 1);
        using (Graphics graphics = Graphics.FromImage(canvas))
        {
            // Restore the affected pixels and replay any earlier marks crossing them.
            Rectangle dirty = Rectangle.Intersect(removed.Bounds, new Rectangle(Point.Empty, canvas.Size));
            graphics.SetClip(dirty);
            graphics.CompositingMode = CompositingMode.SourceCopy;
            graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
            graphics.PixelOffsetMode = PixelOffsetMode.Half;
            graphics.DrawImage(frame.Image, dirty, ToOverlay(dirty), GraphicsUnit.Pixel);
            graphics.CompositingMode = CompositingMode.SourceOver;
            graphics.PixelOffsetMode = PixelOffsetMode.Default;
            foreach (Mark mark in marks)
            {
                if (dirty.IntersectsWith(mark.Bounds))
                    mark.Draw(graphics);
            }
        }
        return ToOverlay(removed.Bounds);
    }

    public void Paint(Graphics graphics, Rectangle visibleInterior)
    {
        Rectangle source = new Rectangle(visibleInterior.X - area.X, visibleInterior.Y - area.Y,
            visibleInterior.Width, visibleInterior.Height);
        graphics.DrawImage(canvas, visibleInterior, source, GraphicsUnit.Pixel);
        if (pending == null || !source.IntersectsWith(pending.Bounds))
            return;

        GraphicsState state = graphics.Save();
        graphics.SetClip(visibleInterior, CombineMode.Intersect);
        graphics.CompositingMode = CompositingMode.SourceOver;
        graphics.PixelOffsetMode = PixelOffsetMode.Default;
        graphics.TranslateTransform(area.X, area.Y);
        pending.Draw(graphics);
        graphics.Restore(state);
    }

    public Bitmap CreateResult()
    {
        return (Bitmap)canvas.Clone();
    }

    private Point ToCanvas(Point point)
    {
        return new Point(
            Math.Max(0, Math.Min(area.Width - 1, point.X - area.X)),
            Math.Max(0, Math.Min(area.Height - 1, point.Y - area.Y)));
    }

    private Rectangle ToOverlay(Rectangle rectangle)
    {
        rectangle.Offset(area.Location);
        return rectangle;
    }

    public void Dispose()
    {
        canvas.Dispose();
    }

    private sealed class Mark
    {
        private static readonly Color Ink = Color.FromArgb(239, 50, 53);
        private readonly AnnotationTool tool;
        private readonly Point start;
        private readonly List<Point> points = new List<Point>();
        private Point end;
        private Rectangle extent;

        public bool HasInk { get { return tool == AnnotationTool.Pen || start != end; } }
        public Rectangle Bounds
        {
            get { return Rectangle.Inflate(extent, tool == AnnotationTool.Arrow ? 20 : 4, tool == AnnotationTool.Arrow ? 20 : 4); }
        }

        public Mark(AnnotationTool tool, Point start)
        {
            this.tool = tool;
            this.start = end = start;
            extent = Between(start, end);
            if (tool == AnnotationTool.Pen)
                points.Add(start);
        }

        public Rectangle Move(Point position)
        {
            Rectangle previous = Bounds;
            if (position == end)
                return previous;

            Point oldEnd = end;
            end = position;
            if (tool == AnnotationTool.Pen)
            {
                points.Add(end);
                Rectangle segment = Between(oldEnd, end);
                extent = Rectangle.Union(extent, segment);
                return Rectangle.Inflate(segment, 4, 4);
            }

            extent = Between(start, end);
            return Rectangle.Union(previous, Bounds);
        }

        private static Rectangle Between(Point first, Point last)
        {
            return Rectangle.FromLTRB(Math.Min(first.X, last.X), Math.Min(first.Y, last.Y),
                Math.Max(first.X, last.X) + 1, Math.Max(first.Y, last.Y) + 1);
        }

        public void Draw(Graphics graphics)
        {
            if (!HasInk)
                return;

            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var pen = new Pen(Ink, 3f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                switch (tool)
                {
                    case AnnotationTool.Pen:
                        if (points.Count == 1)
                        {
                            using (var brush = new SolidBrush(Ink))
                                graphics.FillEllipse(brush, end.X - 1.5f, end.Y - 1.5f, 3, 3);
                        }
                        else
                            graphics.DrawLines(pen, points.ToArray());
                        break;
                    case AnnotationTool.Rectangle:
                        graphics.DrawRectangle(pen, extent.X, extent.Y, extent.Width - 1, extent.Height - 1);
                        break;
                    case AnnotationTool.Arrow:
                        DrawArrow(graphics, pen);
                        break;
                }
            }
        }

        private void DrawArrow(Graphics graphics, Pen pen)
        {
            double angle = Math.Atan2(end.Y - start.Y, end.X - start.X);
            double distance = Math.Sqrt(Math.Pow(end.X - start.X, 2) + Math.Pow(end.Y - start.Y, 2));
            double head = Math.Min(16, distance * 0.65);
            const double spread = Math.PI / 6;
            var left = new PointF((float)(end.X - head * Math.Cos(angle - spread)),
                (float)(end.Y - head * Math.Sin(angle - spread)));
            var right = new PointF((float)(end.X - head * Math.Cos(angle + spread)),
                (float)(end.Y - head * Math.Sin(angle + spread)));
            graphics.DrawLine(pen, start, end);
            graphics.DrawLines(pen, new[] { left, new PointF(end.X, end.Y), right });
        }
    }
}
