using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Windows.Forms;

internal static class ScreenshotPng
{
    public static bool Prompt(Bitmap image, IWin32Window owner)
    {
        using (var dialog = new SaveFileDialog
        {
            Title = "Сохранить снимок", RestoreDirectory = true,
            Filter = "PNG|*.png|JPEG|*.jpg|WebP|*.webp", AddExtension = true,
            FileName = "Snip_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"),
            FilterIndex = Prefs.Format == "WebP" ? 3 : Prefs.Format == "JPG" ? 2 : 1
        })
        {
            if (dialog.ShowDialog(owner) != DialogResult.OK) return false;
            string extension = Path.GetExtension(dialog.FileName).ToLowerInvariant();
            if (extension != ".jpg" && extension != ".jpeg" && extension != ".png" && extension != ".webp")
                throw new IOException("Выбери PNG, JPG или WebP.");
            Save(image, dialog.FileName, extension == ".png" ? "PNG" : extension == ".webp" ? "WebP" : "JPG");
            return true;
        }
    }

    public static void Save(Bitmap image, string path, string format = "PNG")
    {
        string temporary = Path.Combine(Path.GetDirectoryName(path), ".snipdesk-" + Guid.NewGuid().ToString("N") + ".tmp");
        bool overwrite = File.Exists(path);
        bool created = false;
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                if (format == "WebP") WebpWriter.Save(image, stream);
                else image.Save(stream, format == "JPG" ? ImageFormat.Jpeg : ImageFormat.Png);
            }

            if (overwrite)
                File.Replace(temporary, path, null);
            else
                File.Move(temporary, path);
            created = false;
        }
        finally
        {
            if (created)
            {
                try { File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
