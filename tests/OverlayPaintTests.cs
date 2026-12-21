using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Reflection;
using System.Windows.Forms;

// Compile alongside src/*.cs with /main:OverlayPaintTests. No desktop capture.
internal static class OverlayPaintTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    [STAThread]
    static void Main()
    {
        TestCaptureOptions();
        Rectangle bounds = new Rectangle(0, 0, 3640, 1080);
        Bitmap source = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format24bppRgb);
        using (Graphics g = Graphics.FromImage(source))
            g.Clear(Color.White);
        using (var frame = (CaptureFrame)Activator.CreateInstance(typeof(CaptureFrame), Private,
            null, new object[] { bounds, source }, null))
        using (var overlay = new SelectionOverlay(frame, bounds, false))
        using (var target = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppPArgb))
        using (Graphics g = Graphics.FromImage(target))
        {
            Type type = typeof(SelectionOverlay);
            type.GetField("dragging", Private).SetValue(overlay, true);
            FieldInfo selection = type.GetField("selection", Private);
            MethodInfo paint = type.GetMethod("OnPaint", Private);
            var clips = new[] { new Rectangle(0, 0, 64, 64), new Rectangle(12, 12, 16, 16),
                new Rectangle(0, 4, 8, 24), new Rectangle(30, 30, 20, 20) };
            Bitmap dimmed = (Bitmap)type.GetField("dimmedImage", Private).GetValue(overlay);
            foreach (Rectangle area in new[] { Rectangle.Empty, new Rectangle(8, 8, 26, 26),
                new Rectangle(8, 8, 4, 24), bounds })
            foreach (Rectangle clip in clips)
            {
                selection.SetValue(overlay, area);
                g.Clear(Color.Magenta);
                using (var args = new PaintEventArgs(g, clip))
                    paint.Invoke(overlay, new object[] { args });
                Rectangle inside = Rectangle.Inflate(area, -2, -2);
                for (int y = 0; y < 64; y++)
                for (int x = 0; x < 64; x++)
                {
                    Color expected = !clip.Contains(x, y) ? Color.Magenta :
                        !area.Contains(x, y) ? dimmed.GetPixel(x, y) :
                        inside.Contains(x, y) ? Color.White : Color.FromArgb(90, 196, 255);
                    if (target.GetPixel(x, y).ToArgb() != expected.ToArgb())
                        throw new Exception("Incorrect paint at " + new Point(x, y));
                }
            }

            // Small changes at the far side of the desktop.
            for (int x = 3500; x > 3350; x--)
            {
                Rectangle clip = Rectangle.FromLTRB(x % 2 == 0 ? 2400 : x - 2, 374, x + 1 + x % 9, 700);
                selection.SetValue(overlay, new Rectangle(500, 400, x - 500, 300));
                g.FillRectangle(Brushes.Black, clip);
                using (var args = new PaintEventArgs(g, clip))
                    paint.Invoke(overlay, new object[] { args });
                if (target.GetPixel(clip.Right - 1, 500).ToArgb() != dimmed.GetPixel(clip.Right - 1, 500).ToArgb())
                    throw new Exception("Stale shaded column at " + x);
            }

            selection.SetValue(overlay, new Rectangle(32, 32, 1800, 1000));
            using (var args = new PaintEventArgs(g, new Rectangle(0, 0, 1920, 1080)))
            {
                var parameters = new object[] { args };
                double[] samples = new double[7];
                for (int i = -1; i < samples.Length; i++)
                {
                    Stopwatch timer = Stopwatch.StartNew();
                    for (int j = 0; j < 30; j++)
                        paint.Invoke(overlay, parameters);
                    if (i >= 0)
                        samples[i] = timer.Elapsed.TotalMilliseconds / 30;
                }
                Array.Sort(samples);
                Console.WriteLine("Pixel checks passed. Median ms/frame: {0:F3}", samples[3]);
            }
        }
    }

    private static void TestCaptureOptions()
    {
        Rectangle bounds = new Rectangle(-100, -80, 200, 160);
        foreach (Point end in new[] { new Point(-120, -90), new Point(90, -60),
            new Point(120, 45), new Point(-60, 75) })
        {
            Rectangle free = SelectionGeometry.Drag(Point.Empty, end, bounds);
            if (!bounds.Contains(free) || free.Width != Math.Min(Math.Abs(end.X), 100) || free.Height != Math.Min(Math.Abs(end.Y), 80))
                throw new Exception("Free selection changed.");
            Rectangle fixedArea = SelectionGeometry.FixedArea(end, bounds, new Size(92, 63));
            if (!bounds.Contains(fixedArea) || fixedArea.Size != new Size(92, 63))
                throw new Exception("Fixed dimensions changed.");
        }
        if (!SelectionGeometry.FixedArea(Point.Empty, bounds, new Size(201, 60)).IsEmpty)
            throw new Exception("Oversized area accepted.");

        var image = new Bitmap(83, 55);
        using (Graphics graphics = Graphics.FromImage(image))
            graphics.Clear(Color.Teal);
        using (var frame = CaptureFrame.FromImage(image))
        using (var overlay = new SelectionOverlay(frame, Screen.PrimaryScreen.Bounds, true))
        {
            overlay.EditWholeImage();
            using (Bitmap result = overlay.CreateResult())
                if (result.Size != new Size(83, 55) || result.GetPixel(82, 54).ToArgb() != Color.Teal.ToArgb())
                    throw new Exception("History editor changed image bounds.");
        }
    }
}
