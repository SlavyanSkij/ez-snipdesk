using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal static class CaptureTests
{
    [STAThread]
    private static void Main(string[] args)
    {
        TestGeometry();
        TestRepeat();
        TestEditorExport();
        Application.EnableVisualStyles();
        if (args.Contains("--synthetic"))
        {
            TestSyntheticScreens();
            return;
        }
        TestHotkeyRollback();
        Screen[] screens = Screen.AllScreens;
        using (var target = new Form { StartPosition = FormStartPosition.Manual,
            Bounds = new Rectangle(screens[0].Bounds.Location + new Size(80, 150), new Size(480, 300)),
            BackColor = Color.Teal, TopMost = true, ShowInTaskbar = false })
        {
            target.Show();
            Application.DoEvents();
            Point inside = Point.Add(target.Location, new Size(210, 170));
            Rectangle targetBounds = WindowTarget.Snapshot().FirstOrDefault(bounds => bounds.Contains(inside));
            Check(targetBounds.Contains(inside) && Rectangle.Intersect(target.Bounds, targetBounds).Size
                == targetBounds.Size, "Test window detection");
            Console.WriteLine("Displays: {0}", string.Join("; ", screens.Select(DisplayDescription)));
            using (CaptureFrame frame = CaptureFrame.Grab(screens.Select(screen => screen.Bounds).ToArray()))
            {
                Rectangle expected = targetBounds;
                expected.Offset(-frame.Bounds.X, -frame.Bounds.Y);
                using (var overlay = new SelectionOverlay(frame, screens[0].Bounds, false))
                {
                    overlay.Show();
                    Application.DoEvents();
                    Key(overlay, Keys.Space);
                    Mouse(overlay, "OnMouseMove", overlay.PointToClient(inside));
                    Check(overlay.Selection == expected, "Highlight window under overlay");
                    Mouse(overlay, "OnMouseDown", overlay.PointToClient(inside));
                    Check(overlay.DialogResult == DialogResult.OK, "Accept window with one click");
                    using (Bitmap result = overlay.CreateResult())
                        Check(result.Size == expected.Size && result.GetPixel(result.Width / 2, result.Height / 2).ToArgb()
                            == frame.Image.GetPixel(expected.X + result.Width / 2, expected.Y + result.Height / 2).ToArgb(),
                            "Crop uses the selected pixels from the frozen desktop");
                }

                Point first = new Point(expected.Left + 10, expected.Top + 35);
                Point last = new Point(expected.Left + 250, expected.Top + 175);
                using (var overlay = new SelectionOverlay(frame, screens[0].Bounds, false))
                {
                    overlay.Show();
                    Application.DoEvents();
                    Mouse(overlay, "OnMouseDown", first);
                    Mouse(overlay, "OnMouseUp", last);
                    Check(overlay.DialogResult == DialogResult.OK, "Quick area completes on mouse release");
                }
                using (var overlay = new SelectionOverlay(frame, screens[0].Bounds, true))
                {
                    overlay.Show();
                    Application.DoEvents();
                    Mouse(overlay, "OnMouseDown", first);
                    foreach (Screen screen in screens)
                        Mouse(overlay, "OnMouseMove", overlay.PointToClient(screen.Bounds.Location + new Size(100, 100)));
                    TestRepaint(overlay, frame, first, last);
                    for (int i = 0; i < 40; i++)
                        Mouse(overlay, "OnMouseMove", new Point(last.X + i, last.Y + i % 2));
                    Mouse(overlay, "OnMouseUp", last);
                    Check(overlay.Bounds == frame.Bounds, "Overlay remains aligned with virtual desktop");
                    var initial = new Rectangle(first, new Size(240, 140));
                    Check(overlay.Selection == initial && overlay.DialogResult == DialogResult.None, "Open area editor");
                    Point middle = first + new Size(100, 60);
                    Mouse(overlay, "OnMouseDown", middle);
                    Mouse(overlay, "OnMouseUp", middle + new Size(30, 20));
                    initial.Offset(30, 20);
                    Check(overlay.Selection == initial, "Move edited frame");
                    Key(overlay, Keys.Right);
                    Key(overlay, Keys.Up);
                    initial.Offset(1, -1);
                    Check(overlay.Selection == initial, "Nudge selection by one pixel");
                    Key(overlay, Keys.Left);
                    Key(overlay, Keys.Down);
                    initial.Offset(-1, 1);
                    Check(overlay.Selection == initial, "Restore selection with arrow keys");
                    Point corner = new Point(initial.Right - 1, initial.Bottom - 1);
                    Mouse(overlay, "OnMouseDown", corner);
                    Mouse(overlay, "OnMouseUp", corner + new Size(20, 15));
                    using (Bitmap result = overlay.CreateResult())
                        Check(result.Size == new Size(260, 155), "Resize edited frame");
                    var bar = (SelectionToolbar)overlay.Controls[0];
                    bar.Items["pen"].PerformClick();
                    Point mark = initial.Location + new Size(45, 50);
                    Mouse(overlay, "OnMouseDown", mark);
                    Mouse(overlay, "OnMouseUp", mark);
                    Check(bar.Items["undo"].Enabled, "Draw an annotation before reselecting");

                    Point next = new Point(initial.Left - 1, initial.Top);
                    Point nextEnd = next + new Size(140, 110);
                    Mouse(overlay, "OnMouseDown", next);
                    Mouse(overlay, "OnMouseMove", nextEnd);
                    Mouse(overlay, "OnMouseUp", nextEnd);
                    Check(overlay.Selection == new Rectangle(next, new Size(140, 110)),
                        "A drag starting one pixel outside replaces the frame");
                    Check(((SelectionToolbar)overlay.Controls[0]).Items["undo"].Enabled, "Reselect is undoable");
                    Key(overlay, Keys.Control | Keys.Z);
                    Check(overlay.Selection.Size == new Size(260,155), "Restore previous frame");
                    using (var result = overlay.CreateResult())
                        Check(result.GetPixel(45,50).R > 160, "Restore ink");
                    Key(overlay, Keys.Control | Keys.Y);
                    Check(overlay.Selection.Location == next, "Redo frame");

                    Point outside = next - new Size(8, 8);
                    Mouse(overlay, "OnMouseDown", outside);
                    Mouse(overlay, "OnMouseUp", outside);
                    Check(overlay.Selection.IsEmpty && overlay.DialogResult == DialogResult.None,
                        "An outside click clears the selection and keeps the overlay open");
                    Key(overlay, Keys.Control | Keys.Z);
                    Check(overlay.Selection.Location == next,"Restore after click");
                    Key(overlay, Keys.Control | Keys.Y);
                    Check(overlay.Selection.IsEmpty,"Redo outside click");
                    Mouse(overlay, "OnMouseDown", first);
                    Mouse(overlay, "OnMouseUp", last);
                    Check(overlay.Selection == new Rectangle(first, new Size(240, 140)),
                        "A new gesture selects after a separate click");
                    Key(overlay, Keys.Escape);
                    Check(overlay.DialogResult == DialogResult.Cancel, "Cancel editor with Escape");
                }
            }
        }
        Console.WriteLine("Capture checks passed.");
    }

    private static void TestSyntheticScreens()
    {
        var left = new Rectangle(-1080,-316,1080,1920);
        var right = new Rectangle(0,0,2560,1440);
        Rectangle all = Rectangle.Union(left,right);
        var bitmap = new Bitmap(all.Width, all.Height, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.Clear(Color.Black);
            g.FillRectangle(Brushes.Teal,0,0,left.Width,left.Height);
            g.FillRectangle(Brushes.White,left.Width,-left.Top,right.Width,right.Height);
        }
        using (var frame = (CaptureFrame)Activator.CreateInstance(typeof(CaptureFrame),
            BindingFlags.NonPublic | BindingFlags.Instance, null, new object[]{all,bitmap},null))
        using (var overlay = new SelectionOverlay(frame,right,true))
        {
            IntPtr handle = overlay.Handle;
            Point start = new Point(left.Width-90,400);
            Point end = start + new Size(240,140);
            Mouse(overlay,"OnMouseDown",start);
            TestRepaint(overlay,frame,start,end);
            Mouse(overlay,"OnMouseUp",end);
            using (var result = overlay.CreateResult())
            {
                Check(result.Size == new Size(240,140),"Mixed display selection");
                Check(result.GetPixel(89,80).ToArgb()==Color.Teal.ToArgb() &&
                      result.GetPixel(90,80).ToArgb()==Color.White.ToArgb(),"Seam at negative origin");
            }
            Key(overlay, Keys.Control | Keys.C);
            Check(overlay.DialogResult==DialogResult.OK,"Accept with Ctrl+C");
        }
        Console.WriteLine("Synthetic display geometry, crop, editor, repeat, hotkey parsing and export passed.");
    }

    private static void TestRepaint(SelectionOverlay overlay, CaptureFrame frame, Point first, Point last)
    {
        Rectangle bounds = new Rectangle(Point.Empty, frame.Image.Size);
        using (var surface = new Bitmap(bounds.Width, bounds.Height))
        using (Graphics graphics = Graphics.FromImage(surface))
        {
            Mouse(overlay, "OnMouseMove", last);
            Invoke(overlay, "OnPaint", new object[] { new PaintEventArgs(graphics, bounds) });
            Point oldEdge = new Point(last.X - 1, (first.Y + last.Y) / 2);
            int border = Color.FromArgb(90, 196, 255).ToArgb();
            Check(surface.GetPixel(oldEdge.X, oldEdge.Y).ToArgb() == border, "Draw initial right edge");
            for (int i = 1; i < 50; i++)
                Mouse(overlay, "OnMouseMove", last + new Size(i, 0));
            Rectangle dirty = (Rectangle)typeof(SelectionOverlay)
                .GetField("pendingSelectionPaint", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(overlay);
            Invoke(overlay, "OnPaint", new object[] { new PaintEventArgs(graphics, dirty) });
            Check(surface.GetPixel(oldEdge.X, oldEdge.Y).ToArgb() == frame.Image.GetPixel(oldEdge.X, oldEdge.Y).ToArgb()
                && surface.GetPixel(oldEdge.X + 49, oldEdge.Y).ToArgb() == border, "Repaint old and new edges after rapid motion");
        }
    }

    private static string DisplayDescription(Screen screen)
    {
        uint x, y;
        IntPtr monitor = MonitorFromPoint(screen.Bounds.Location + new Size(1, 1), 2);
        return screen.Bounds + (GetDpiForMonitor(monitor, 0, out x, out y) == 0 ? " @ " + x + " DPI" : "");
    }

    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(Point point, uint flags);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);

    private static void TestGeometry()
    {
        var area = new Rectangle(20, 40, 100, 80);
        var limit = new Rectangle(-20, -40, 340, 280);
        Check(SelectionGeometry.HitTest(area, new Point(119, 40), 6, false) ==
            (FrameGrip.Top | FrameGrip.Right), "Corner hit");
        Check(SelectionGeometry.Adjust(area, limit, FrameGrip.Move, new Point(-500, 500)) ==
            new Rectangle(-20, 160, 100, 80), "Move clamped to virtual desktop");
        Check(SelectionGeometry.Adjust(area, limit, FrameGrip.Left | FrameGrip.Bottom, new Point(500, -500)) ==
            new Rectangle(118, 40, 2, 2), "Resize clamped to non-empty rectangle");
    }

    private static void TestRepeat()
    {
        var screens = new Dictionary<string, Rectangle>
        {
            { "left", new Rectangle(-1280, -100, 1280, 900) },
            { "right", new Rectangle(0, 0, 1920, 1080) }
        };
        var area = new RecentArea(new Rectangle(-120, 40, 440, 210), screens);
        Check(area.Matches(screens), "Repeat on unchanged displays");
        screens.Add("outside", new Rectangle(1920, 0, 800, 600));
        Check(area.Matches(screens), "Changes outside the captured area are allowed");
        screens["left"] = new Rectangle(-1280, -100, 1280, 800);
        Check(!area.Matches(screens), "Reject resolution change even if coordinates still fit");
        screens.Remove("left");
        Check(!area.Matches(screens), "Reject disconnected monitor");

        Keys first, second, repeat;
        HotkeyWindow.ReadShortcuts(new[] { ((int)HotkeyWindow.DefaultRepeat).ToString(),
            ((int)Keys.End).ToString() }, out first, out second, out repeat);
        Check(first == HotkeyWindow.DefaultRepeat && second == Keys.End && repeat != first && repeat != second,
            "Legacy hotkeys are retained and repeat receives a distinct default");
        HotkeyWindow.ReadShortcuts(new[] { ((int)Keys.F2).ToString(), ((int)Keys.F3).ToString(),
            ((int)Keys.F4).ToString() }, out first, out second, out repeat);
        Check(first == Keys.F2 && second == Keys.F3 && repeat == Keys.F4, "Read all saved key bindings");
    }

    private static void TestHotkeyRollback()
    {
        const Keys modifiers = Keys.Control | Keys.Alt | Keys.Shift;
        using (var hotkeys = new HotkeyWindow(modifiers | Keys.F17, modifiers | Keys.F18,
            modifiers | Keys.F19, delegate { }))
        {
            Check(hotkeys.AreaRegistered && hotkeys.FullRegistered && hotkeys.RepeatRegistered, "Register three hotkeys");
            try
            {
                Keys unavailable;
                hotkeys.TryApply(hotkeys.Area, hotkeys.Full, modifiers | Keys.F20,
                    delegate { throw new System.IO.IOException("Test save failure"); }, out unavailable);
                throw new InvalidOperationException("Expected settings save failure");
            }
            catch (System.IO.IOException)
            {
                Check(hotkeys.Repeat == (modifiers | Keys.F19) && hotkeys.RepeatRegistered, "Keep old repeat registration");
            }

            using (var other = new HotkeyWindow(modifiers | Keys.F21, modifiers | Keys.F22,
                modifiers | Keys.F20, delegate { }))
            {
                Check(other.RepeatRegistered, "Release pending registration after save failure");
                Keys unavailable;
                Check(!hotkeys.TryApply(hotkeys.Area, hotkeys.Full, other.Repeat, delegate { }, out unavailable)
                    && unavailable == other.Repeat && hotkeys.RepeatRegistered, "Keep bindings on a repeat hotkey conflict");
            }
        }
    }

    private static void TestEditorExport()
    {
        var screen = new Rectangle(0, 0, 220, 160);
        var image = new Bitmap(screen.Width, screen.Height, PixelFormat.Format24bppRgb);
        using (Graphics graphics = Graphics.FromImage(image))
            graphics.Clear(Color.Teal);
        var frame = (CaptureFrame)Activator.CreateInstance(typeof(CaptureFrame),
            BindingFlags.Instance | BindingFlags.NonPublic, null, new object[] { screen, image }, null);
        using (frame)
        using (var editor = new SelectionEditor(frame, new Rectangle(10, 11, 150, 120)))
        {
            editor.Tool = AnnotationTool.Cover;
            editor.Begin(new Point(42, 44));
            editor.Finish(new Point(62, 54));
            editor.AddText(new Point(72, 70), "Текст");
            using (Bitmap result = editor.CreateResult())
                Check(result.GetPixel(32, 33).ToArgb() == Color.Black.ToArgb() &&
                    HasLightPixels(result, new Rectangle(62, 59, 75, 35)), "Text renders with cover intact");
            editor.Undo();
            editor.Reframe(new Rectangle(30, 35, 155, 110));
            var covered = new Rectangle(12, 9, 21, 11);

            using (Bitmap result = editor.CreateResult())
            using (var png = new MemoryStream())
            {
                var data = TrayApp.CreateImageData(result, png);
                CheckCover((Bitmap)data.GetData(DataFormats.Bitmap), covered);
                using (var decoded = new Bitmap((Stream)data.GetData("PNG")))
                    CheckCover(decoded, covered);

                string path = Path.Combine(Path.GetTempPath(), "snipdesk-" + Guid.NewGuid().ToString("N") + ".png");
                try
                {
                    File.WriteAllText(path, "Replace this test file");
                    ScreenshotPng.Save(result, path);
                    using (var decoded = new Bitmap(path))
                        CheckCover(decoded, covered);
                }
                finally { File.Delete(path); }
            }

            editor.Undo();
            using (Bitmap result = editor.CreateResult())
                Check(result.GetPixel(12, 9).ToArgb() == Color.Teal.ToArgb(), "Undo intentionally removes cover");
        }
    }

    private static bool HasLightPixels(Bitmap image, Rectangle area)
    {
        for (int y = area.Top; y < area.Bottom; y++)
            for (int x = area.Left; x < area.Right; x++)
                if (image.GetPixel(x, y).R > 180)
                    return true;
        return false;
    }

    private static void CheckCover(Bitmap image, Rectangle area)
    {
        for (int y = area.Top; y < area.Bottom; y++)
            for (int x = area.Left; x < area.Right; x++)
                Check(image.GetPixel(x, y).ToArgb() == Color.Black.ToArgb(), "Masked export pixel");
        Check(image.GetPixel(area.Left - 1, area.Top).ToArgb() == Color.Teal.ToArgb(), "Adjacent pixels preserved");
    }

    private static void Key(SelectionOverlay overlay, Keys key)
    {
        Invoke(overlay, "ProcessCmdKey", new object[] { new Message(), key });
    }

    private static void Mouse(SelectionOverlay overlay, string method, Point point)
    {
        Invoke(overlay, method, new object[] { new MouseEventArgs(MouseButtons.Left, 1, point.X, point.Y, 0) });
    }

    private static void Invoke(SelectionOverlay overlay, string method, object[] arguments)
    {
        typeof(SelectionOverlay).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)
            .Invoke(overlay, arguments);
    }

    private static void Check(bool success, string scenario)
    {
        if (!success)
            throw new InvalidOperationException(scenario);
    }
}
