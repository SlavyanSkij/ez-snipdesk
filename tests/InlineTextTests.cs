using System;
using System.Drawing;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;

internal static class InlineTextTests
{
    const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;
    private static void Mouse(SelectionOverlay form, string name, Point p, int clicks = 1)
    {
        typeof(SelectionOverlay).GetMethod("OnMouse" + name, Flags).Invoke(form, new object[] {
            new MouseEventArgs(MouseButtons.Left, clicks, p.X, p.Y, 0) });
        form.Update();
    }
    private static void Check(bool ok, string description)
    {
        if (!ok) throw new Exception(description);
    }
    [STAThread]
    static int Main()
    {
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += delegate(object sender, System.Threading.ThreadExceptionEventArgs e)
        {
            Console.Error.WriteLine(e.Exception);
            Environment.Exit(1);
        };
        try { Run(); return 0; }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }

    static void Run()
    {
        Application.EnableVisualStyles();
        using (var frame = CaptureFrame.FromImage(new Bitmap(800, 480)))
        using (var form = new SelectionOverlay(frame, Screen.PrimaryScreen.Bounds, true))
        {
            IntPtr handle = form.Handle;
            Point start = frame.OriginalArea.Location + new Size(10, 10);
            Mouse(form, "Down", start);
            Mouse(form, "Up", start + new Size(650, 180));
            var toolbar = form.Controls.OfType<SelectionToolbar>().Single();
            Point origin = toolbar.Location;
            Point grab = start + new Size(80, 80);
            Mouse(form, "Down", grab);
            for (int i = 1; i <= 20; i++)
            {
                Size delta = new Size(i * 2, i);
                Mouse(form, "Move", grab + delta);
                Check(toolbar.Top == origin.Y + i, "Toolbar follows frame before mouse up");
            }
            Point last = toolbar.Location;
            Mouse(form, "Up", grab + new Size(40, 20));
            Check(toolbar.Location == last, "No toolbar jump on release");
            Mouse(form, "Down", grab);
            Mouse(form, "Move", grab + new Size(0, 15));
            form.Capture = false;
            Check(toolbar.Location == last, "Restore toolbar on capture loss");
        }
        var area = new Rectangle(0,0,800,480);
        using (var frame = (CaptureFrame)Activator.CreateInstance(typeof(CaptureFrame), Flags, null,
            new object[] { area, new Bitmap(800,480) }, null))
        using (var form = new SelectionOverlay(frame, area, true))
        {
            IntPtr handle = form.Handle;
            Action<Keys> key = k => typeof(SelectionOverlay).GetMethod("ProcessCmdKey", Flags)
                .Invoke(form,new object[] { new Message(), Keys.Control | k });
            var a = new Point(40,40);
            Mouse(form,"Down",a); Mouse(form,"Up",new Point(420,260));
            var model = (SelectionEditor)typeof(SelectionOverlay).GetField("editor", Flags).GetValue(form);
            model.SetText(new Rectangle(60,80,200,40),"Пример",Color.Red,false,24);
            model.Tool = AnnotationTool.Cover;
            model.Begin(new Point(120,140)); model.Finish(new Point(190,180));
            Mouse(form,"Down",Point.Empty); Mouse(form,"Up",Point.Empty);
            key(Keys.Z);
            Check(form.Selection.Location == a && model.TextAt(new Point(70,90)) == "Пример","Restore frame with text");
            using (var result=form.CreateResult()) Check(result.GetPixel(95,110).ToArgb()==Color.Black.ToArgb(),"Restore cover");
            key(Keys.Y); Check(form.Selection.IsEmpty,"Redo outside click");
            Mouse(form,"Down",new Point(15,15)); Mouse(form,"Up",new Point(500,350));
            key(Keys.Z); key(Keys.Z); key(Keys.Y); key(Keys.Y);
            Check(form.Selection.Left==15,"Redo mark then reselect");
            key(Keys.Z);
            model.SetText(new Rectangle(65,150,200,40),"Новая",Color.Blue,false);
            key(Keys.Y);
            Check(form.Selection.Location==a,"Discard replaced redo branch");
        }
        Rectangle monitor = Screen.FromPoint(Cursor.Position).Bounds;
        var placement = ScrollProgress.Place(monitor, new [] {monitor, new Rectangle(-900,-500,900,1200)},new Size(430,54));
        Check(!monitor.IntersectsWith(new Rectangle(placement,new Size(430,54))), "Progress outside capture");
        using (var frame = CaptureFrame.FromImage(new Bitmap(450,monitor.Height+1700)))
        using (var form = new SelectionOverlay(frame,monitor,true))
        {
            IntPtr handle = form.Handle;
            form.EditWholeImage();
            typeof(SelectionOverlay).GetMethod("OnMouseWheel",Flags).Invoke(form,
                new object[]{new MouseEventArgs(MouseButtons.None,0,20,20,-120)});
            Check(form.Top == monitor.Top-240 && form.Selection.Height == monitor.Height+1700,"Scroll tall editor");
            Check(monitor.Contains(form.Controls.OfType<SelectionToolbar>().Single().RectangleToScreen(
                form.Controls.OfType<SelectionToolbar>().Single().ClientRectangle)), "Tall toolbar accessible");
        }
        var sample = new Bitmap(640,320);
        using (var g = Graphics.FromImage(sample)) { g.Clear(Color.Teal); g.FillRectangle(Brushes.DarkSlateGray,100,0,50,320); }
        using (var frame = CaptureFrame.FromImage(sample))
        using (var form = new SelectionOverlay(frame, Screen.PrimaryScreen.Bounds, true))
        {
            form.EditWholeImage();
            // Exercise the real controls without covering the user's desktop.
            IntPtr handle = form.Handle;
            var items = form.Controls.OfType<SelectionToolbar>().Single().Items;
            Check(items["select"] == null && items["pen"].Bounds.X == items["marker"].Bounds.X &&
                items["pen"].Bounds.Bottom <= items["marker"].Bounds.Top, "Tool columns");
            items["text"].PerformClick();
            Point a = frame.OriginalArea.Location + new Size(25,35);
            Point b = a + new Size(170,60);
            Mouse(form, "Down", a);
            Mouse(form, "Move", b);
            using (var pixels = new Bitmap(180,70))
            using (var g = Graphics.FromImage(pixels))
            {
                g.TranslateTransform(5-a.X,5-a.Y);
                typeof(SelectionOverlay).GetMethod("OnPaint", Flags).Invoke(form, new object[]{new PaintEventArgs(g, new Rectangle(a.X-5,a.Y-5,180,70))});
                foreach (var point in new[]{new Point(5,30),new Point(174,30),new Point(55,5),new Point(55,64)})
                    Check(pixels.GetPixel(point.X,point.Y).ToArgb()==Color.DeepSkyBlue.ToArgb(),"Missing text frame edge "+point);
            }
            Mouse(form, "Up", b);
            var input = form.Controls.OfType<TextBox>().Single();
            Check(input.Bounds == new Rectangle(a, new Size(170,60)) && input.ForeColor == Color.White,"Input size and ink");
            foreach (char letter in "Пример")
            {
                input.AppendText(letter.ToString());
                Check(input.Font.GetHeight() > 0, "Invalid font after typing");
            }
            input.Update();
            Check(input.Font.Size == 20 && items["width"].Text == "20 px", "Default text size");
            using (var patch = new Bitmap(170,60))
            using (var g = Graphics.FromImage(patch))
            {
                input.GetType().GetMethod("OnPaint", Flags).Invoke(input, new object[]{new PaintEventArgs(g, input.ClientRectangle)});
                Check(patch.GetPixel(10,50).G >= 100 && patch.GetPixel(10,50).G <= 102 && patch.GetPixel(90,50).G < 85, "Caption background blend");
                Prefs.Current.TextTransparency=100;
                input.GetType().GetMethod("OnPaint", Flags).Invoke(input, new object[]{new PaintEventArgs(g, input.ClientRectangle)});
                Check(patch.GetPixel(10,50).ToArgb()==Color.Teal.ToArgb(),"Transparent input");
                Prefs.Current.TextTransparency=70;
            }
            var width = (ToolStripDropDownButton)items["width"];
            typeof(ToolStripDropDownItem).GetMethod("OnDropDownShow", Flags).Invoke(width, new object[] { EventArgs.Empty });
            width.DropDownItems.Cast<ToolStripItem>().Single(i => i.Text == "24 px").PerformClick();
            Check(input.Font.Size == 24, "Manual caption size");
            typeof(Control).GetMethod("OnKeyDown", Flags).Invoke(input, new object[] { new KeyEventArgs(Keys.Enter) });
            Check(!form.Controls.OfType<TextBox>().Any(), "Apply inline");
            Point grab = a + new Size(15,15);
            Point dest = grab + new Size(250,120);
            Mouse(form, "Down", grab);
            for (int i = 1; i <= 25; i++) Mouse(form, "Move", grab + new Size(i*10,i*4));
            Mouse(form, "Up", dest);
            var editor = (SelectionEditor)typeof(SelectionOverlay).GetField("editor", Flags).GetValue(form);
            Check(editor.TextAt(grab) == null && editor.TextAt(dest) == "Пример", "Direct drag");
            Mouse(form, "Down", dest, 2);
            input = form.Controls.OfType<TextBox>().Single();
            Check(input.Font.Size == 24, "Retain size on edit");
            input.Text = "Другая строка";
            typeof(Control).GetMethod("OnKeyDown", Flags).Invoke(input, new object[] { new KeyEventArgs(Keys.Escape) });
            Check(editor.TextAt(dest) == "Пример" && form.DialogResult == DialogResult.None,"Cancel edit");
            form.Close();
        }
        Console.WriteLine("Inline text and toolbar checks passed");
    }
}
