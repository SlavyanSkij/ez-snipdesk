using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

// Each seam is inside the moving part of two consecutive viewports. Keep the
// first header and the last footer, replacing only the uncommitted tail.
internal sealed class ScrollJoiner : IDisposable
{
    private const int MaxPixels = 24 * 1024 * 1024, MaxHeight = 16000;
    private const int Columns = 12, Samples = 8;
    private readonly List<Bitmap> strips = new List<Bitmap>();
    private Bitmap last;
    private int[] signature;
    private int firstRow;
    internal int Height { get; private set; }

    internal ScrollJoiner(Bitmap first)
    {
        if (first == null || first.Width < 8 || first.Height < 24)
            throw new InvalidOperationException("Выдели область прокрутки побольше.");
        CheckSize(first.Width, first.Height);
        signature = Rows(first);
        last = (Bitmap)first.Clone();
        Height = first.Height;
    }

    private static void CheckSize(int width, int height)
    {
        if (height > MaxHeight || (long)width * height > MaxPixels)
            throw new InvalidOperationException("Достигнут предел размера длинного снимка. Начни следующую часть.");
    }

    internal bool Append(Bitmap next)
    {
        if (last == null) throw new ObjectDisposedException("ScrollJoiner");
        if (next == null || next.Size != last.Size)
            throw new InvalidOperationException("Размер области изменился. Начни новый снимок.");
        int[] rows = Rows(next);
        int seam;
        int shift = Match(signature, rows, last.Height, firstRow, out seam);
        if (shift == 0) return false;
        CheckSize(last.Width, Height + shift);
        if (strips.Count >= 1000)
            throw new InvalidOperationException("Достигнут предел числа кадров. Начни следующую часть.");

        // Allocate everything before mutating state so a failed append is recoverable.
        Bitmap tail = (Bitmap)next.Clone();
        try
        {
            strips.Add(last.Clone(new Rectangle(0, firstRow, last.Width,
                seam + shift - firstRow), last.PixelFormat));
        }
        catch { tail.Dispose(); throw; }
        last.Dispose();
        last = tail;
        firstRow = seam;
        Height += shift;
        signature = rows;
        return true;
    }

    internal Bitmap Finish()
    {
        if (last == null) throw new ObjectDisposedException("ScrollJoiner");
        var image = new Bitmap(last.Width, Height, PixelFormat.Format32bppArgb);
        try
        {
            using (var g = Graphics.FromImage(image))
            {
                g.CompositingMode = CompositingMode.SourceCopy;
                int y = 0;
                foreach (var strip in strips)
                {
                    g.DrawImageUnscaled(strip, 0, y);
                    y += strip.Height;
                }
                g.SetClip(new Rectangle(0, y, image.Width, image.Height - y));
                g.DrawImageUnscaled(last, 0, y - firstRow);
            }
            return image;
        }
        catch { image.Dispose(); throw; }
    }

    public void Dispose()
    {
        foreach (var strip in strips) strip.Dispose();
        strips.Clear();
        if (last != null) last.Dispose();
        last = null;
        signature = null;
    }

    // Independent horizontal blocks let a small animated widget change without
    // invalidating every row. Ignore the outer 2% (borders and scroll bars).
    private static int[] Rows(Bitmap image)
    {
        int[] rows = new int[Columns * image.Height], row = new int[image.Width];
        int[] xs = new int[Columns * Samples];
        int edge = image.Width / 50;
        for (int i = 0; i < xs.Length; i++)
            xs[i] = edge + (int)((long)(image.Width - 2 * edge) * (2 * i + 1) / (2 * xs.Length));
        BitmapData data = image.LockBits(new Rectangle(Point.Empty, image.Size),
            ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (int y = 0; y < image.Height; y++)
            {
                Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), row, 0, row.Length);
                for (int x = 0; x < Columns; x++)
                {
                    int hash = 17;
                    for (int j = 0; j < Samples; j++)
                        hash = unchecked(hash * 31 + row[xs[x * Samples + j]]);
                    rows[y * Columns + x] = hash;
                }
            }
        }
        finally { image.UnlockBits(data); }
        return rows;
    }

    private static int Match(int[] a, int[] b, int height, int firstRow, out int seam)
    {
        seam = 0;
        int top = height, bottom = 0, changed = 0, broadTop = height, broadBottom = 0;
        for (int y = 0; y < height; y++)
        {
            int different = 0;
            for (int i = y * Columns; i < (y + 1) * Columns; i++)
                if (a[i] != b[i]) different++;
            if (different == 0) continue;
            top = Math.Min(top, y);
            bottom = y + 1;
            changed += different;
            if (different >= 3)
            {
                broadTop = Math.Min(broadTop, y);
                broadBottom = y + 1;
            }
        }
        if (changed <= Math.Max(2, height / 20) || bottom - top < Math.Max(5, height / 20) ||
            (changed <= height / 3 && bottom - top < height / 5))
            return 0;

        int minimum = Math.Max(6, height / 8);
        // A blinking icon above the page must not extend the moving viewport.
        if (broadBottom - broadTop > height / 2)
        {
            top = broadTop;
            bottom = broadBottom;
        }
        int best = 0, support = 0, runner = 0, exact = 0;
        for (int d = 1; d <= bottom - top - minimum; d++)
        {
            int votes = 0, misses = 0, lines = 0, start = height, end = 0;
            for (int y = top; y < bottom - d; y++)
            {
                int hits = 0;
                for (int x = 0; x < Columns; x++)
                {
                    int pos = y * Columns + x;
                    int from = pos + d * Columns;
                    // Fixed side panels and blank backgrounds do not vote.
                    if (a[pos] == b[pos] && a[from] == b[from]) continue;
                    if (a[from] == b[pos]) hits++;
                    else misses++;
                }
                if (hits == 0) continue;
                start = Math.Min(start, y);
                end = y;
                lines++;
                votes += hits;
            }
            if (votes < 8 || misses * 3 > votes || lines < 4 ||
                end - start < minimum / 2 || end + d <= firstRow) continue;
            // An exact second offset, even with less overlap, can be a whole
            // repeated block. Weight disagreements when only the labels differ.
            if (misses == 0) exact++;
            int score = votes - 2 * misses;
            if (score > support)
            {
                runner = support;
                support = score;
                best = d;
                seam = Math.Max(firstRow + 1 - d, (start + end) / 2);
            }
            else runner = Math.Max(runner, score);
        }
        if (best == 0)
            throw new InvalidOperationException("Не удалось совместить кадры. Прокручивай вниз меньшими шагами.");
        if (exact > 1 || runner * 5 >= support * 4)
            throw new InvalidOperationException("Найдено несколько похожих участков. Выбери область с более разным содержимым.");
        return best;
    }
}
