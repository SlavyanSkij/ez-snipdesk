using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Collections.Generic;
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
    internal Rectangle OriginalArea { get; private set; }

    internal static CaptureFrame FromImage(Bitmap owned)
    {
        using (owned)
        {
            Rectangle screen = Screen.FromPoint(Cursor.Position).Bounds;
            Rectangle desktop = owned.Height > screen.Height ? screen : SystemInformation.VirtualScreen;
            desktop.Width = Math.Max(desktop.Width, owned.Width);
            desktop.Height = Math.Max(desktop.Height, owned.Height);
            Point center = new Point(screen.Left - desktop.Left + screen.Width / 2,
                screen.Top - desktop.Top + screen.Height / 2);
            Rectangle area = SelectionGeometry.FixedArea(center, new Rectangle(Point.Empty, desktop.Size), owned.Size);
            if (area.IsEmpty)
                throw new ArgumentException("Изображение слишком маленькое.");
            var image = new Bitmap(desktop.Width, desktop.Height, PixelFormat.Format32bppPArgb);
            try
            {
                using (Graphics graphics = Graphics.FromImage(image))
                {
                    graphics.Clear(Prefs.Background);
                    graphics.CompositingMode = CompositingMode.SourceCopy;
                    graphics.DrawImageUnscaled(owned, area.Location);
                }
                return new CaptureFrame(desktop, image) { OriginalArea = area };
            }
            catch
            {
                image.Dispose();
                throw;
            }
        }
    }

    public static CaptureFrame Grab(Rectangle[] displays)
    {
        return Grab(displays, displays.Aggregate(Rectangle.Union));
    }

    public static CaptureFrame Grab(Rectangle[] displays, Rectangle bounds)
    {
        return Grab(displays, bounds, Prefs.IncludeCursor);
    }

    internal static CaptureFrame Grab(Rectangle[] displays, Rectangle bounds, bool cursor)
    {
        var image = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format24bppRgb);
        try
        {
            using (Graphics graphics = Graphics.FromImage(image))
            {
                if (!displays.Any(d => d.Contains(bounds))) graphics.Clear(Color.Black);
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
                            Rectangle part = Rectangle.Intersect(display, bounds);
                            if (part.Width <= 0 || part.Height <= 0)
                                continue;
                            if (!BitBlt(destination, part.X - bounds.X, part.Y - bounds.Y,
                                part.Width, part.Height, desktop, part.X, part.Y,
                                sourceCopyWithLayeredWindows))
                                throw new Win32Exception();
                        }
                        if (cursor)
                            DrawCursor(destination, bounds);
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

    [StructLayout(LayoutKind.Sequential)]
    private struct CursorInfo
    {
        public int Size, Flags;
        public IntPtr Handle;
        public Point Position;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconInfo
    {
        public int IsIcon, HotX, HotY;
        public IntPtr Mask, Color;
    }

    private static void DrawCursor(IntPtr dc, Rectangle bounds)
    {
        var cursor = new CursorInfo { Size = Marshal.SizeOf(typeof(CursorInfo)) };
        IconInfo icon;
        if (!GetCursorInfo(ref cursor) || cursor.Flags != 1 || !GetIconInfo(cursor.Handle, out icon))
            return;
        try
        {
            DrawIconEx(dc, cursor.Position.X - bounds.Left - icon.HotX,
                cursor.Position.Y - bounds.Top - icon.HotY, cursor.Handle, 0, 0, 0, IntPtr.Zero, 3);
        }
        finally
        {
            if (icon.Mask != IntPtr.Zero) DeleteObject(icon.Mask);
            if (icon.Color != IntPtr.Zero) DeleteObject(icon.Color);
        }
    }

    [DllImport("user32.dll")] private static extern bool GetCursorInfo(ref CursorInfo info);
    [DllImport("user32.dll")] private static extern bool GetIconInfo(IntPtr cursor, out IconInfo info);
    [DllImport("user32.dll")] private static extern bool DrawIconEx(IntPtr dc, int x, int y, IntPtr icon,
        int width, int height, int step, IntPtr brush, int flags);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr bitmap);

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

    internal Bitmap TakeImage()
    {
        Bitmap result = Image;
        Image = null;
        return result;
    }

    public void Dispose()
    {
        if (Image != null) Image.Dispose();
    }
}

internal sealed partial class SelectionOverlay : Form
{
    private readonly CaptureFrame frame;
    private const int BorderWidth = 2;
    private readonly string areaHint;
    private Rectangle loupe;
    private Point focusPixel;
    private Rectangle SelectionLimit { get { return frame.OriginalArea.IsEmpty ? ClientRectangle : frame.OriginalArea; } }
    private const string WindowHint = "Щёлкни по окну   •   Пробел — область   •   Esc — отмена";
    private readonly Bitmap dimmedImage;
    private readonly Rectangle hintBounds;
    private readonly global::WindowTarget.Target[] windowTargets;
    internal global::WindowTarget.Target ChosenWindow { get; private set; }
    internal bool IsolateWindow;
    private Point anchor;
    private Rectangle selection;
    private Rectangle pendingSelectionPaint;
    private readonly bool editAfterSelection;
    private bool dragging;
    private bool reselecting;
    private bool windowMode;
    private bool moveTool = true;
    private bool editorDialogOpen;
    private FrameGrip activeGrip;
    private Rectangle dragStart;
    private SelectionEditor editor;
    private SelectionToolbar bar;
    private ToolStripButton undoButton;

    public Rectangle Selection { get { return selection; } }

    public SelectionOverlay(CaptureFrame frame, Rectangle hintDisplay, bool editAfterSelection)
    {
        this.frame = frame;
        this.editAfterSelection = editAfterSelection;
        windowTargets = frame.OriginalArea.IsEmpty ? global::WindowTarget.Candidates() : new global::WindowTarget.Target[0];
        areaHint = "Выдели область мышью   •   Пробел — окно   •   Esc — отмена";
        dimmedImage = new Bitmap(frame.Image.Width, frame.Image.Height, PixelFormat.Format32bppPArgb);
        using (Graphics graphics = Graphics.FromImage(dimmedImage))
        using (var shade = new SolidBrush(Color.FromArgb(120, 10, 15, 25)))
        {
            graphics.DrawImageUnscaled(frame.Image, Point.Empty);
            graphics.FillRectangle(shade, 0, 0, dimmedImage.Width, dimmedImage.Height);
        }

        using (var font = new Font("Segoe UI", 13, FontStyle.Regular, GraphicsUnit.Pixel))
        {
            Size textSize = TextRenderer.MeasureText(areaHint, font);
            textSize.Width = Math.Max(textSize.Width, TextRenderer.MeasureText(WindowHint, font).Width);
            if (Prefs.Hints)
                hintBounds = new Rectangle(
                hintDisplay.Left - frame.Bounds.Left + (hintDisplay.Width - textSize.Width) / 2 - 14,
                hintDisplay.Top - frame.Bounds.Top + 20,
                textSize.Width + 28, textSize.Height + 16);
        }
        Text = Brand.Name + " — Выделение области";
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        if (!frame.OriginalArea.IsEmpty) MaximumSize = frame.Bounds.Size;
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
        if (editor == null)
            UpdatePointer(PointToClient(Cursor.Position));
    }

    internal EditSource CaptureLayers() { return editor == null || !Prefs.History ? null : editor.Snapshot(); }

    internal void EditWholeImage(byte[] layers = null)
    {
        if (frame.OriginalArea.IsEmpty)
            throw new InvalidOperationException("Для редактора требуется готовый снимок.");
        ChangeSelection(frame.OriginalArea);
        StartEditor(selection.Location);
        editor.Restore(layers);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (frame.OriginalArea.IsEmpty || editor == null || editor.Drawing || sizingText ||
            inlineText != null || activeGrip != FrameGrip.None) { base.OnMouseWheel(e); return; }
        Rectangle screen = Screen.FromPoint(frame.Bounds.Location).Bounds;
        if (frame.Bounds.Height <= screen.Height) return;
        int y = Math.Max(screen.Bottom - Height, Math.Min(screen.Top, Top + e.Delta * 2));
        if (Top == y) return;
        Top = y;
        PositionToolbar(PointToClient(Cursor.Position));
        Invalidate();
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
        Rectangle visibleSelection = Rectangle.Intersect(dirty, selection);
        if (visibleSelection.Width > 0 && visibleSelection.Height > 0)
        {
            // The border and the opaque capture cover every pixel inside the selection.
            PaintShade(graphics, dirty.Left, dirty.Top, dirty.Right, visibleSelection.Top);
            PaintShade(graphics, dirty.Left, visibleSelection.Bottom, dirty.Right, dirty.Bottom);
            PaintShade(graphics, dirty.Left, visibleSelection.Top, visibleSelection.Left, visibleSelection.Bottom);
            PaintShade(graphics, visibleSelection.Right, visibleSelection.Top, dirty.Right, visibleSelection.Bottom);
            Rectangle interior = Interior(selection);
            PaintOutline(graphics, visibleSelection, interior);
            Rectangle visibleInterior = Rectangle.Intersect(dirty, interior);
            if (visibleInterior.Width > 0 && visibleInterior.Height > 0)
            {
                if (editor == null)
                    CopyPixels(graphics, frame.Image, visibleInterior);
                else
                    editor.Paint(graphics, visibleInterior);
            }
        }

        else
            CopyPixels(graphics, dimmedImage, dirty);

        graphics.CompositingMode = CompositingMode.SourceOver;
        if (editor == null && !dragging && hintBounds.IntersectsWith(dirty))
        {
            using (var font = new Font("Segoe UI", 13, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var background = new SolidBrush(Color.FromArgb(237, 25, 33, 48)))
            {
                graphics.FillRectangle(background, hintBounds);
                TextRenderer.DrawText(graphics, windowMode ? WindowHint : areaHint, font, hintBounds, Color.White,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
        }

        Rectangle label = SizeLabel(selection);
        if (label.IntersectsWith(dirty))
        {
            graphics.FillRectangle(Brushes.MidnightBlue, label);
            using (var font = new Font("Segoe UI", 13, FontStyle.Regular, GraphicsUnit.Pixel))
                TextRenderer.DrawText(graphics, string.Format("{0} × {1} px", selection.Width, selection.Height),
                    font, label, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
        if ((sizingText || inlineText != null) && textBounds.Width > 0 && textBounds.Height > 0)
        {
            graphics.PixelOffsetMode = PixelOffsetMode.None;
            Rectangle border = inlineText == null ? textBounds : Rectangle.Inflate(textBounds, 1, 1);
            graphics.DrawRectangle(Pens.DeepSkyBlue, border.X, border.Y, border.Width - 1, border.Height - 1);
        }
        if (!loupe.IsEmpty && loupe.IntersectsWith(dirty))
            PaintLoupe(graphics);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            ClearFrames(previousFrames);
            ClearFrames(nextFrames);
            if (inputFont != null) inputFont.Dispose();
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

        if (inlineText != null)
        {
            EndText(true);
            return;
        }

        if (editor != null && !selection.Contains(e.Location))
        {
            if (!frame.OriginalArea.IsEmpty)
                return;
            ResetEditedSelection();
        }

        if (editor != null)
        {
            if (HandleCaption(e)) return;
            activeGrip = GripAt(e.Location);
            if (activeGrip != FrameGrip.None)
            {
                anchor = e.Location;
                dragStart = selection;
                Capture = true;
            }
            else if (!moveTool)
            {
                Invalidate(editor.Begin(e.Location));
                Capture = editor.Drawing;
            }
            return;
        }

        if (windowMode)
        {
            UpdateWindowTarget(e.Location);
            if (IsolateWindow && !selection.IsEmpty && ChosenWindow != null)
            {
                DialogResult = DialogResult.Retry;
                return;
            }
            FinishSelection(e.Location);
            return;
        }

        anchor = e.Location;
        dragging = true;
        Capture = true;
        UpdatePointer(e.Location);
        QueueSelectionPaint(hintBounds);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (editor != null)
        {
            if (sizingText)
                ResizeTextBox(e.Location);
            else if (activeGrip != FrameGrip.None)
                AdjustFrame(e.Location);
            else if (editor.Drawing)
                QueueSelectionPaint(editor.Move(e.Location));
            else
                UpdateFrameCursor(e.Location);
        }
        else
            UpdatePointer(e.Location);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left)
            return;

        if (editor != null)
        {
            if (sizingText)
            {
                ResizeTextBox(e.Location);
                sizingText = false;
                Capture = false;
                OpenText(textBounds, "", false);
                return;
            }
            if (activeGrip != FrameGrip.None)
            {
                AdjustFrame(e.Location);
                activeGrip = FrameGrip.None;
                Capture = false;
                editor.Reframe(selection);
                PositionToolbar(e.Location);
                QueueSelectionPaint(selection);
                UpdateFrameCursor(e.Location);
            }
            else if (editor.Drawing)
            {
                Invalidate(editor.Finish(e.Location));
                undoButton.Enabled = editor.CanUndo || previousFrames.Count > 0;
                Capture = false;
            }
            return;
        }

        if (!dragging)
            return;

        UpdateSelection(e.Location);
        dragging = false;
        Capture = false;
        FinishSelection(e.Location);
    }

    private void FinishSelection(Point location)
    {
        if (selection.Width <= 1 || selection.Height <= 1)
        {
            if (reselecting)
            {
                ChangeSelection(Rectangle.Empty);
                QueueSelectionPaint(hintBounds);
            }
            else if (!windowMode)
                DialogResult = DialogResult.Cancel;
        }
        else if (editAfterSelection)
        {
            QueueSelectionPaint(loupe);
            loupe = Rectangle.Empty;
            StartEditor(location);
        }
        else
            DialogResult = DialogResult.OK;
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (!Capture && sizingText) { sizingText = false; Invalidate(selection); }
        if (!Capture && editor != null && editor.Drawing)
            Invalidate(editor.CancelStroke());
        if (!Capture && activeGrip != FrameGrip.None)
        {
            activeGrip = FrameGrip.None;
            ChangeSelection(dragStart);
            PositionToolbar(anchor);
        }
        if (!Capture && dragging)
        {
            dragging = false;
            ChangeSelection(Rectangle.Empty);
            QueueSelectionPaint(hintBounds);
        }
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        e.Cancel = true;
        base.OnDpiChanged(e);
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == 0x007E && Visible) // WM_DISPLAYCHANGE
            DialogResult = DialogResult.Cancel;
        base.WndProc(ref message);
    }

    protected override bool ProcessCmdKey(ref Message message, Keys keys)
    {
        if (inlineText != null)
        {
            if (keys == Keys.Escape || keys == Keys.Enter)
            {
                EndText(keys == Keys.Enter);
                return true;
            }
            return base.ProcessCmdKey(ref message, keys);
        }
        if (editorDialogOpen || sizingText && keys != Keys.Escape)
            return base.ProcessCmdKey(ref message, keys);

        if (keys == Keys.Escape)
        {
            DialogResult = DialogResult.Cancel;
            return true;
        }

        if (editor == null && !dragging && (keys == (Keys.Control | Keys.Z) || keys == (Keys.Control | Keys.Y)))
        {
            if (keys == (Keys.Control | Keys.Z)) UndoAnnotation();
            else RedoAnnotation();
            return true;
        }

        if (editor != null)
        {
            if (!editor.Drawing && activeGrip == FrameGrip.None)
            {
                if (keys == (Keys.Control | Keys.Y))
                {
                    RedoAnnotation();
                    return true;
                }
                if (keys == Keys.Delete && editor.HasSelection)
                {
                    Invalidate(editor.DeleteSelected());
                    return true;
                }
            }
            if (moveTool && !editor.Drawing && activeGrip == FrameGrip.None &&
                (keys == Keys.Left || keys == Keys.Right || keys == Keys.Up || keys == Keys.Down))
            {
                var delta = new Point(keys == Keys.Left ? -1 : keys == Keys.Right ? 1 : 0,
                    keys == Keys.Up ? -1 : keys == Keys.Down ? 1 : 0);
                Rectangle next = SelectionGeometry.Adjust(selection, SelectionLimit, FrameGrip.Move, delta);
                if (next != selection)
                {
                    editor.Reframe(next);
                    ChangeSelection(next);
                    PositionToolbar(bar.Location);
                    UpdateFrameCursor(PointToClient(Cursor.Position));
                }
                return true;
            }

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
        else if (keys == Keys.Space)
        {
            if (!dragging && (message.LParam.ToInt64() & (1L << 30)) == 0)
            {
                windowMode = !windowMode;
                if (!windowMode)
                    ChangeSelection(Rectangle.Empty);
                UpdatePointer(PointToClient(Cursor.Position));
                QueueSelectionPaint(hintBounds);
            }
            return true;
        }

        return base.ProcessCmdKey(ref message, keys);
    }

    public Bitmap CreateResult()
    {
        return editor == null ? frame.Crop(selection) : editor.CreateResult();
    }

    private void StartEditor(Point release)
    {
        reselecting = false;
        if (editor == null)
        {
            ClearFrames(nextFrames);
            editor = new SelectionEditor(frame, selection);
        }
        editor.Committed = delegate { ClearFrames(nextFrames); };
        bar = new SelectionToolbar(DeviceDpi);
        var move = bar.AddIcon(EditorIcon.Move, "move", "Переместить рамку", "Перетащи рамку или объект. Стрелки сдвигают рамку на 1 пиксель");
        move.Checked = moveTool;
        var pen = bar.AddIcon(EditorIcon.Pen, "pen", "Карандаш");
        var arrow = bar.AddIcon(EditorIcon.Arrow, "arrow", "Стрелка");
        var rectangle = bar.AddIcon(EditorIcon.Rectangle, "rectangle", "Прямоугольник");
        var cover = bar.AddIcon(EditorIcon.Cover, "cover", "Непрозрачная плашка");
        var text = bar.AddIcon(EditorIcon.Text, "text", "Добавить текст");
        var oval = bar.AddIcon(EditorIcon.Oval, "oval", "Овал");
        var marker = bar.AddIcon(EditorIcon.Marker, "marker", "Маркер");
        var number = bar.AddIcon(EditorIcon.Number, "number", "Номер");
        var blur = bar.AddIcon(EditorIcon.Blur, "blur", "Размытие", "Размытие. Для секретных данных используй непрозрачную плашку");
        var pixelate = bar.AddIcon(EditorIcon.Pixelate, "pixelate", "Пикселизация", "Пикселизация. Для секретных данных используй непрозрачную плашку");
        var picker = bar.AddIcon(EditorIcon.Picker, "picker", "Взять цвет со снимка");
        text.ToolTipText = "Растяни область для текста. Перетащи подпись или дважды щёлкни для правки";
        var tools = new[] { pen, arrow, rectangle, cover, text, oval, marker, number, blur, pixelate, picker };
        var color = new ToolStripButton("●") { Name = "color", ToolTipText = "Цвет разметки", AccessibleName = "Цвет разметки" };
        color.Click += delegate
        {
            editorDialogOpen = true;
            try
            {
                using (var dialog = new ColorDialog { Color = color.ForeColor, FullOpen = true })
                    if (dialog.ShowDialog(this) == DialogResult.OK)
                    {
                        if (editor.HasSelection && inlineText == null)
                        {
                            editor.Restyle(dialog.Color, null);
                            Invalidate(selection);
                        }
                        else if (text.Checked)
                        {
                            textInk = dialog.Color;
                            if (inlineText != null) SetInputColor();
                        }
                        else editor.ColorValue = dialog.Color;
                        color.ForeColor = dialog.Color;
                    }
            }
            finally { editorDialogOpen = false; if (inlineText != null) inlineText.Focus(); }
        };
        var width = new ToolStripDropDownButton("3 px") { Name = "width", ToolTipText = "Толщина и размер инструмента", AccessibleName = "Толщина" };
        width.DropDownItems.Add("3 px");
        width.DropDownOpening += delegate
        {
            while (width.DropDownItems.Count > 0) width.DropDownItems[0].Dispose();
            bool caption = editor.HasSelection ? editor.SelectedText : text.Checked;
            foreach (int pixels in caption ? new[] { 10, 12, 14, 16, 18, 20, 22, 24, 28, 32, 36, 48, 64, 72, 96 } : new[] { 1, 2, 3, 5, 8, 12 })
            {
                width.DropDownItems.Add(pixels + " px", null, delegate
                {
                    if (editor.HasSelection && inlineText == null)
                    {
                        editor.Restyle(null, pixels);
                        Invalidate(selection);
                    }
                    else if (caption)
                    {
                        textPixels = pixels;
                        if (inlineText != null) { FitInput(); inlineText.Focus(); }
                    }
                    else editor.Thickness = pixels;
                    width.Text = pixels + " px";
                    PositionToolbar(bar.Location);
                });
            }
        };
        bar.Items.Add(color);
        bar.Items.Add(width);
        move.Click += delegate
        {
            EndText(true);
            moveTool = move.Checked = true;
            editor.ClearSelection();
            Invalidate(selection);
            foreach (ToolStripButton item in tools)
                item.Checked = false;
        };
        for (int index = 0; index < tools.Length; index++)
        {
            var button = tools[index];
            var tool = (AnnotationTool)Enum.Parse(typeof(AnnotationTool), button.Name, true);
            button.Checked = !moveTool && editor.Tool == tool;
            button.Click += delegate
            {
                EndText(true);
                moveTool = move.Checked = false;
                editor.Tool = tool;
                editor.ClearSelection();
                Invalidate(selection);
                foreach (ToolStripButton item in tools)
                    item.Checked = item == button;
            };
        }


        undoButton = bar.AddIcon(EditorIcon.Undo, "undo", "Отменить штрих", "Отменить штрих (Ctrl+Z)");
        undoButton.Enabled = false;
        undoButton.Click += delegate { EndText(true); UndoAnnotation(); };
        var redo = bar.AddIcon(EditorIcon.Redo, "redo", "Вернуть действие", "Вернуть действие (Ctrl+Y)");
        redo.Click += delegate { EndText(true); if (!editor.Drawing) RedoAnnotation(); };
        Action refresh = delegate
        {
            undoButton.Enabled = editor.CanUndo || previousFrames.Count > 0;
            redo.Enabled = editor.CanRedo || nextFrames.Count > 0;
            bool caption = !moveTool && editor.Tool == AnnotationTool.Text;
            width.Text = (editor.HasSelection ? editor.SelectedWidth : caption ? textPixels : editor.Thickness) + " px";
            color.ForeColor = editor.HasSelection ? Color.FromArgb(255,editor.SelectedColor) : caption ? textInk : editor.ColorValue;
            PositionToolbar(release);
        };
        editor.Changed += refresh;

        var copy = bar.AddIcon(EditorIcon.Copy, "copy", "Копировать", "Копировать в буфер (Enter или Ctrl+C)");
        copy.Overflow = ToolStripItemOverflow.Never;
        copy.Click += delegate { AcceptEditedSelection(); };
        var save = bar.AddIcon(EditorIcon.Save, "save", "Сохранить снимок");
        save.Click += delegate { SavePng(); };
        var cancel = bar.AddIcon(EditorIcon.Close, "close", "Закрыть", "Закрыть (Esc)");
        cancel.Click += delegate { DialogResult = DialogResult.Cancel; };

        refresh();
        Controls.Add(bar);
        QueueSelectionPaint(hintBounds);
        QueueSelectionPaint(SizeLabel(selection));
        UpdateFrameCursor(release);
    }

    private sealed class SavedFrame
    {
        public SelectionEditor Model;
        public Rectangle Bounds;
        public bool Move;
        public Color Ink;
        public int Pixels;
    }
    private readonly List<SavedFrame> previousFrames = new List<SavedFrame>();
    private readonly List<SavedFrame> nextFrames = new List<SavedFrame>();

    private static void ClearFrames(List<SavedFrame> states)
    {
        foreach (SavedFrame state in states) if (state.Model != null) state.Model.Dispose();
        states.Clear();
    }

    private void ResetEditedSelection()
    {
        ClearFrames(nextFrames);
        editor.ForgetRedo();
        StoreFrame(previousFrames);
    }

    private void StoreFrame(List<SavedFrame> stack)
    {
        stack.Add(new SavedFrame { Model = editor, Bounds = selection, Move = moveTool, Ink = textInk, Pixels = textPixels });
        if (stack.Count > 8)
        {
            if (stack[0].Model != null) stack[0].Model.Dispose();
            stack.RemoveAt(0);
        }
        if (editor == null) { ChangeSelection(Rectangle.Empty); return; }
        ChangeSelection(Rectangle.Empty);
        QueueSelectionPaint(bar.Bounds);
        bar.Dispose();
        bar = null;
        undoButton = null;
        editor.Suspend();
        editor = null;
        windowMode = false;
        moveTool = true;
        reselecting = true;
        Cursor = Cursors.Cross;
    }

    private void PositionToolbar(Point near)
    {
        Point onSelection = new Point(Math.Max(selection.Left, Math.Min(near.X, selection.Right - 1)),
            Math.Max(selection.Top, Math.Min(near.Y, selection.Bottom - 1)));
        Rectangle screen = Screen.FromPoint(PointToScreen(onSelection)).Bounds;
        screen.Offset(-Left, -Top);
        screen = Rectangle.Intersect(screen, ClientRectangle);
        Size size = bar.GetPreferredSize(Size.Empty);
        bar.Size = new Size(Math.Min(size.Width, screen.Width), size.Height);
        int x = Math.Max(screen.Left, Math.Min(selection.Right - bar.Width, screen.Right - bar.Width));
        int y = selection.Bottom + 8;
        if (y + bar.Height > screen.Bottom)
            y = selection.Top - bar.Height - 8;
        y = Math.Max(screen.Top, Math.Min(y, screen.Bottom - bar.Height));
        bar.Location = new Point(x, y);
    }

    private void RestoreFrame(List<SavedFrame> from, List<SavedFrame> to)
    {
        if (from.Count == 0) return;
        StoreFrame(to);
        SavedFrame state = from[from.Count - 1];
        from.RemoveAt(from.Count - 1);
        editor = state.Model;
        windowMode = false;
        loupe = Rectangle.Empty;
        if (editor != null)
        {
            textInk = state.Ink;
            textPixels = state.Pixels;
            moveTool = state.Move;
            ChangeSelection(state.Bounds);
            editor.Resume();
            StartEditor(selection.Location);
        }
        Invalidate();
    }

    private void UndoAnnotation()
    {
        if (activeGrip != FrameGrip.None || editor != null && editor.Drawing) return;
        if (editor != null && editor.CanUndo) Invalidate(editor.Undo());
        else RestoreFrame(previousFrames, nextFrames);
    }

    private void RedoAnnotation()
    {
        if (editor != null && editor.CanRedo) Invalidate(editor.Redo());
        else RestoreFrame(nextFrames, previousFrames);
    }

    private void AcceptEditedSelection()
    {
        EndText(true);
        if (!editor.Drawing && activeGrip == FrameGrip.None)
            DialogResult = DialogResult.OK;
    }

    private async void SavePng()
    {
        EndText(true);
        if (editor.Drawing || activeGrip != FrameGrip.None)
            return;

        editorDialogOpen = true;
        try
        {
            using (Bitmap result = CreateResult())
                if (!await ScreenshotPng.PromptAsync(result, this) || IsDisposed) return;
            DialogResult = DialogResult.Yes;
        }
        catch (Exception error)
        {
            if (IsDisposed) return;
            if (!(error is IOException || error is UnauthorizedAccessException || error is ExternalException ||
                error is OutOfMemoryException || error is ArgumentException)) throw;
            MessageBox.Show(this, "Не удалось сохранить снимок. Выбери другое имя или папку.",
                Brand.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            editorDialogOpen = false;
        }
    }

    private void UpdatePointer(Point location)
    {
        if (windowMode)
            UpdateWindowTarget(location);
        else if (dragging)
            UpdateSelection(location);

        if (!loupe.IsEmpty)
        {
            QueueSelectionPaint(loupe);
            loupe = Rectangle.Empty;
        }
        if (!Prefs.Magnifier || windowMode || !ClientRectangle.Contains(location))
            return;

        focusPixel = location;
        Rectangle monitor = Screen.FromPoint(PointToScreen(location)).Bounds;
        monitor.Offset(-frame.Bounds.X, -frame.Bounds.Y);
        int side = 15 * Math.Max(6, 8 * DeviceDpi / 96);
        int gap = 22 * DeviceDpi / 96;
        int x = location.X + gap, y = location.Y + gap;
        if (x + side > monitor.Right) x = location.X - gap - side;
        if (y + side > monitor.Bottom) y = location.Y - gap - side;
        loupe = new Rectangle(Math.Max(monitor.Left, x), Math.Max(monitor.Top, y), side, side);
        QueueSelectionPaint(loupe);
    }

    private void PaintLoupe(Graphics graphics)
    {
        int zoom = loupe.Width / 15;
        var source = new Rectangle(focusPixel.X - 7, focusPixel.Y - 7, 15, 15);
        var visible = Rectangle.Intersect(source, ClientRectangle);
        var dest = new Rectangle(loupe.X + (visible.X - source.X) * zoom,
            loupe.Y + (visible.Y - source.Y) * zoom, visible.Width * zoom, visible.Height * zoom);
        graphics.FillRectangle(Brushes.Black, loupe);
        graphics.DrawImage(frame.Image, dest, visible, GraphicsUnit.Pixel);
        int x = loupe.X + 7 * zoom, y = loupe.Y + 7 * zoom;
        graphics.DrawRectangle(Pens.Black, loupe.X, loupe.Y, loupe.Width - 1, loupe.Height - 1);
        graphics.DrawRectangle(Pens.White, loupe.X + 1, loupe.Y + 1, loupe.Width - 3, loupe.Height - 3);
        graphics.DrawRectangle(Pens.Black, x - 1, y - 1, zoom + 1, zoom + 1);
        graphics.DrawRectangle(Pens.White, x, y, zoom - 1, zoom - 1);
        using (var pen = new Pen(Prefs.Accent, 2))
        {
            int cx = x + zoom / 2, cy = y + zoom / 2;
            graphics.DrawLine(pen, loupe.Left + 2, cy, x - 2, cy);
            graphics.DrawLine(pen, x + zoom + 1, cy, loupe.Right - 2, cy);
            graphics.DrawLine(pen, cx, loupe.Top + 2, cx, y - 2);
            graphics.DrawLine(pen, cx, y + zoom + 1, cx, loupe.Bottom - 2);
        }
    }

    private void UpdateSelection(Point end)
    {
        ChangeSelection(SelectionGeometry.Drag(anchor, end, ClientRectangle));
    }

    private void ChangeSelection(Rectangle next)
    {
        if (next == selection)
            return;

        Rectangle dirty = SelectionDamage(selection, next);
        Rectangle oldLabel = SizeLabel(selection);
        selection = next;
        QueueSelectionPaint(dirty);
        QueueSelectionPaint(oldLabel);
        QueueSelectionPaint(SizeLabel(next));
    }

    private Rectangle SizeLabel(Rectangle area)
    {
        if (area.Width < 2 || area.Height < 2 || (!editAfterSelection && !windowMode))
            return Rectangle.Empty;

        const int width = 122, height = 22;
        Rectangle monitor = Screen.FromPoint(PointToScreen(area.Location)).Bounds;
        monitor.Offset(-Left,-Top);
        int x = Math.Max(monitor.Left, Math.Min(area.Left, monitor.Right - width));
        int y = area.Top - height - 4;
        if (y < monitor.Top)
            y = area.Top + BorderWidth + 4;
        return new Rectangle(x, y, width, height);
    }

    private void UpdateWindowTarget(Point location)
    {
        Point screenPoint = PointToScreen(location);
        ChosenWindow = windowTargets.FirstOrDefault(item => item.Bounds.Contains(screenPoint));
        Rectangle target = ChosenWindow == null ? Rectangle.Empty : ChosenWindow.Bounds;
        target.Offset(-frame.Bounds.X, -frame.Bounds.Y);
        target = Rectangle.Intersect(ClientRectangle, target);
        ChangeSelection(target.Width > 1 && target.Height > 1 ? target : Rectangle.Empty);
    }

    private FrameGrip GripAt(Point point)
    {
        return selection.Contains(point) ? SelectionGeometry.HitTest(selection, point, 6, moveTool) : FrameGrip.None;
    }

    private void AdjustFrame(Point location)
    {
        Rectangle next = SelectionGeometry.Adjust(dragStart, SelectionLimit, activeGrip,
            new Point(location.X - anchor.X, location.Y - anchor.Y));
        if (next == selection)
            return;
        ChangeSelection(next);
        PositionToolbar(location);
    }

    private void UpdateFrameCursor(Point point)
    {
        if (CanDragObject(point)) { Cursor = Cursors.SizeAll; return; }
        switch (GripAt(point))
        {
            case FrameGrip.Move: Cursor = Cursors.SizeAll; break;
            case FrameGrip.Left:
            case FrameGrip.Right: Cursor = Cursors.SizeWE; break;
            case FrameGrip.Top:
            case FrameGrip.Bottom: Cursor = Cursors.SizeNS; break;
            case FrameGrip.Left | FrameGrip.Top:
            case FrameGrip.Right | FrameGrip.Bottom: Cursor = Cursors.SizeNWSE; break;
            case FrameGrip.Right | FrameGrip.Top:
            case FrameGrip.Left | FrameGrip.Bottom: Cursor = Cursors.SizeNESW; break;
            default: Cursor = moveTool ? Cursors.Default : Cursors.Cross; break;
        }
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

    private void PaintShade(Graphics graphics, int left, int top, int right, int bottom)
    {
        if (left >= right || top >= bottom)
            return;

        Rectangle strip = Rectangle.FromLTRB(left, top, right, bottom);
        CopyPixels(graphics, dimmedImage, strip);
    }

    private static void CopyPixels(Graphics graphics, Bitmap image, Rectangle area)
    {
        // GDI+ can lose narrow source strips at large desktop coordinates.
        // Keep the image origin fixed and clip only the destination.
        GraphicsState state = graphics.Save();
        graphics.SetClip(area, CombineMode.Intersect);
        graphics.DrawImageUnscaled(image, Point.Empty);
        graphics.Restore(state);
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
