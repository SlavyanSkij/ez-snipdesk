using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Threading.Tasks;

internal sealed class EditSource : IDisposable
{
    internal Bitmap Image;
    internal bool HasCover;
    internal byte[] Marks;

    internal void Attach(Shot shot)
    {
        using (var buffer = new MemoryStream())
        {
            Image.Save(buffer, ImageFormat.Png);
            shot.Original = buffer.ToArray();
            shot.HasCover = HasCover;
            shot.Marks = Marks;
        }
    }

    public void Dispose() { Image.Dispose(); }
}

// Each job owns its input. Only the STA thread may publish the resulting handles.
internal sealed class PreparedShot : IDisposable
{
    internal Shot Shot;
    internal ClipboardPayload Payload;
    internal Bitmap Preview;

    internal static Task<PreparedShot> Queue(Task previous, Bitmap owned, bool preview, DateTime time, EditSource source = null)
    {
        return previous.ContinueWith(delegate(Task ignored)
        {
            using (source)
            using (owned)
            {
                var job = new PreparedShot();
                using (var stream = new MemoryStream())
                {
                    try { owned.Save(stream, ImageFormat.Png); }
                    catch (System.Runtime.InteropServices.ExternalException)
                    {
                        stream.SetLength(0);
                        owned.Save(stream, ImageFormat.Bmp);
                        job.Shot = new Shot(stream.ToArray(), owned.Size, time);
                        return job;
                    }
                    job.Shot = new Shot(stream.ToArray(), owned.Size, time);
                }
                if (source != null)
                {
                    try { source.Attach(job.Shot); }
                    catch (Exception) { job.Shot.Status = "Без слоёв"; }
                }
                try { job.Payload = new ClipboardPayload(owned, job.Shot.png); }
                catch (Exception) { /* The PNG is still usable for recovery and file export. */ }
                if (preview)
                {
                    double ratio = Math.Min(156.0 / owned.Width, 108.0 / owned.Height);
                    try { job.Preview = new Bitmap(owned, Math.Max(1,(int)(owned.Width * ratio)), Math.Max(1,(int)(owned.Height * ratio))); }
                    catch (Exception) { /* Preview is optional. */ }
                }
                return job;
            }
        }, TaskScheduler.Default);
    }

    public void Dispose()
    {
        if (Payload != null) Payload.Dispose();
        if (Preview != null) Preview.Dispose();
        Preview = null;
        Payload = null;
    }
}
