using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

internal static class Scrolling
{
    // At most 96 MiB of raw pixels for the result, excluding the two caller-owned frames.
    private const int MaxPixels = 24 * 1024 * 1024;

    internal static Bitmap Join(Bitmap previous, Bitmap next)
    {
        try { return JoinCore(previous, next); }
        catch (OutOfMemoryException error)
        {
            throw new InvalidOperationException("Не хватает памяти для склейки. Выбери область поменьше.", error);
        }
    }

    private static Bitmap JoinCore(Bitmap previous, Bitmap next)
    {
        if (previous == null || next == null || previous.Width != next.Width || previous.Height < next.Height)
            throw new InvalidOperationException("Снимай одну и ту же область. Сначала выбери верхний кадр, затем нижний.");
        int width = next.Width, height = next.Height;
        if (height < 4)
            throw new InvalidOperationException("Для склейки нужна область высотой хотя бы 4 пикселя.");
        if ((long)width * previous.Height >= MaxPixels || previous.Height >= 32767)
            throw TooLarge();

        int[] first = RowHashes(previous, previous.Height - height, height);
        int[] second = RowHashes(next, 0, height);
        int[] prefix = new int[height];
        for (int i = 1; i < height; i++)
            prefix[i] = Advance(second, prefix, prefix[i - 1], second[i]);

        // Longest prefix of the new frame matching the bottom of the previous one.
        int overlap = 0;
        foreach (int row in first)
            overlap = Advance(second, prefix, overlap, row);
        int minimum = Math.Max(2, (height + 9) / 10);
        if (overlap == height)
            throw new InvalidOperationException("Кадр уже есть внизу снимка. Прокрути страницу дальше.");
        if (overlap < minimum)
            throw new InvalidOperationException("Кадры не совпали. Оставь не менее 10% общей области, исключи неподвижные панели и курсор.");
        if (prefix[overlap - 1] >= minimum)
            throw new InvalidOperationException("Нашлось несколько совпадений. Выбери кадры с более заметным уникальным фрагментом.");

        int total = previous.Height + height - overlap;
        if (total > 32767 || (long)width * total > MaxPixels)
            throw TooLarge();

        VerifyPixels(previous, next, overlap);
        Bitmap result = new Bitmap(width, total, PixelFormat.Format32bppArgb);
        try
        {
            using (Graphics g = Graphics.FromImage(result))
            {
                g.CompositingMode = CompositingMode.SourceCopy;
                g.DrawImageUnscaled(previous, 0, 0);
                g.DrawImageUnscaled(next, 0, previous.Height - overlap);
            }
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    private static InvalidOperationException TooLarge()
    {
        return new InvalidOperationException("Снимок слишком большой. Ограничение — 32 767 строк и 25 165 824 пикселя. Начни новую часть.");
    }

    private static int Advance(int[] pattern, int[] prefix, int count, int row)
    {
        while (count > 0 && pattern[count] != row)
            count = prefix[count - 1];
        return count + (pattern[count] == row ? 1 : 0);
    }

    private static int[] RowHashes(Bitmap image, int top, int height)
    {
        int[] rows = new int[height];
        int[] pixels = new int[image.Width];
        BitmapData data = image.LockBits(new Rectangle(0, top, image.Width, height),
            ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (int y = 0; y < height; y++)
            {
                Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), pixels, 0, pixels.Length);
                int hash = 17;
                foreach (int pixel in pixels)
                    hash = unchecked(hash * 31 + pixel);
                rows[y] = hash;
            }
        }
        finally { image.UnlockBits(data); }
        return rows;
    }

    // Hashes locate candidate rows. Require an exact pixel match before discarding anything.
    private static void VerifyPixels(Bitmap first, Bitmap second, int overlap)
    {
        int[] left = new int[first.Width], right = new int[second.Width];
        BitmapData a = first.LockBits(new Rectangle(0, first.Height - overlap, first.Width, overlap),
            ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            BitmapData b = second.LockBits(new Rectangle(0, 0, second.Width, overlap),
                ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                for (int y = 0; y < overlap; y++)
                {
                    Marshal.Copy(IntPtr.Add(a.Scan0, y * a.Stride), left, 0, left.Length);
                    Marshal.Copy(IntPtr.Add(b.Scan0, y * b.Stride), right, 0, right.Length);
                    for (int x = 0; x < left.Length; x++)
                        if (left[x] != right[x])
                            throw new InvalidOperationException("Пиксели в общей области не совпадают. Пересними нижний кадр.");
                }
            }
            finally { second.UnlockBits(b); }
        }
        finally { first.UnlockBits(a); }
    }
}
