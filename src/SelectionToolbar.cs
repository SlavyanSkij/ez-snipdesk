using System.Collections.Generic;
using System.Drawing;
using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows.Forms;

internal enum EditorIcon
{
    Move,
    Pen,
    Arrow,
    Rectangle,
    Text,
    Cover,
    Save,
    Undo,
    Copy,
    Close, Oval, Number, Marker, Blur, Pixelate, Picker, Redo
}

internal sealed class SelectionToolbar : ToolStrip
{
    private readonly List<Image> images = new List<Image>();
    private readonly int buttonSize;
    private readonly int iconSize;
    private readonly Timer timer = new Timer { Interval = 15 };
    private readonly List<AnimatedButton> moving = new List<AnimatedButton>();
    private readonly bool animate;
    private static readonly string[,] Cells =
    {
        { "move", "pen", "arrow", "rectangle", "text", "cover", "number", "picker", "color", "width", "undo", "redo", "copy", "close" },
        { null, "marker", null, "oval", null, "pixelate", null, null, null, null, null, null, "save", null },
        { null, null, null, null, null, "blur", null, null, null, null, null, null, null, null }
    };
    private Point[] outline;

    public SelectionToolbar(int dpi)
    {
        Dock = DockStyle.None;
        GripStyle = ToolStripGripStyle.Hidden;
        Cursor = Cursors.Default;
        AutoSize = false;
        ShowItemToolTips = true;
        Padding = new Padding(Scale(5, dpi));
        buttonSize = Scale(34, dpi);
        iconSize = Scale(22, dpi);
        CanOverflow = false;
        LayoutStyle = ToolStripLayoutStyle.Table;
        var table = (TableLayoutSettings)LayoutSettings;
        table.ColumnCount = Cells.GetLength(1);
        table.RowCount = Cells.GetLength(0);
        for (int column = 0; column < table.ColumnCount; column++)
            table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        for (int row = 0; row < Cells.GetLength(0); row++)
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, buttonSize + 2));
        Renderer = new ToolbarRenderer();
        animate = Prefs.Animations;
        BackColor = Prefs.Surface;
        ForeColor = Prefs.Foreground;
        timer.Tick += delegate
        {
            long now = Stopwatch.GetTimestamp();
            for (int i = moving.Count - 1; i >= 0; i--)
            {
                AnimatedButton button = moving[i];
                if (button.UpdateHover(now))
                    moving.RemoveAt(i);
                button.Invalidate();
            }
            if (moving.Count == 0)
                timer.Stop();
        };
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (buttonSize == 0 || Items["close"] == null || Items["width"] == null)
            return;

        // Follow the actual table cells, so changing the width selector or DPI
        // also moves the exposed parts of the underlying capture surface.
        int bottom = Padding.Top + buttonSize + 2 + Padding.Bottom;
        var edge = new List<Point> { Point.Empty, new Point(0, bottom) };
        for (int column = 0; column < Cells.GetLength(1); column++)
        {
            if (Cells[1, column] == null) continue;
            var first = Items[Cells[1, column]];
            var last = Items[Cells[2, column] ?? Cells[1, column]];
            if (first == null || last == null) return;
            int left = first.Bounds.Left - 1;
            int right = first.Bounds.Right + 1;
            int end = last.Bounds.Bottom + 1 + Padding.Bottom;
            edge.Add(new Point(left, bottom));
            edge.Add(new Point(left, end));
            edge.Add(new Point(right, end));
            edge.Add(new Point(right, bottom));
        }
        edge.Add(new Point(Width, bottom));
        edge.Add(new Point(Width, 0));
        outline = edge.ToArray();
        using (var shape = new GraphicsPath())
        {
            shape.AddPolygon(outline);
            Region = new Region(shape);
        }
    }

    protected override void OnItemAdded(ToolStripItemEventArgs e)
    {
        base.OnItemAdded(e);
        for (int row = 0; row < Cells.GetLength(0); row++)
            for (int column = 0; column < Cells.GetLength(1); column++)
                if (Cells[row, column] == e.Item.Name)
                {
                    var table = (TableLayoutSettings)LayoutSettings;
                    table.SetCellPosition(e.Item, new TableLayoutPanelCellPosition(column, row));
                    if (e.Item.Name == "color")
                    {
                        e.Item.AutoSize = false;
                        e.Item.Size = new Size(buttonSize, buttonSize);
                    }
                    e.Item.Margin = new Padding(column == 8 || column == 10 || column == 12 ? Padding.Left : 1, 1, 1, 1);
                    e.Item.Anchor = AnchorStyles.None;
                    return;
                }
    }

    private sealed class AnimatedButton : ToolStripButton
    {
        private bool active;
        private float start;
        private long changed;
        public float Amount { get; private set; }

        public AnimatedButton(string label, Image image) : base(label, image) { }

        public bool UpdateHover(long now)
        {
            float t = System.Math.Min(1f, (now - changed) / (Stopwatch.Frequency * 0.1f));
            float end = active ? 1 : 0;
            Amount = end + (start - end) * (1 - t) * (1 - t);
            return t >= 1;
        }

        public float HoverAmount()
        {
            var bar = (SelectionToolbar)Owner;
            bool selected = Enabled && Selected;
            if (!bar.animate)
                return selected ? 1 : 0;
            if (active != selected)
            {
                active = selected;
                start = Amount;
                changed = Stopwatch.GetTimestamp();
                if (!bar.moving.Contains(this))
                    bar.moving.Add(this);
                bar.timer.Start();
            }
            return Amount;
        }
    }

    public ToolStripButton AddIcon(EditorIcon icon, string name, string label, string hint = null)
    {
        Image image = DrawIcon(icon, iconSize);
        images.Add(image);
        var button = new AnimatedButton(label, image)
        {
            Name = name,
            AccessibleName = label,
            AutoToolTip = false,
            ToolTipText = hint ?? label,
            DisplayStyle = ToolStripItemDisplayStyle.Image,
            ImageScaling = ToolStripItemImageScaling.None,
            AutoSize = false,
            Size = new Size(buttonSize, buttonSize),
            Margin = new Padding(1, 0, 1, 0)
        };
        Items.Add(button);
        return button;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            timer.Dispose();
        base.Dispose(disposing);
        if (disposing)
        {
            foreach (Image image in images)
                image.Dispose();
            images.Clear();
        }
    }

    private static int Scale(int value, int dpi)
    {
        return (value * dpi + 48) / 96;
    }

    private static Image DrawIcon(EditorIcon icon, int size)
    {
        var bitmap = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
        using (Graphics graphics = Graphics.FromImage(bitmap))
        using (var pen = new Pen(icon == EditorIcon.Copy ? Color.White : Prefs.Foreground, 1.8f))
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.ScaleTransform(size / 24f, size / 24f);
            pen.StartCap = LineCap.Round;
            pen.EndCap = LineCap.Round;
            pen.LineJoin = LineJoin.Round;

            switch (icon)
            {
                case EditorIcon.Oval:
                    graphics.DrawEllipse(pen, 3, 5, 18, 14);
                    break;
                case EditorIcon.Number:
                    graphics.DrawEllipse(pen, 3, 3, 18, 18);
                    graphics.DrawLines(pen, new[] { new Point(10, 10), new Point(12, 8), new Point(12, 16) });
                    break;
                case EditorIcon.Marker:
                    graphics.DrawLine(pen, 3, 20, 20, 20);
                    graphics.DrawPolygon(pen, new[] { new Point(5, 13), new Point(15, 3), new Point(20, 8), new Point(10, 17), new Point(5, 17) });
                    break;
                case EditorIcon.Picker:
                    graphics.DrawLine(pen, 12, 5, 19, 12);
                    graphics.DrawLine(pen, 16, 8, 20, 4);
                    graphics.DrawPolygon(pen, new[] { new Point(14, 7), new Point(5, 16), new Point(4, 20), new Point(8, 19), new Point(17, 10) });
                    break;
                case EditorIcon.Blur:
                    for (int i = 0; i < 4; i++)
                    {
                        using (var shade = new Pen(Color.FromArgb(255 - i * 55, pen.Color), 2))
                            graphics.DrawLine(shade, 5, 6 + i * 4, 19, 6 + i * 4);
                    }
                    break;
                case EditorIcon.Pixelate:
                    using (var cell = new SolidBrush(pen.Color))
                        for (int i = 0; i < 9; i++)
                            if (i % 2 == 0) graphics.FillRectangle(cell, 4 + i % 3 * 6, 4 + i / 3 * 6, 5, 5);
                    break;
                case EditorIcon.Move:
                    graphics.DrawLine(pen, 4, 12, 20, 12);
                    graphics.DrawLine(pen, 12, 4, 12, 20);
                    graphics.DrawLines(pen, new[] { new Point(7, 9), new Point(4, 12), new Point(7, 15) });
                    graphics.DrawLines(pen, new[] { new Point(17, 9), new Point(20, 12), new Point(17, 15) });
                    graphics.DrawLines(pen, new[] { new Point(9, 7), new Point(12, 4), new Point(15, 7) });
                    graphics.DrawLines(pen, new[] { new Point(9, 17), new Point(12, 20), new Point(15, 17) });
                    break;
                case EditorIcon.Pen:
                    graphics.DrawPolygon(pen, new[]
                    {
                        new PointF(4.5f, 19.5f), new PointF(5.5f, 14.5f),
                        new PointF(16.4f, 3.6f), new PointF(20.4f, 7.6f),
                        new PointF(9.5f, 18.5f)
                    });
                    graphics.DrawLine(pen, 13.8f, 6.2f, 17.8f, 10.2f);
                    break;
                case EditorIcon.Arrow:
                    graphics.DrawLine(pen, 4.5f, 19.5f, 19.5f, 4.5f);
                    graphics.DrawLines(pen, new[]
                    {
                        new PointF(12, 4.5f), new PointF(19.5f, 4.5f), new PointF(19.5f, 12)
                    });
                    break;
                case EditorIcon.Rectangle:
                    using (GraphicsPath path = Rounded(new RectangleF(4, 5.5f, 16, 13), 1.6f))
                        graphics.DrawPath(pen, path);
                    break;
                case EditorIcon.Text:
                    graphics.DrawLine(pen, 5, 5, 19, 5);
                    graphics.DrawLine(pen, 12, 5, 12, 19);
                    graphics.DrawLine(pen, 8, 19, 16, 19);
                    break;
                case EditorIcon.Cover:
                    using (GraphicsPath path = Rounded(new RectangleF(4, 5.5f, 16, 13), 1.6f))
                    using (var fill = new SolidBrush(pen.Color))
                        graphics.FillPath(fill, path);
                    break;
                case EditorIcon.Save:
                    graphics.DrawLine(pen, 12, 3.5f, 12, 14);
                    graphics.DrawLines(pen, new[] { new Point(8, 10), new Point(12, 14), new Point(16, 10) });
                    graphics.DrawLines(pen, new[] { new Point(4, 15), new Point(4, 20), new Point(20, 20), new Point(20, 15) });
                    break;
                case EditorIcon.Redo:
                case EditorIcon.Undo:
                    if (icon == EditorIcon.Redo)
                    {
                        graphics.TranslateTransform(24, 0);
                        graphics.ScaleTransform(-1, 1);
                    }
                    graphics.DrawLines(pen, new[]
                    {
                        new PointF(9, 4.5f), new PointF(4.5f, 9), new PointF(9, 13.5f)
                    });
                    using (var path = new GraphicsPath())
                    {
                        path.AddLine(5, 9, 13.2f, 9);
                        path.AddBezier(13.2f, 9, 22, 9, 22, 19, 13.2f, 19);
                        graphics.DrawPath(pen, path);
                    }
                    break;
                case EditorIcon.Copy:
                    using (GraphicsPath path = Rounded(new RectangleF(8, 8, 11.5f, 12), 1.6f))
                        graphics.DrawPath(pen, path);
                    graphics.DrawLines(pen, new[]
                    {
                        new PointF(4.5f, 15.5f), new PointF(4.5f, 4.5f), new PointF(15, 4.5f)
                    });
                    break;
                case EditorIcon.Close:
                    graphics.DrawLine(pen, 6.5f, 6.5f, 17.5f, 17.5f);
                    graphics.DrawLine(pen, 17.5f, 6.5f, 6.5f, 17.5f);
                    break;
            }
        }
        return bitmap;
    }

    private static GraphicsPath Rounded(RectangleF rectangle, float radius)
    {
        float diameter = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(rectangle.Left, rectangle.Top, diameter, diameter, 180, 90);
        path.AddArc(rectangle.Right - diameter, rectangle.Top, diameter, diameter, 270, 90);
        path.AddArc(rectangle.Right - diameter, rectangle.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(rectangle.Left, rectangle.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    private sealed class ToolbarRenderer : ToolStripRenderer
    {
        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            using (var brush = new SolidBrush(Prefs.Surface))
                e.Graphics.FillRectangle(brush, e.AffectedBounds);
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            var bar = e.ToolStrip as SelectionToolbar;
            if (bar == null)
            {
                base.OnRenderToolStripBorder(e);
                return;
            }
            Point[] edge = bar.outline;
            if (edge == null) return;
            using (var border = new Pen(Prefs.Dark ? Color.DimGray : Color.FromArgb(181, 197, 218), 2))
                e.Graphics.DrawPolygon(border, edge);
        }

        protected override void OnRenderButtonBackground(ToolStripItemRenderEventArgs e)
        {
            var button = e.Item as AnimatedButton;
            if (button == null)
            {
                base.OnRenderButtonBackground(e);
                return;
            }
            float hover = button.HoverAmount();
            Color fill;
            if (button.Name == "copy")
            {
                float depth = button.Pressed ? 1.5f : hover;
                fill = ControlPaint.Dark(Prefs.Accent, depth * 0.22f);
            }
            else if (button.Checked || button.Pressed)
                fill = Prefs.Dark ? Color.FromArgb(45, 70, 105) : Color.FromArgb(199, 222, 251);
            else if (hover > 0)
                fill = Color.FromArgb((int)(42 * hover), Prefs.Accent);
            else
                return;

            var rectangle = new RectangleF(0.5f, 0.5f, button.Width - 1, button.Height - 1);
            SmoothingMode previous = e.Graphics.SmoothingMode;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath path = Rounded(rectangle, button.Height / 5f))
            using (var brush = new SolidBrush(fill))
                e.Graphics.FillPath(brush, path);
            if (button.Checked)
            {
                using (var accent = new Pen(Prefs.Accent, button.Height / 14f))
                {
                    accent.StartCap = accent.EndCap = LineCap.Round;
                    e.Graphics.DrawLine(accent, button.Width * 0.34f, button.Height * 0.91f,
                        button.Width * 0.66f, button.Height * 0.91f);
                }
            }
            e.Graphics.SmoothingMode = previous;
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            if (e.Item.Name != "color")
            {
                base.OnRenderItemText(e);
                return;
            }
            float diameter = e.Item.Height * 0.53f;
            var swatch = new RectangleF((e.Item.Width - diameter) / 2, (e.Item.Height - diameter) / 2,
                diameter, diameter);
            var state = e.Graphics.Save();
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var fill = new SolidBrush(e.Item.ForeColor))
            using (var outline = new Pen(e.Item.Selected ? Prefs.Accent : Color.FromArgb(100, Prefs.Foreground),
                e.Item.Selected ? 2 : 1))
            {
                e.Graphics.FillEllipse(fill, swatch);
                e.Graphics.DrawEllipse(outline, swatch);
            }
            e.Graphics.Restore(state);
        }
    }
}
