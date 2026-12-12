using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

// A viewport for a vertical settings list. Keep the gutter out of the content.
internal sealed class SettingsViewport : Panel
{
    private readonly FlowLayoutPanel list;
    private bool dragging, hover;
    private int grab;
    private int Unit(int n) { return Math.Max(1, (n * DeviceDpi + 48) / 96); }
    private int Range { get { return Math.Max(0, list.Height - Height); } }
    private int Gutter { get { return Unit(16); } }

    public SettingsViewport(FlowLayoutPanel list)
    {
        this.list = list;
        DoubleBuffered = true;
        Controls.Add(list);
        list.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        list.AutoSize = true;
        list.SizeChanged += delegate { ScrollTo(-list.Top); };
        list.MouseWheel += delegate(object sender, MouseEventArgs e)
        {
            ScrollWheel(e);
            var handled = e as HandledMouseEventArgs;
            if (handled != null) handled.Handled = true;
        };
        list.ControlAdded += delegate(object sender, ControlEventArgs e) { WatchFocus(e.Control); };
    }

    private void WatchFocus(Control item)
    {
        item.Enter += delegate
        {
            Point p = PointToClient(item.PointToScreen(Point.Empty));
            if (p.Y < 0) ScrollTo(-list.Top + p.Y - Unit(6));
            else if (p.Y + item.Height > Height)
                ScrollTo(-list.Top + p.Y + item.Height - Height + Unit(6));
        };
        foreach (Control child in item.Controls) WatchFocus(child);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (list == null) return;
        int w = Math.Max(1, Width - Gutter);
        list.MinimumSize = new Size(w, 0);
        list.MaximumSize = new Size(w, 0);
        ScrollTo(-list.Top);
    }

    public void ScrollTo(int offset)
    {
        list.Top = -Math.Max(0, Math.Min(Range, offset));
        Invalidate();
    }

    private void ScrollWheel(MouseEventArgs e)
    {
        int lines = SystemInformation.MouseWheelScrollLines;
        int step = lines < 0 ? Height : lines * Font.Height;
        ScrollTo(-list.Top - (int)Math.Round(e.Delta * step / 120.0));
    }

    protected override void OnMouseWheel(MouseEventArgs e) { ScrollWheel(e); }

    private Rectangle Thumb()
    {
        int h = Math.Min(Height, Math.Max(Unit(32), (int)((long)Height * Height / Math.Max(1, list.Height))));
        int y = (int)((long)-list.Top * (Height - h) / Math.Max(1, Range));
        int w = Unit(hover || dragging ? 7 : 5);
        return new Rectangle(Width - (Gutter + w) / 2, y, w, h);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (Range == 0 || Height < Gutter) return;
        Rectangle r = Thumb();
        using (var pen = new Pen(dragging ? Prefs.Accent : Color.FromArgb(hover ? 150 : 90, Prefs.Foreground), r.Width))
        {
            pen.StartCap = pen.EndCap = LineCap.Round;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            float x = r.Left + r.Width / 2f;
            e.Graphics.DrawLine(pen, x, r.Top + r.Width, x, r.Bottom - r.Width);
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || Range == 0 || e.X < Width - Gutter) return;
        Rectangle r = Thumb();
        if (e.Y < r.Top || e.Y >= r.Bottom)
            ScrollTo(-list.Top + (e.Y < r.Top ? -Height : Height));
        else
        {
            grab = e.Y - r.Top;
            Capture = dragging = true;
            Invalidate();
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (dragging) ScrollTo((int)((long)(e.Y - grab) * Range / Math.Max(1, Height - Thumb().Height)));
        bool over = e.X >= Width - Gutter;
        if (hover != over) { hover = over; Invalidate(); }
    }

    protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); }
    protected override void OnMouseUp(MouseEventArgs e) { Capture = false; }
    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        if (!Capture) { dragging = false; Invalidate(); }
        base.OnMouseCaptureChanged(e);
    }
}
