using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

public sealed class CaptureFrame : IDisposable
{
    private CaptureFrame(Rectangle bounds, Bitmap image)
    {
        Bounds = bounds;
        Image = image;
    }

    public Rectangle Bounds { get; private set; }
    public Bitmap Image { get; private set; }

    public static CaptureFrame Grab(Rectangle[] displays)
    {
        Rectangle bounds = displays.Aggregate(Rectangle.Union);
        var image = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format24bppRgb);
        try
        {
            using (Graphics graphics = Graphics.FromImage(image))
            {
                graphics.Clear(Color.Black);
                IntPtr desktop = GetDC(IntPtr.Zero);
                if (desktop == IntPtr.Zero)
                    throw new Win32Exception();

                try
                {
                    IntPtr destination = graphics.GetHdc();
                    try
                    {
                        const uint sourceCopyWithLayeredWindows = 0x40CC0020;
                        foreach (Rectangle display in displays)
                        {
                            if (!BitBlt(destination, display.X - bounds.X, display.Y - bounds.Y,
                                display.Width, display.Height, desktop, display.X, display.Y,
                                sourceCopyWithLayeredWindows))
                                throw new Win32Exception();
                        }
                    }
                    finally
                    {
                        graphics.ReleaseHdc(destination);
                    }
                }
                finally
                {
                    ReleaseDC(IntPtr.Zero, desktop);
                }
            }

            return new CaptureFrame(bounds, image);
        }
        catch
        {
            image.Dispose();
            throw;
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetDC(IntPtr window);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr window, IntPtr context);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool BitBlt(IntPtr target, int x, int y, int width, int height,
        IntPtr source, int sourceX, int sourceY, uint operation);

    public Bitmap Crop(Rectangle selection)
    {
        return Image.Clone(selection, Image.PixelFormat);
    }

    public void Dispose()
    {
        Image.Dispose();
    }
}

internal sealed class SelectionOverlay : Form
{
    private readonly CaptureFrame frame;
    private const int BorderWidth = 2;
    private const string Hint = "Выдели область мышью   •   Esc — отмена";
    private readonly Bitmap dimmedImage;
    private readonly Rectangle hintBounds;
    private Point anchor;
    private Rectangle selection;
    private Rectangle pendingSelectionPaint;
    private readonly bool editAfterSelection;
    private bool dragging;
    private SelectionEditor editor;
    private ToolStripButton undoButton;

    public Rectangle Selection { get { return selection; } }

    public SelectionOverlay(CaptureFrame frame, Rectangle hintDisplay, bool editAfterSelection)
    {
        this.frame = frame;
        this.editAfterSelection = editAfterSelection;
        dimmedImage = new Bitmap(frame.Image.Width, frame.Image.Height, PixelFormat.Format32bppPArgb);
        using (Graphics graphics = Graphics.FromImage(dimmedImage))
        using (var shade = new SolidBrush(Color.FromArgb(120, 10, 15, 25)))
        {
            graphics.DrawImageUnscaled(frame.Image, Point.Empty);
            graphics.FillRectangle(shade, 0, 0, dimmedImage.Width, dimmedImage.Height);
        }

        using (var font = new Font("Segoe UI", 13, FontStyle.Regular, GraphicsUnit.Pixel))
        {
            Size textSize = TextRenderer.MeasureText(Hint, font);
            hintBounds = new Rectangle(
                hintDisplay.Left - frame.Bounds.Left + (hintDisplay.Width - textSize.Width) / 2 - 14,
                hintDisplay.Top - frame.Bounds.Top + 20,
                textSize.Width + 28, textSize.Height + 16);
        }
        Text = Brand.Name + " — Выделение области";
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        Bounds = frame.Bounds;
        ShowInTaskbar = false;
        TopMost = true;
        Cursor = Cursors.Cross;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                 ControlStyles.OptimizedDoubleBuffer, true);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        Bounds = frame.Bounds;
        Activate();
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (e.ClipRectangle.Contains(pendingSelectionPaint))
            pendingSelectionPaint = Rectangle.Empty;

        Graphics graphics = e.Graphics;
        Rectangle dirty = Rectangle.Intersect(e.ClipRectangle, new Rectangle(Point.Empty, dimmedImage.Size));
        if (dirty.Width <= 0 || dirty.Height <= 0)
            return;

        graphics.CompositingMode = CompositingMode.SourceCopy;
        graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
        graphics.PixelOffsetMode = PixelOffsetMode.Half;
        graphics.DrawImage(dimmedImage, dirty, dirty, GraphicsUnit.Pixel);
        Rectangle visibleSelection = Rectangle.Intersect(dirty, selection);
        if (visibleSelection.Width > 0 && visibleSelection.Height > 0)
        {
            Rectangle interior = Interior(selection);
            PaintOutline(graphics, visibleSelection, interior);
            Rectangle visibleInterior = Rectangle.Intersect(dirty, interior);
            if (visibleInterior.Width > 0 && visibleInterior.Height > 0)
            {
                if (editor == null)
                    graphics.DrawImage(frame.Image, visibleInterior, visibleInterior, GraphicsUnit.Pixel);
                else
                    editor.Paint(graphics, visibleInterior);
            }
        }

        graphics.CompositingMode = CompositingMode.SourceOver;
        if (editor == null && !dragging && hintBounds.IntersectsWith(dirty))
        {
            using (var font = new Font("Segoe UI", 13, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var background = new SolidBrush(Color.FromArgb(237, 25, 33, 48)))
            {
                graphics.FillRectangle(background, hintBounds);
                TextRenderer.DrawText(graphics, Hint, font, hintBounds, Color.White,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (editor != null)
                editor.Dispose();
            if (dimmedImage != null)
                dimmedImage.Dispose();
        }
        base.Dispose(disposing);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Right)
        {
            DialogResult = DialogResult.Cancel;
            return;
        }

        if (e.Button != MouseButtons.Left)
            return;

        if (editor != null)
        {
            if (selection.Contains(e.Location))
            {
                Invalidate(editor.Begin(e.Location));
                Capture = true;
            }
            return;
        }

        anchor = e.Location;
        dragging = true;
        Capture = true;
        QueueSelectionPaint(hintBounds);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (editor != null && editor.Drawing)
            Invalidate(editor.Move(e.Location));
        else if (dragging)
            UpdateSelection(e.Location);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left)
            return;

        if (editor != null)
        {
            if (editor.Drawing)
            {
                Invalidate(editor.Finish(e.Location));
                undoButton.Enabled = editor.CanUndo;
                Capture = false;
            }
            return;
        }

        if (!dragging)
            return;

        UpdateSelection(e.Location);
        dragging = false;
        Capture = false;
        if (selection.Width <= 1 || selection.Height <= 1)
            DialogResult = DialogResult.Cancel;
        else if (editAfterSelection)
            StartEditor(e.Location);
        else
            DialogResult = DialogResult.OK;
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (!Capture && editor != null && editor.Drawing)
            Invalidate(editor.CancelStroke());
    }

    protected override bool ProcessCmdKey(ref Message message, Keys keys)
    {
        if (keys == Keys.Escape)
        {
            DialogResult = DialogResult.Cancel;
            return true;
        }

        if (editor != null)
        {
            if (keys == Keys.Enter || keys == (Keys.Control | Keys.C))
            {
                AcceptEditedSelection();
                return true;
            }

            if (keys == (Keys.Control | Keys.Z))
            {
                UndoAnnotation();
                return true;
            }
        }

        return base.ProcessCmdKey(ref message, keys);
    }

    public Bitmap CreateResult()
    {
        return editor == null ? frame.Crop(selection) : editor.CreateResult();
    }

    private void StartEditor(Point release)
    {
        editor = new SelectionEditor(frame, selection);
        var bar = new SelectionToolbar(DeviceDpi);
        var pen = bar.AddIcon(EditorIcon.Pen, "pen", "Карандаш");
        pen.Checked = true;
        var arrow = bar.AddIcon(EditorIcon.Arrow, "arrow", "Стрелка");
        var rectangle = bar.AddIcon(EditorIcon.Rectangle, "rectangle", "Прямоугольник");
        var tools = new[] { pen, arrow, rectangle };
        for (int index = 0; index < tools.Length; index++)
        {
            var button = tools[index];
            var tool = (AnnotationTool)index;
            button.Click += delegate
            {
                editor.Tool = tool;
                foreach (ToolStripButton item in tools)
                    item.Checked = item == button;
            };
        }

        bar.Items.Add(new ToolStripSeparator());
        undoButton = bar.AddIcon(EditorIcon.Undo, "undo", "Отменить штрих", "Отменить штрих (Ctrl+Z)");
        undoButton.Enabled = false;
        undoButton.Click += delegate { UndoAnnotation(); };
        bar.Items.Add(new ToolStripSeparator());
        var copy = bar.AddIcon(EditorIcon.Copy, "copy", "Копировать", "Копировать в буфер (Enter или Ctrl+C)");
        copy.Click += delegate { AcceptEditedSelection(); };
        var cancel = bar.AddIcon(EditorIcon.Close, "close", "Закрыть", "Закрыть (Esc)");
        cancel.Click += delegate { DialogResult = DialogResult.Cancel; };

        Rectangle screen = Screen.FromPoint(new Point(frame.Bounds.X + release.X, frame.Bounds.Y + release.Y)).Bounds;
        screen.Offset(-frame.Bounds.X, -frame.Bounds.Y);
        screen = Rectangle.Intersect(screen, ClientRectangle);
        Size size = bar.GetPreferredSize(Size.Empty);
        bar.Size = new Size(Math.Min(size.Width, screen.Width), size.Height);
        int x = Math.Max(screen.Left, Math.Min(selection.Right - bar.Width, screen.Right - bar.Width));
        int y = selection.Bottom + 8;
        if (y + bar.Height > screen.Bottom)
            y = selection.Top - bar.Height - 8;
        y = Math.Max(screen.Top, Math.Min(y, screen.Bottom - bar.Height));
        bar.Location = new Point(x, y);
        Controls.Add(bar);
        QueueSelectionPaint(hintBounds);
    }

    private void UndoAnnotation()
    {
        if (!editor.CanUndo || editor.Drawing)
            return;

        Invalidate(editor.Undo());
        undoButton.Enabled = editor.CanUndo;
    }

    private void AcceptEditedSelection()
    {
        if (!editor.Drawing)
            DialogResult = DialogResult.OK;
    }

    private void UpdateSelection(Point end)
    {
        Rectangle next = Rectangle.Intersect(ClientRectangle, Rectangle.FromLTRB(
            Math.Min(anchor.X, end.X), Math.Min(anchor.Y, end.Y),
            Math.Max(anchor.X, end.X), Math.Max(anchor.Y, end.Y)));
        if (next == selection)
            return;

        Rectangle dirty = SelectionDamage(selection, next);
        selection = next;
        QueueSelectionPaint(dirty);
    }

    private void QueueSelectionPaint(Rectangle dirty)
    {
        dirty = Rectangle.Intersect(ClientRectangle, dirty);
        if (dirty.Width <= 0 || dirty.Height <= 0)
            return;

        // Keep queued drag damage in one rectangle so the buffered paint redraws the old edges.
        pendingSelectionPaint = pendingSelectionPaint.IsEmpty
            ? dirty
            : Rectangle.Union(pendingSelectionPaint, dirty);
        Invalidate(pendingSelectionPaint);
    }

    private static Rectangle SelectionDamage(Rectangle before, Rectangle after)
    {
        if (before.Width <= 0 || before.Height <= 0)
            return after;
        if (after.Width <= 0 || after.Height <= 0)
            return before;

        if (before.Top == after.Top && before.Bottom == after.Bottom)
        {
            if (before.Left == after.Left)
                return Rectangle.FromLTRB(
                    Math.Min(before.Right, after.Right) - BorderWidth, before.Top,
                    Math.Max(before.Right, after.Right), before.Bottom);
            if (before.Right == after.Right)
                return Rectangle.FromLTRB(
                    Math.Min(before.Left, after.Left), before.Top,
                    Math.Max(before.Left, after.Left) + BorderWidth, before.Bottom);
        }

        if (before.Left == after.Left && before.Right == after.Right)
        {
            if (before.Top == after.Top)
                return Rectangle.FromLTRB(
                    before.Left, Math.Min(before.Bottom, after.Bottom) - BorderWidth,
                    before.Right, Math.Max(before.Bottom, after.Bottom));
            if (before.Bottom == after.Bottom)
                return Rectangle.FromLTRB(
                    before.Left, Math.Min(before.Top, after.Top),
                    before.Right, Math.Max(before.Top, after.Top) + BorderWidth);
        }

        return Rectangle.Union(before, after);
    }

    private void PaintOutline(Graphics graphics, Rectangle dirty, Rectangle interior)
    {
        using (var border = new SolidBrush(Color.FromArgb(90, 196, 255)))
        {
            if (interior.IsEmpty)
            {
                graphics.FillRectangle(border, dirty);
                return;
            }

            graphics.FillRectangles(border, new[]
            {
                Rectangle.Intersect(dirty, Rectangle.FromLTRB(selection.Left, selection.Top, selection.Right, interior.Top)),
                Rectangle.Intersect(dirty, Rectangle.FromLTRB(selection.Left, interior.Top, interior.Left, interior.Bottom)),
                Rectangle.Intersect(dirty, Rectangle.FromLTRB(interior.Right, interior.Top, selection.Right, interior.Bottom)),
                Rectangle.Intersect(dirty, Rectangle.FromLTRB(selection.Left, interior.Bottom, selection.Right, selection.Bottom))
            });
        }
    }

    private static Rectangle Interior(Rectangle rectangle)
    {
        return rectangle.Width > 2 * BorderWidth && rectangle.Height > 2 * BorderWidth
            ? Rectangle.Inflate(rectangle, -BorderWidth, -BorderWidth)
            : Rectangle.Empty;
    }
}
