using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

// VP8L literal-only stream for opaque screenshots. No native codec dependency.
// https://developers.google.com/speed/webp/docs/webp_lossless_bitstream_specification
internal sealed class WebpWriter
{
    private readonly Stream output;
    private int bits, count;
    private WebpWriter(Stream stream) { output = stream; }

    private void Put(int value, int length)
    {
        bits |= value << count;
        count += length;
        while (count >= 8)
        {
            output.WriteByte((byte)bits);
            count -= 8;
            bits >>= 8;
        }
    }

    private void LiteralTree(bool green)
    {
        Put(0, 1);
        Put(8, 4);
        for (int i = 0; i < 12; i++)
            Put(i == 2 || i == 11 ? 1 : 0, 3);
        Put(0, 1);
        for (int i = 0; i < 256; i++) Put(1, 1);
        if (green) Put(0, 24);
    }

    public static void Save(Bitmap image, Stream stream)
    {
        if (image.Width > 16384 || image.Height > 16384)
            throw new IOException("Размер WebP превышает 16384 пикселя.");
        var writer = new BinaryWriter(stream, System.Text.Encoding.ASCII, true);
        writer.Write("RIFF".ToCharArray());
        writer.Write(0);
        writer.Write("WEBPVP8L".ToCharArray());
        writer.Write(0);
        writer.Write((byte)0x2f);
        writer.Write((image.Width - 1) | ((image.Height - 1) << 14));
        var encoder = new WebpWriter(stream);
        encoder.Put(0, 3);
        encoder.LiteralTree(true);
        encoder.LiteralTree(false);
        encoder.LiteralTree(false);
        encoder.Put(5, 3);
        encoder.Put(255, 8);
        encoder.Put(1, 4);
        var reverse = new byte[256];
        for (int i = 1; i < 256; i++)
            reverse[i] = (byte)((reverse[i >> 1] >> 1) | ((i & 1) << 7));
        BitmapData data = image.LockBits(new Rectangle(Point.Empty, image.Size), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            byte[] row = new byte[data.Width * 3];
            for (int y = 0; y < data.Height; y++)
            {
                Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), row, 0, row.Length);
                for (int x = 0; x < row.Length; x += 3)
                {
                    encoder.Put(reverse[row[x + 1]], 8);
                    encoder.Put(reverse[row[x + 2]], 8);
                    encoder.Put(reverse[row[x]], 8);
                }
            }
        }
        finally { image.UnlockBits(data); }
        if (encoder.count != 0) encoder.Put(0, 8 - encoder.count);
        int size = checked((int)stream.Position - 20);
        if ((size & 1) != 0) stream.WriteByte(0);
        long end = stream.Position;
        stream.Position = 4;
        writer.Write((int)end - 8);
        stream.Position = 16;
        writer.Write(size);
        stream.Position = end;
        writer.Dispose();
    }
}
