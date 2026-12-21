using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Drawing.Drawing2D;

internal enum AnnotationTool
{
    Pen,
    Arrow,
    Rectangle,
    Cover,
    Text, Select, Oval, Marker, Number, Blur, Pixelate, Picker
}

internal sealed class SelectionEditor : IDisposable
{
    private readonly CaptureFrame frame;
    private Rectangle area;
    private readonly Point markOrigin;
    private readonly List<Mark> marks = new List<Mark>();
    private readonly Stack<Change> undo = new Stack<Change>();
    private readonly Stack<Change> redo = new Stack<Change>();
    internal Action Committed;
    internal void Suspend()
    {
        CancelStroke();
        Changed = null;
        Committed = null;
        canvas.Dispose();
        canvas = null;
    }

    internal void Resume() { canvas = Compose(area, null); }
    internal void ForgetRedo() { redo.Clear(); }
    private int selected = -1;
    private Point grab;
    private Mark original;
    public Color ColorValue = Color.FromArgb(239, 50, 53);
    public int Thickness = 3;
    public event Action Changed;
    public bool CanRedo { get { return redo.Count > 0; } }
    public bool HasSelection { get { return selected >= 0; } }
    private sealed class Change
    {
        public int Index;
        public Mark Before, After;
    }
    private Bitmap canvas;
    private Bitmap dragBackground;
    private Mark pending;

    public AnnotationTool Tool { get; set; }
    public bool CanUndo { get { return undo.Count != 0; } }
    public bool Drawing { get { return pending != null; } }

    public SelectionEditor(CaptureFrame frame, Rectangle area)
    {
        this.frame = frame;
        this.area = area;
        markOrigin = area.Location;
        canvas = frame.Crop(area);
    }

    public Rectangle Begin(Point position)
    {
        if (Tool == AnnotationTool.Select)
            return BeginSelection(position);
        bool clearOutline = selected >= 0;
        if (clearOutline)
            ClearSelection();
        Point point = ToCanvas(position);
        if (Tool == AnnotationTool.Picker)
        {
            ColorValue = canvas.GetPixel(position.X - area.X, position.Y - area.Y);
            Notify();
            return area;
        }
        int number = 1;
        if (Tool == AnnotationTool.Number)
            foreach (Mark mark in marks)
                number = Math.Max(number, mark.Number + 1);
        pending = new Mark(Tool, point, ColorValue, Thickness, number);
        return clearOutline ? area : ToOverlayMark(pending.Bounds);
    }

    public bool HitObject(Point location)
    {
        Point point = ToCanvas(location);
        return area.Contains(location) && marks.Exists(m => m.Hit(point));
    }

    public Rectangle BeginSelection(Point location)
    {
        CancelStroke();
        grab = ToCanvas(location);
        selected = area.Contains(location) ? marks.FindLastIndex(m => m.Hit(grab)) : -1;
        original = pending = selected < 0 ? null : marks[selected];
        Notify();
        return area;
    }

    public Rectangle Move(Point position)
    {
        if (pending == null) return area;
        Point point = ToCanvas(position);
        if (original != null)
        {
            Rectangle previous = pending.Bounds;
            int dx = point.X - grab.X, dy = point.Y - grab.Y;
            if (original.Text != null)
            {
                Rectangle box = ToOverlayMark(original.TextBox);
                dx = Math.Max(area.Left - box.Left, Math.Min(area.Right - box.Right, dx));
                dy = Math.Max(area.Top - box.Top, Math.Min(area.Bottom - box.Bottom, dy));
            }
            if (dragBackground == null && (dx != 0 || dy != 0))
                dragBackground = Compose(area, original);
            pending = dx == 0 && dy == 0 ? original : original.Shift(dx, dy);
            return ToOverlayMark(Rectangle.Inflate(Rectangle.Union(previous, pending.Bounds), 3, 3));
        }
        return ToOverlayMark(pending.Move(point));
    }

    public Rectangle Finish(Point position)
    {
        if (pending == null) return area;
        Move(position);
        Mark finished = pending;
        pending = null;
        if (original != null)
        {
            bool moved = finished != original;
            CancelStroke();
            if (moved)
                Commit(selected, finished);
        }
        else if (finished.HasInk)
        {
            Commit(marks.Count, finished);
            return ToOverlayMark(finished.Bounds);
        }
        return area;
    }

    public string TextAt(Point position)
    {
        Mark mark = marks.FindLast(m => m.Text != null && m.Hit(ToCanvas(position)));
        return mark == null ? null : mark.Text;
    }

    public bool TryText(Point location, out Rectangle bounds, out string value, out Color ink)
    {
        Point point = ToCanvas(location);
        Mark text = area.Contains(location) ? marks.FindLast(m => m.Text != null && m.Hit(point)) : null;
        bounds = text == null ? Rectangle.Empty : ToOverlayMark(text.TextBox);
        value = text == null ? null : text.Text;
        ink = text == null ? ColorValue : text.Ink;
        return text != null;
    }

    public int TextSizeAt(Point location)
    {
        Mark text = marks.FindLast(m => m.Text != null && m.Hit(ToCanvas(location)));
        return text == null ? 20 : text.FontPixels;
    }

    public Bitmap InputBackground(Rectangle box, bool replace)
    {
        Rectangle local = box;
        local.Offset(-markOrigin.X, -markOrigin.Y);
        Mark excluded = replace ? marks.FindLast(m => m.Text != null && m.TextBox == local) : null;
        return Compose(box, excluded);
    }

    public void SetText(Rectangle bounds, string value, Color ink, bool replace, int pixels = 20)
    {
        bounds.Offset(-markOrigin.X, -markOrigin.Y);
        int index = replace ? marks.FindLastIndex(m => m.Text != null && m.TextBox == bounds) : marks.Count;
        if (index < 0 || bounds.Width <= 0 || bounds.Height <= 0)
            return;
        if (string.IsNullOrWhiteSpace(value))
        {
            if (replace) Commit(index, null);
            return;
        }
        if (replace && marks[index].Text == value && marks[index].Ink == ink && marks[index].FontPixels == pixels)
            return;
        Commit(index, new Mark(bounds, value, ink, pixels));
    }

    public static Font FitText(string value, Size size, int maximum = 1024)
    {
        int low = 1, high = Math.Max(1, Math.Min(size.Height, maximum));
        if (!string.IsNullOrEmpty(value) && size.Width > 0 && size.Height > 0)
        {
            using (var sample = new Bitmap(1, 1))
            using (Graphics graphics = Graphics.FromImage(sample))
            using (var format = new StringFormat { Trimming = StringTrimming.None })
            {
                while (low < high)
                {
                    int mid = (low + high + 1) / 2;
                    using (var font = new Font("Segoe UI", mid, FontStyle.Bold, GraphicsUnit.Pixel))
                    {
                        int fitted, lines;
                        // GDI+ can report clipped lines as fitted when constrained vertically.
                        SizeF measured = graphics.MeasureString(value, font, new SizeF(size.Width, 1000000),
                            format, out fitted, out lines);
                        if (fitted == value.Length && measured.Width <= size.Width && measured.Height <= size.Height)
                            low = mid;
                        else
                            high = mid - 1;
                    }
                }
            }
        }
        return new Font("Segoe UI", low, FontStyle.Bold, GraphicsUnit.Pixel);
    }

    public Rectangle AddText(Point position, string value)
    {
        Point point = ToCanvas(position);
        int index = marks.FindLastIndex(m => m.Text != null && m.Hit(point));
        Mark text;
        using (Graphics graphics = Graphics.FromImage(canvas))
            text = new Mark(index < 0 ? point : marks[index].Start, value, graphics,
                index < 0 ? (Tool == AnnotationTool.Text ? ColorValue : Color.White) : marks[index].Ink,
                index < 0 ? Thickness : marks[index].Width);
        Commit(index < 0 ? marks.Count : index, text);
        return area;
    }

    public Rectangle CancelStroke()
    {
        if (dragBackground != null)
        {
            dragBackground.Dispose();
            dragBackground = null;
        }
        pending = original = null;
        return area;
    }

    public void ClearSelection() { selected = -1; Notify(); }

    public Rectangle DeleteSelected()
    {
        if (selected >= 0) Commit(selected, null);
        return area;
    }

    private void Commit(int index, Mark after)
    {
        var change = new Change { Index = index, Before = index < marks.Count ? marks[index] : null, After = after };
        if (undo.Count >= 128)
        {
            Change[] recent = undo.ToArray();
            undo.Clear();
            for (int i = 126; i >= 0; i--) undo.Push(recent[i]);
        }
        undo.Push(change);
        redo.Clear();
        if (Committed != null) Committed();
        Apply(change, false);
    }

    private void Notify() { if (Changed != null) Changed(); }

    private void Apply(Change change, bool reverse)
    {
        Mark removed = reverse ? change.After : change.Before;
        Mark added = reverse ? change.Before : change.After;
        if (removed != null) marks.RemoveAt(change.Index);
        if (added != null) marks.Insert(change.Index, added);
        selected = added != null && (Tool == AnnotationTool.Select || (removed != null && selected == change.Index))
            ? change.Index : -1;
        if (removed == null && change.Index == marks.Count - 1)
            Render(canvas, area, added);
        else
            Rebuild(area);
        Notify();
    }

    public Rectangle Undo()
    {
        if (CanUndo)
        {
            Change change = undo.Pop();
            redo.Push(change);
            Apply(change, true);
        }
        return area;
    }

    public Rectangle Redo()
    {
        if (CanRedo)
        {
            Change change = redo.Pop();
            undo.Push(change);
            Apply(change, false);
        }
        return area;
    }

    public void Paint(Graphics graphics, Rectangle visibleInterior)
    {
        Rectangle visibleCanvas = Rectangle.Intersect(visibleInterior, area);
        if (visibleCanvas != visibleInterior)
            PaintSlice(graphics, frame.Image, Point.Empty, visibleInterior);
        if (visibleCanvas.Width <= 0 || visibleCanvas.Height <= 0)
            return;

        visibleInterior = visibleCanvas;
        PaintSlice(graphics, dragBackground ?? canvas, area.Location, visibleInterior);
        if (pending == null && selected < 0)
            return;

        GraphicsState state = graphics.Save();
        graphics.SetClip(visibleInterior, CombineMode.Intersect);
        graphics.CompositingMode = CompositingMode.SourceOver;
        graphics.PixelOffsetMode = PixelOffsetMode.Default;
        graphics.TranslateTransform(markOrigin.X, markOrigin.Y);
        if (pending != null && (original == null || dragBackground != null))
        {
            if (dragBackground != null && pending.IsFilter)
            {
                Rectangle patch = Rectangle.Intersect(area, ToOverlayMark(pending.Bounds));
                if (patch.Width > 0 && patch.Height > 0)
                {
                    Rectangle crop = patch;
                    crop.Offset(-area.X, -area.Y);
                    using (Bitmap filtered = dragBackground.Clone(crop, dragBackground.PixelFormat))
                    {
                        Render(filtered, patch, pending);
                        graphics.DrawImageUnscaled(filtered, patch.X - markOrigin.X, patch.Y - markOrigin.Y);
                    }
                }
            }
            else
                pending.Draw(graphics);
        }
        if (selected >= 0)
        {
            Rectangle outline = (pending ?? marks[selected]).Bounds;
            graphics.DrawRectangle(Pens.White, outline);
            using (var pen = new Pen(Color.RoyalBlue) { DashStyle = DashStyle.Dash })
                graphics.DrawRectangle(pen, outline);
        }
        graphics.Restore(state);
    }

    private static void PaintSlice(Graphics graphics, Bitmap image, Point origin, Rectangle clip)
    {
        GraphicsState saved = graphics.Save();
        graphics.SetClip(clip, CombineMode.Intersect);
        graphics.DrawImageUnscaled(image, origin);
        graphics.Restore(saved);
    }

    public Bitmap CreateResult()
    {
        return (Bitmap)canvas.Clone();
    }

    public void Reframe(Rectangle next)
    {
        if (next == area)
            return;

        ClearSelection();
        redo.Clear();
        if (Committed != null) Committed();
        Rebuild(next);
        Notify();
    }

    private void Render(Bitmap target, Rectangle bounds, Mark mark)
    {
        Point offset = new Point(markOrigin.X - bounds.X, markOrigin.Y - bounds.Y);
        if (mark.IsFilter)
        {
            mark.Filter(target, offset);
            return;
        }
        using (Graphics graphics = Graphics.FromImage(target))
        {
            graphics.TranslateTransform(offset.X, offset.Y);
            mark.Draw(graphics);
        }
    }

    private Bitmap Compose(Rectangle next, Mark excluded)
    {
        Bitmap updated = frame.Crop(next);
        try
        {
            foreach (Mark mark in marks)
                if (mark != excluded && next.IntersectsWith(ToOverlayMark(mark.Bounds)))
                    Render(updated, next, mark);
        }
        catch
        {
            updated.Dispose();
            throw;
        }
        return updated;
    }

    private void Rebuild(Rectangle next)
    {
        Bitmap updated = Compose(next, null);
        canvas.Dispose();
        canvas = updated;
        area = next;
    }

    private Point ToCanvas(Point point)
    {
        return new Point(
            Math.Max(area.Left, Math.Min(area.Right - 1, point.X)) - markOrigin.X,
            Math.Max(area.Top, Math.Min(area.Bottom - 1, point.Y)) - markOrigin.Y);
    }

    private Rectangle ToOverlayMark(Rectangle bounds)
    {
        bounds.Offset(markOrigin);
        return bounds;
    }

    public void Dispose()
    {
        CancelStroke();
        if (canvas != null) canvas.Dispose();
    }

    internal bool SelectedText { get { return selected >= 0 && marks[selected].Text != null; } }
    internal Color SelectedColor { get { return marks[selected].Ink; } }
    internal int SelectedWidth { get { return marks[selected].StyleWidth; } }

    internal void Restyle(Color? ink, int? pixels)
    {
        if (selected < 0 || Drawing) return;
        Mark item = marks[selected];
        if (item.IsCover) return;
        Commit(selected, item.Restyle(ink ?? item.Ink, pixels ?? item.StyleWidth));
    }

    internal EditSource Snapshot()
    {
        if (marks.Count == 0) return null;
        using (var stream = new MemoryStream())
        using (var writer = new BinaryWriter(stream))
        {
            writer.Write(1);
            writer.Write(marks.Count);
            bool cover = false;
            foreach (Mark item in marks)
            {
                cover |= item.IsCover;
                item.Shift(markOrigin.X-area.X,markOrigin.Y-area.Y).Write(writer);
            }
            return new EditSource { Image = frame.Crop(area), Marks = stream.ToArray(), HasCover = cover };
        }
    }

    internal void Restore(byte[] bytes)
    {
        if (bytes == null) return;
        using (var stream = new MemoryStream(bytes, false))
        using (var reader = new BinaryReader(stream))
        {
            if (reader.ReadInt32() != 1) throw new InvalidDataException();
            int count = reader.ReadInt32();
            if (count < 0 || count > 100000) throw new InvalidDataException();
            for (int i = 0; i < count; i++) marks.Add(new Mark(reader));
            if (stream.Position != stream.Length) throw new InvalidDataException();
        }
        Rebuild(area);
        Notify();
    }

    private sealed class Mark
    {
        public Color Ink;
        public int Width, Number;
        public readonly string Text;
        private readonly float fittedSize;
        public int FontPixels { get { return (int)fittedSize; } }
        public Rectangle TextBox { get { return extent; } }
        private readonly AnnotationTool tool;
        private Point start, end;
        private List<Point> points = new List<Point>();
        private Rectangle extent;
        public Point Start { get { return start; } }
        public bool IsFilter { get { return tool == AnnotationTool.Pixelate || tool == AnnotationTool.Blur; } }
        private bool Freehand { get { return tool == AnnotationTool.Pen || tool == AnnotationTool.Marker; } }
        public bool HasInk { get { return Freehand || Text != null || Number != 0 || start != end; } }
        private int Padding { get { return Width + (tool == AnnotationTool.Arrow ? 18 : 2); } }
        public Rectangle Bounds { get { return Rectangle.Inflate(extent, Padding, Padding); } }

        public Mark(AnnotationTool tool, Point start, Color color, int width, int number = 0)
        {
            this.tool = tool;
            Ink = tool == AnnotationTool.Marker ? Color.FromArgb(95, color) : color;
            Width = tool == AnnotationTool.Marker ? width * 4 : width;
            this.start = end = start;
            Number = tool == AnnotationTool.Number ? number : 0;
            extent = Between(start, end);
            if (Number != 0) extent.Inflate(11 + width, 11 + width);
            if (Freehand) points.Add(start);
        }

        public Mark(Point start, string value, Graphics graphics, Color color, int width)
            : this(AnnotationTool.Text, start, color, width)
        {
            Text = value;
            using (Font font = TextFont())
                extent = new Rectangle(start, Size.Ceiling(graphics.MeasureString(value, font)) + new Size(2, 2));
        }

        public Mark(Rectangle box, string value, Color ink, int pixels)
            : this(AnnotationTool.Text, box.Location, ink, 0)
        {
            Text = value;
            extent = box;
            using (Font font = FitText(value, box.Size, pixels))
                fittedSize = font.Size;
        }

        public bool IsCover { get { return tool == AnnotationTool.Cover; } }
        public int StyleWidth { get { return Text != null ? Math.Max(1, FontPixels) : tool == AnnotationTool.Marker ? Width/4 : Width; } }

        public Mark Restyle(Color ink, int pixels)
        {
            if (Text != null) return new Mark(extent, Text, ink, pixels);
            Mark copy = (Mark)MemberwiseClone();
            copy.Ink = tool == AnnotationTool.Marker ? Color.FromArgb(95,ink) : Color.FromArgb(255,ink);
            copy.Width = tool == AnnotationTool.Marker ? pixels*4 : pixels;
            if (Number != 0) copy.extent.Inflate(pixels - Width,pixels - Width);
            return copy;
        }

        public void Write(BinaryWriter writer)
        {
            writer.Write((int)tool); writer.Write(Ink.ToArgb()); writer.Write(Width); writer.Write(Number);
            writer.Write(Text ?? ""); writer.Write(fittedSize);
            writer.Write(start.X); writer.Write(start.Y); writer.Write(end.X); writer.Write(end.Y);
            writer.Write(extent.X); writer.Write(extent.Y); writer.Write(extent.Width); writer.Write(extent.Height);
            writer.Write(points.Count);
            foreach (Point point in points) { writer.Write(point.X); writer.Write(point.Y); }
        }

        public Mark(BinaryReader reader)
        {
            tool = (AnnotationTool)reader.ReadInt32();
            Ink = Color.FromArgb(reader.ReadInt32()); Width = reader.ReadInt32(); Number = reader.ReadInt32();
            string value = reader.ReadString(); Text = value.Length == 0 ? null : value;
            fittedSize = reader.ReadSingle();
            start = new Point(reader.ReadInt32(),reader.ReadInt32());
            end = new Point(reader.ReadInt32(),reader.ReadInt32());
            extent = new Rectangle(reader.ReadInt32(),reader.ReadInt32(),reader.ReadInt32(),reader.ReadInt32());
            int count = reader.ReadInt32();
            if (!Enum.IsDefined(typeof(AnnotationTool),tool) || Width < 0 || Width > 128 ||
                !(fittedSize >= 0 && fittedSize <= 1024) || value.Length > 4096 ||
                count < 0 || count > 1000000 || Freehand && count == 0 ||
                extent.Width < 1 || extent.Height < 1 || extent.Width > 100000 || extent.Height > 100000)
                throw new InvalidDataException();
            for (int i = 0; i < count; i++) points.Add(new Point(reader.ReadInt32(),reader.ReadInt32()));
        }

        private Font TextFont()
        {
            return new Font("Segoe UI", fittedSize > 0 ? fittedSize : 16 + Width * 2, FontStyle.Bold, GraphicsUnit.Pixel);
        }

        public bool Hit(Point point)
        {
            if (Text != null) return extent.Contains(point);
            if (!Bounds.Contains(point)) return false;
            if (tool == AnnotationTool.Rectangle)
                return !Rectangle.Inflate(extent, -Padding, -Padding).Contains(point);
            if (tool == AnnotationTool.Arrow || (Freehand && points.Count > 1))
            {
                using (var path = new GraphicsPath())
                using (var pen = new Pen(Color.Black, Width + 8))
                {
                    if (Freehand) path.AddLines(points.ToArray());
                    else path.AddLine(start, end);
                    return path.IsOutlineVisible(point, pen);
                }
            }
            return true;
        }

        public Mark Shift(int dx, int dy)
        {
            Mark moved = (Mark)MemberwiseClone();
            moved.start.Offset(dx, dy);
            moved.end.Offset(dx, dy);
            moved.extent.Offset(dx, dy);
            if (Freehand)
                moved.points = points.ConvertAll(p => new Point(p.X + dx, p.Y + dy));
            return moved;
        }

        // Sample only the already composited image, never the original screenshot.
        public void Filter(Bitmap target, Point offset)
        {
            Rectangle rect = extent;
            rect.Offset(offset);
            rect.Intersect(new Rectangle(Point.Empty, target.Size));
            if (rect.Width <= 0 || rect.Height <= 0) return;
            int block = 5 + Width * 2;
            using (var small = new Bitmap(Math.Max(1, rect.Width / block), Math.Max(1, rect.Height / block)))
            using (var wrap = new System.Drawing.Imaging.ImageAttributes())
            {
                wrap.SetWrapMode(WrapMode.TileFlipXY);
                using (Graphics g = Graphics.FromImage(small))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    g.DrawImage(target, new Rectangle(Point.Empty, small.Size), rect, GraphicsUnit.Pixel);
                }
                using (Graphics g = Graphics.FromImage(target))
                {
                    g.InterpolationMode = tool == AnnotationTool.Blur ? InterpolationMode.HighQualityBilinear : InterpolationMode.NearestNeighbor;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    g.DrawImage(small, rect, 0, 0, small.Width, small.Height, GraphicsUnit.Pixel, wrap);
                }
            }
        }

        public Rectangle Move(Point position)
        {
            Rectangle previous = Bounds;
            if (position == end || Number != 0)
                return previous;

            Point oldEnd = end;
            end = position;
            if (Freehand)
            {
                points.Add(end);
                Rectangle segment = Between(oldEnd, end);
                extent = Rectangle.Union(extent, segment);
                return Rectangle.Inflate(segment, Padding, Padding);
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

            if (tool == AnnotationTool.Cover)
            {
                GraphicsState state = graphics.Save();
                graphics.SmoothingMode = SmoothingMode.None;
                graphics.PixelOffsetMode = PixelOffsetMode.None;
                graphics.CompositingMode = CompositingMode.SourceCopy;
                graphics.FillRectangle(Brushes.Black, extent);
                graphics.Restore(state);
                return;
            }

            if (tool == AnnotationTool.Text)
            {
                using (Font font = TextFont())
                using (var ink = new SolidBrush(Ink))
                using (var format = new StringFormat { Trimming = StringTrimming.None })
                {
                    graphics.DrawString(Text, font, ink, extent, format);
                }
                return;
            }

            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            if (Number != 0)
            {
                using (var brush = new SolidBrush(Ink))
                using (var font = new Font("Segoe UI", extent.Height * 0.48f, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    graphics.FillEllipse(brush, extent);
                    graphics.DrawString(Number.ToString(), font, Ink.GetBrightness() > 0.6f ? Brushes.Black : Brushes.White, extent, format);
                }
                return;
            }
            using (var pen = new Pen(Ink, Width) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                switch (tool)
                {
                    case AnnotationTool.Oval:
                        graphics.DrawEllipse(pen, extent);
                        break;
                    case AnnotationTool.Marker:
                    case AnnotationTool.Pen:
                        if (points.Count == 1)
                        {
                            using (var brush = new SolidBrush(Ink))
                                graphics.FillEllipse(brush, end.X - Width / 2f, end.Y - Width / 2f, Width, Width);
                        }
                        else
                            graphics.DrawLines(pen, points.ToArray());
                        break;
                    case AnnotationTool.Blur:
                    case AnnotationTool.Pixelate:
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
