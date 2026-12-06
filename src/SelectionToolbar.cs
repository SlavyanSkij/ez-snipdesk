using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows.Forms;

internal enum EditorIcon
{
    Pen,
    Arrow,
    Rectangle,
    Undo,
    Copy,
    Close
}

internal sealed class SelectionToolbar : ToolStrip
{
    private readonly List<Image> images = new List<Image>();
    private readonly int buttonSize;
    private readonly int iconSize;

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
        Renderer = new ToolbarRenderer();
    }

    public ToolStripButton AddIcon(EditorIcon icon, string name, string label, string hint = null)
    {
        Image image = DrawIcon(icon, iconSize);
        images.Add(image);
        var button = new ToolStripButton(label, image)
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
        using (var pen = new Pen(icon == EditorIcon.Copy ? Color.White : Color.FromArgb(34, 57, 84), 1.8f))
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.ScaleTransform(size / 24f, size / 24f);
            pen.StartCap = LineCap.Round;
            pen.EndCap = LineCap.Round;
            pen.LineJoin = LineJoin.Round;

            switch (icon)
            {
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
                case EditorIcon.Undo:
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
            using (var brush = new SolidBrush(Color.FromArgb(250, 252, 255)))
                e.Graphics.FillRectangle(brush, e.AffectedBounds);
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            using (var border = new Pen(Color.FromArgb(181, 197, 218)))
                e.Graphics.DrawRectangle(border, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
        }

        protected override void OnRenderButtonBackground(ToolStripItemRenderEventArgs e)
        {
            var button = (ToolStripButton)e.Item;
            Color fill;
            if (button.Name == "copy")
                fill = button.Selected || button.Pressed ? Color.FromArgb(20, 72, 152) : Color.FromArgb(30, 94, 185);
            else if (button.Checked || button.Pressed)
                fill = Color.FromArgb(199, 222, 251);
            else if (button.Selected && button.Enabled)
                fill = Color.FromArgb(229, 239, 251);
            else
                return;

            var rectangle = new RectangleF(0.5f, 0.5f, button.Width - 1, button.Height - 1);
            SmoothingMode previous = e.Graphics.SmoothingMode;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath path = Rounded(rectangle, button.Height / 5f))
            using (var brush = new SolidBrush(fill))
                e.Graphics.FillPath(brush, path);
            e.Graphics.SmoothingMode = previous;
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            using (var border = new Pen(Color.FromArgb(205, 217, 232)))
                e.Graphics.DrawLine(border, e.Item.Width / 2, 6, e.Item.Width / 2, e.Item.Height - 6);
        }
    }
}
