using System;
using System.Drawing;
using System.IO;
using System.Drawing.Imaging;
using System.Windows.Forms;
using System.Reflection;
using System.Collections.Generic;

internal static class ShotTests
{
    static void Check(bool success, string reason) { if (!success) throw new Exception(reason); }

    [STAThread]
    static void Main(string[] args)
    {
        string directory = args[0];
        Prefs.Load(directory);
        Application.EnableVisualStyles();
        using (var image = new Bitmap(700,140))
        using (var graphics = Graphics.FromImage(image))
        using (var font = new Font("Arial",42))
        using (var png = new MemoryStream())
        {
            graphics.Clear(Color.White);
            graphics.DrawString("TEST 12345", font, Brushes.Black,20,20);
            graphics.Flush();
            if (Array.IndexOf(args, "-Ocr") >= 0)
                Check(LocalOcr.Read(image).GetAwaiter().GetResult().Contains("12345"), "OCR");
            image.Save(png, ImageFormat.Png);
            var shot = new Shot(png.ToArray(), image.Size);
            var history = new ShotHistory();
            history.Add(shot);
            Check(history.Items.Count == 0, "Default privacy");
            Prefs.Current.History = true;
            Prefs.Current.Limit = 1;
            history.Add(shot);
            history.Add(shot);
            Check(history.Items.Count == 1, "Limit");
            Prefs.Current.History = false;
            history.Trim();
            Check(history.Items.Count == 0, "Clear history");
            using (var notice = new ShotNotice(shot, delegate {}, image))
            using (var preview = new Bitmap(400, 140))
            {
                notice.Show();
                Application.DoEvents();
                notice.DrawToBitmap(preview, notice.ClientRectangle);
                preview.Save(Path.Combine(directory, "notice.png"));
            }
            DateTime now = DateTime.Now;
            foreach (string format in new[] {"PNG", "JPG", "WebP"})
            {
                string one = Shot.Export(image, directory, "shot", format, now);
                string two = Shot.Export(image, directory, "shot", format, now);
                Check(one != two && File.Exists(one) && File.Exists(two), "Overwrite");
                if (format != "WebP")
                    using (var file = Image.FromFile(one)) Check(image.Size == file.Size, "Size");
            }
            bool rejected = false;
            try { Shot.Export(image, directory, "../bad", "PNG", now); }
            catch (IOException) { rejected = true; }
            Check(rejected, "Unsafe name");
            using (var frame = CaptureFrame.FromImage(shot.Open()))
            using (var overlay = new SelectionOverlay(frame, Screen.PrimaryScreen.Bounds, false))
            {
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                typeof(SelectionOverlay).GetField("selection", flags).SetValue(overlay, frame.OriginalArea);
                using (var result = overlay.CreateResult())
                    Check(result.Size == image.Size, "Single region");
            }
        }
        Console.WriteLine("Shot checks passed");
    }
}
