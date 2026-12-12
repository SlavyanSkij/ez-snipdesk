using System;
using System.Drawing;
using System.Windows.Forms;

internal sealed partial class SelectionOverlay
{
    private bool sizingText, replacingText;
    private Rectangle textBounds;
    private Color textInk = Color.White;
    private int textPixels = 20;
    private CaptionInput inlineText;

    // Keep native keyboard, caret and selection handling. Paint the frozen pixels
    // ourselves because a standard Windows edit control fills an opaque background.
    private sealed class CaptionInput : TextBox
    {
        private readonly Bitmap background;
        public CaptionInput(Bitmap pixels)
        {
            background = pixels;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.DrawImageUnscaled(background, Point.Empty);
            int alpha = (100 - Prefs.Current.TextTransparency) * 255 / 100;
            using (var shade = new SolidBrush(Color.FromArgb(alpha, BackColor)))
                g.FillRectangle(shade, ClientRectangle);
            string value = Text;
            int first = SelectionStart, last = first + SelectionLength;
            const TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix |
                TextFormatFlags.SingleLine | TextFormatFlags.PreserveGraphicsClipping;
            for (int line = 0; ; line++)
            {
                int start = GetFirstCharIndexFromLine(line);
                if (start < 0 || start >= value.Length) break;
                int next = GetFirstCharIndexFromLine(line + 1);
                int end = next < 0 ? value.Length : next;
                while (end > start && (value[end - 1] == '\r' || value[end - 1] == '\n')) end--;
                Point origin = GetPositionFromCharIndex(start);
                if (origin.Y >= Height) break;
                string row = value.Substring(start, end - start);
                TextRenderer.DrawText(g, row, Font, origin, ForeColor, flags);
                if (first < end && last > start && first != last)
                {
                    int left = GetPositionFromCharIndex(Math.Max(start, first)).X;
                    int right = last < end ? GetPositionFromCharIndex(last).X :
                        origin.X + TextRenderer.MeasureText(g, row, Font, Size.Empty, flags).Width;
                    Rectangle highlight = new Rectangle(left, origin.Y, right - left, Font.Height);
                    var state = g.Save();
                    g.SetClip(highlight, System.Drawing.Drawing2D.CombineMode.Intersect);
                    g.FillRectangle(SystemBrushes.Highlight, highlight);
                    TextRenderer.DrawText(g, row, Font, origin, SystemColors.HighlightText, flags);
                    g.Restore(state);
                }
                if (next <= start) break;
            }
        }

        private bool editing;

        private static bool ChangesText(int message)
        {
            const int WM_KEYDOWN = 0x100, WM_CHAR = 0x102, WM_IME_COMPOSITION = 0x10F;
            const int WM_CUT = 0x300, WM_PASTE = 0x302, WM_CLEAR = 0x303, WM_UNDO = 0x304;
            const int EM_REPLACESEL = 0xC2, EM_UNDO = 0xC7;
            return message == WM_KEYDOWN || message == WM_CHAR || message == WM_IME_COMPOSITION ||
                message == WM_CUT || message == WM_PASTE || message == WM_CLEAR || message == WM_UNDO ||
                message == EM_REPLACESEL || message == EM_UNDO;
        }

        private void SetNativeRedraw(bool enable)
        {
            const int WM_SETREDRAW = 0xB;
            Message redraw = Message.Create(Handle, WM_SETREDRAW, enable ? new IntPtr(1) : IntPtr.Zero, IntPtr.Zero);
            base.WndProc(ref redraw);
        }

        protected override void WndProc(ref Message m)
        {
            // EDIT draws directly into its DC during typing, bypassing buffered OnPaint.
            if (!editing && ChangesText(m.Msg) && Visible && IsHandleCreated)
            {
                editing = true;
                IntPtr window = Handle;
                try
                {
                    SetNativeRedraw(false);
                    base.WndProc(ref m);
                }
                finally
                {
                    editing = false;
                    if (IsHandleCreated && Handle == window)
                    {
                        SetNativeRedraw(true);
                        Invalidate();
                    }
                }
                return;
            }
            base.WndProc(ref m);
            if (m.Msg == 0x100 || m.Msg == 0x102 || m.Msg == 0xB1 || m.Msg == 0x201 ||
                m.Msg == 0x202 || (m.Msg == 0x200 && Capture)) Invalidate();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && background != null) background.Dispose();
            base.Dispose(disposing);
        }
    }
    private Font inputFont;

    private bool CanDragObject(Point point)
    {
        if (moveTool) return editor.HitObject(point);
        if (editor.Tool != AnnotationTool.Text) return false;
        Rectangle box;
        string value;
        Color ink;
        return editor.TryText(point, out box, out value, out ink);
    }

    private bool HandleCaption(MouseEventArgs e)
    {
        if (CanDragObject(e.Location))
        {
            Rectangle box;
            string value;
            Color ink;
            if (e.Clicks == 2 && editor.TryText(e.Location, out box, out value, out ink))
            {
                bar.Items["text"].PerformClick();
                bar.Items["color"].ForeColor = textInk = ink;
                textPixels = editor.TextSizeAt(e.Location);
                bar.Items["width"].Text = textPixels + " px";
                OpenText(box, value, true);
            }
            else
            {
                Invalidate(editor.BeginSelection(e.Location));
                Capture = editor.Drawing;
            }
            return true;
        }
        if (moveTool || editor.Tool != AnnotationTool.Text) return false;
        editor.ClearSelection();
        Invalidate(selection);
        anchor = e.Location;
        textBounds = Rectangle.Empty;
        sizingText = true;
        Capture = true;
        Cursor = Cursors.Cross;
        return true;
    }

    private void ResizeTextBox(Point end)
    {
        Rectangle old = textBounds;
        textBounds = SelectionGeometry.Drag(anchor, end, selection);
        if (!old.IsEmpty) QueueSelectionPaint(Rectangle.Inflate(old, 2, 2));
        QueueSelectionPaint(Rectangle.Inflate(textBounds, 2, 2));
    }

    private void OpenText(Rectangle box, string value, bool replace)
    {
        Invalidate(selection);
        if (box.Width < 8 || box.Height < 8) return;
        replacingText = replace;
        textBounds = box;
        inlineText = new CaptionInput(editor.InputBackground(box, replace))
        {
            AutoSize = false, Multiline = true, WordWrap = true, AcceptsReturn = true,
            BorderStyle = BorderStyle.None, Bounds = box, MaxLength = 4096,
            AccessibleName = "Подпись. Enter — применить, Shift+Enter — новая строка, Esc — отменить",
            Text = value
        };
        SetInputColor();
        inlineText.TextChanged += delegate { FitInput(); };
        inlineText.KeyDown += delegate(object sender, KeyEventArgs e)
        {
            if (e.KeyData != Keys.Enter && e.KeyData != Keys.Escape) return;
            e.SuppressKeyPress = true;
            EndText(e.KeyData == Keys.Enter);
        };
        Controls.Add(inlineText);
        FitInput();
        inlineText.BringToFront();
        inlineText.Focus();
        inlineText.SelectAll();
    }

    private void SetInputColor()
    {
        inlineText.ForeColor = textInk;
        inlineText.BackColor = textInk.GetBrightness() > .52 ? Color.FromArgb(32, 38, 50) : Color.WhiteSmoke;
    }

    private void FitInput()
    {
        Font previous = inputFont;
        inputFont = SelectionEditor.FitText(inlineText.TextLength == 0 ? "А" : inlineText.Text, textBounds.Size, textPixels);
        if (inputFont.Equals(previous))
        {
            inputFont.Dispose();
            inputFont = previous;
            inlineText.Invalidate();
            return;
        }
        inlineText.Font = inputFont;
        if (previous != null) previous.Dispose();
    }

    private void EndText(bool apply)
    {
        if (inlineText == null) return;
        string value = inlineText.Text;
        var field = inlineText;
        inlineText = null;
        field.Dispose();
        inputFont.Dispose();
        inputFont = null;
        if (apply) editor.SetText(textBounds, value, textInk, replacingText, textPixels);
        Focus();
        Invalidate(selection);
    }
}
