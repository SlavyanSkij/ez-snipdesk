using System;
using System.Drawing;
using System.Drawing.Imaging;

internal static class ScrollJoinerTests
{
    private static Color Pixel(int x, int y)
    {
        return Color.FromArgb((x + y * 13) % 256, (y * 17 + x / 7) % 256, y / 16);
    }

    private static Bitmap Page(int offset, int period = 0)
    {
        var bitmap = new Bitmap(160, 180, PixelFormat.Format24bppRgb);
        for (int y = 0; y < bitmap.Height; y++)
        for (int x = 0; x < bitmap.Width; x++)
            bitmap.SetPixel(x, y, y < 24 ? Color.Navy : y >= 164 ? Color.Gray :
                Pixel(x, period == 0 ? y + offset : (y + offset) % period));
        return bitmap;
    }

    private static void Check(bool success, string reason)
    {
        if (!success) throw new Exception(reason);
    }

    private static void Reject(ScrollJoiner joiner, Bitmap frame)
    {
        int height = joiner.Height;
        try { joiner.Append(frame); }
        catch (InvalidOperationException)
        {
            Check(height == joiner.Height, "Length changed after failed match");
            return;
        }
        throw new Exception("Unsafe match accepted");
    }

    private static void Main()
    {
        using (var first = Page(0))
        using (var joiner = new ScrollJoiner(first))
        {
            Check(!joiner.Append(first), "Duplicate");
            foreach (int top in new[] { 45, 114, 139, 143 })
            using (var frame = Page(top))
            {
                Check(joiner.Append(frame), "Missed shift");
                Check(joiner.Height == top + first.Height, "Wrong shift");
                Check(!joiner.Append(frame), "End of page");
            }
            using (var backwards = Page(97)) Reject(joiner, backwards);
            using (var jump = Page(279)) Reject(joiner, jump);
            using (var resized = new Bitmap(144,180)) Reject(joiner, resized);
            using (var full = joiner.Finish())
            {
                for (int y = 0; y < full.Height; y++)
                for (int x = 0; x < full.Width; x++)
                {
                    var expected = y < 24 ? Color.Navy : y >= full.Height - 16 ? Color.Gray : Pixel(x,y);
                    Check(full.GetPixel(x,y).ToArgb() == expected.ToArgb(), "Seam at row " + y);
                }
            }
        }
        using (var first = Page(0, 18))
        using (var next = Page(42, 18))
        using (var joiner = new ScrollJoiner(first)) Reject(joiner,next);
        using (var first = Page(0, 80))
        using (var next = Page(85, 80))
        using (var joiner = new ScrollJoiner(first)) Reject(joiner,next);
        using (var document = new Bitmap(640, 1110, PixelFormat.Format24bppRgb))
        {
            using (var g = Graphics.FromImage(document))
            using (var font = new Font("Arial",14))
            {
                g.Clear(Color.White);
                for (int y = 0; y < document.Height; y += 25)
                    g.DrawString("Page " + y + " This is a sample page. Repeated text. " + y * 3,
                        font, Brushes.Black, 12, y);
            }
            using (var first = document.Clone(new Rectangle(0,0,640,980),document.PixelFormat))
            using (var next = document.Clone(new Rectangle(0,130,640,980),document.PixelFormat))
            using (var joiner = new ScrollJoiner(first))
                Check(joiner.Append(next) && joiner.Height == 1110, "Distinct labels in repeated rows");
        }
        using (var first = Page(0))
        using (var next = Page(65))
        using (var joiner = new ScrollJoiner(first))
        {
            using (var g = Graphics.FromImage(next))
            {
                g.FillRectangle(Brushes.Red,32,55,14,24);
                g.FillRectangle(Brushes.Red,20,1,6,12);
            }
            Check(joiner.Append(next) && joiner.Height == 245,"Small animation");
            using (var g = Graphics.FromImage(next)) g.FillRectangle(Brushes.Green,32,55,14,24);
            Check(!joiner.Append(next), "Small idle animation");
        }
        using (var tall = new Bitmap(8,16001))
        {
            bool failed = false;
            try { using (var extra = new ScrollJoiner(tall)) {} }
            catch (InvalidOperationException) { failed = true; }
            Check(failed, "Height cap");
        }
        Console.WriteLine("Scroll seams, duplicate, fixed panels, animation, ambiguous content and bounds passed.");
    }
}
