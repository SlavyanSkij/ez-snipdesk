using System;
using System.Drawing;
using System.Drawing.Imaging;

internal static class ScrollingTests
{
    private static Bitmap Frame(int top, int width, int height, PixelFormat format)
    {
        Bitmap image = new Bitmap(width, height, format);
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                image.SetPixel(x, y, Color.FromArgb(x, y + top, 123));
        return image;
    }

    private static void Reject(Bitmap a, Bitmap b)
    {
        try { using (Scrolling.Join(a, b)) { } }
        catch (InvalidOperationException) { return; }
        throw new Exception("Invalid join accepted.");
    }

    public static void Main()
    {
        using (Bitmap top = Frame(0, 17, 40, PixelFormat.Format24bppRgb))
        using (Bitmap mid = Frame(24, 17, 40, PixelFormat.Format32bppArgb))
        using (Bitmap end = Frame(60, 17, 40, PixelFormat.Format24bppRgb))
        using (Bitmap partial = Scrolling.Join(top, mid))
        using (Bitmap full = Scrolling.Join(partial, end))
        {
            if (full.Size != new Size(17, 100)) throw new Exception("Unexpected length.");
            for (int y = 0; y < 100; y++)
                for (int x = 0; x < 17; x++)
                    if (full.GetPixel(x, y).ToArgb() != Color.FromArgb(x, y, 123).ToArgb())
                        throw new Exception("Pixel mismatch at seam.");
            Reject(top, top);
            Reject(top, partial);
            Reject(top, end);
            Reject(mid, top);
            using (Bitmap narrow = new Bitmap(16, 40)) Reject(top, narrow);
            using (Bitmap smallOverlap = Frame(37, 17, 40, PixelFormat.Format32bppArgb))
                Reject(top, smallOverlap);
            mid.SetPixel(8, 8, Color.Red);
            Reject(top, mid);
        }
        using (Bitmap blank = new Bitmap(8, 60))
        using (Bitmap ambiguous = new Bitmap(8, 60))
        {
            ambiguous.SetPixel(0, 55, Color.Green);
            Reject(blank, ambiguous);
        }
        using (Bitmap tall = new Bitmap(2, 32767))
        using (Bitmap second = new Bitmap(2, 8)) Reject(tall, second);
        Console.WriteLine("Scrolling tests passed.");
    }
}
