using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Windows.Forms;

internal sealed class Shot
{
    private readonly byte[] png;
    public readonly string Label;
    public int Length { get { return png.Length; } }
    public Shot(byte[] bytes, Size size)
    {
        png = bytes;
        Label = DateTime.Now.ToString("HH:mm:ss") + "    " + size.Width + " × " + size.Height;
    }
    public Bitmap Open()
    {
        using (var stream = new MemoryStream(png, false))
        using (var decoded = new Bitmap(stream))
            return new Bitmap(decoded);
    }
    public override string ToString() { return Label; }

    public static string Export(Bitmap image, string folder, string pattern, string format, DateTime now)
    {
        string name = pattern.Replace("{date}", now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
            .Replace("{time}", now.ToString("HH-mm-ss", CultureInfo.InvariantCulture)).Trim();
        if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            name.TrimEnd('.', ' ').Length == 0)
            throw new IOException("Недопустимый шаблон имени.");
        string extension = format == "WebP" ? ".webp" : format == "JPG" ? ".jpg" : ".png";
        Directory.CreateDirectory(folder);
        string temporary = Path.Combine(folder, ".ez-" + Guid.NewGuid().ToString("N") + ".tmp");
        bool created = false;
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536))
            {
                created = true;
                if (format == "WebP") WebpWriter.Save(image, stream);
                else image.Save(stream, format == "JPG" ? ImageFormat.Jpeg : ImageFormat.Png);
            }
            for (int i = 0; i < 10000; i++)
            {
                string path = Path.Combine(folder, name + (i == 0 ? "" : " (" + i + ")") + extension);
                try { File.Move(temporary, path); created = false; return path; }
                catch (IOException) { if (!File.Exists(path)) throw; }
            }
            throw new IOException("Выбери другой шаблон имени.");
        }
        finally
        {
            if (created) File.Delete(temporary);
        }
    }
}

internal sealed class ShotHistory
{
    private readonly List<Shot> items = new List<Shot>();
    public IList<Shot> Items { get { return items.AsReadOnly(); } }
    public void Add(Shot shot) { items.Insert(0, shot); Trim(); }
    public void Remove(Shot shot) { items.Remove(shot); }
    public void Trim()
    {
        int bytes = 0, keep = 0;
        while (Prefs.History && keep < items.Count && keep < Prefs.Limit)
        {
            bytes += items[keep].Length;
            if (bytes > 128 * 1024 * 1024) break;
            keep++;
        }
        items.RemoveRange(keep, items.Count - keep);
    }
}

internal sealed class PinnedShot : Form
{
    private Point anchor;
    private double scale;
    public PinnedShot(Bitmap owned)
    {
        BackgroundImage = owned;
        BackgroundImageLayout = ImageLayout.Stretch;
        DoubleBuffered = true;
        FormBorderStyle = FormBorderStyle.None;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        Rectangle work = Screen.FromPoint(Cursor.Position).WorkingArea;
        scale = Math.Min(1, Math.Min(work.Width * .8 / owned.Width, work.Height * .8 / owned.Height));
        ClientSize = new Size(Math.Max(1, (int)(owned.Width * scale)), Math.Max(1, (int)(owned.Height * scale)));
        Location = new Point(work.Left + (work.Width - Width) / 2, work.Top + (work.Height - Height) / 2);
        Text = "Закреплённый снимок • Ctrl + колесо — прозрачность • Esc — закрыть";
        Cursor = Cursors.SizeAll;
        MouseDown += delegate(object sender, MouseEventArgs e) { anchor = e.Location; };
        MouseMove += delegate(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) Location = Cursor.Position - new Size(anchor);
        };
        MouseWheel += delegate(object sender, MouseEventArgs e)
        {
            if ((ModifierKeys & Keys.Control) != 0)
            {
                Opacity = Math.Max(.15, Math.Min(1, Opacity + Math.Sign(e.Delta) * .1));
                return;
            }
            double next = Math.Max(.01, Math.Min(Math.Min(8, 16000.0 / Math.Max(owned.Width, owned.Height)),
                scale * Math.Pow(1.12, e.Delta / 120.0)));
            Bounds = new Rectangle(Left + e.X - (int)(e.X * next / scale), Top + e.Y - (int)(e.Y * next / scale),
                Math.Max(1, (int)(owned.Width * next)), Math.Max(1, (int)(owned.Height * next)));
            scale = next;
        };
        KeyDown += delegate(object sender, KeyEventArgs e) { if (e.KeyCode == Keys.Escape) Close(); };
        MouseClick += delegate(object sender, MouseEventArgs e) { if (e.Button == MouseButtons.Right) Close(); };
        FormClosed += delegate { BackgroundImage = null; owned.Dispose(); };
    }
}

internal sealed class ShotNotice : Form
{
    private readonly Font regular = new Font("Segoe UI", 9);
    private readonly Font strong = new Font("Segoe UI", 9, FontStyle.Bold);
    private readonly Timer timer = new Timer();
    private readonly System.Diagnostics.Stopwatch age = new System.Diagnostics.Stopwatch();
    protected override bool ShowWithoutActivation { get { return true; } }
    public ShotNotice(Shot shot, Action<string, Shot> action, Bitmap source)
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        ClientSize = new Size(398, 116);
        Font = regular;
        if (Prefs.Preview)
        {
            var preview = new PictureBox { Bounds = new Rectangle(12, 10, 78, 54), SizeMode = PictureBoxSizeMode.Zoom };
            double ratio = Math.Min(156.0 / source.Width, 108.0 / source.Height);
            preview.Image = new Bitmap(source, Math.Max(1,(int)(source.Width * ratio)), Math.Max(1,(int)(source.Height * ratio)));
            preview.Disposed += delegate { preview.Image.Dispose(); };
            Controls.Add(preview);
        }
        int x = Prefs.Preview ? 102 : 14;
        Controls.Add(new Label { Text = "Снимок скопирован", AutoSize = true, Location = new Point(x, 12), Font = strong });
        Controls.Add(new Label { Text = shot.Label, AutoSize = true, Location = new Point(x, 37) });
        var ocr = new Button { Text = "Текст", Bounds = new Rectangle(276, 10, 74, 30), AccessibleName = "Распознать текст" };
        ocr.Click += delegate { Close(); action("Распознать текст", shot); };
        Controls.Add(ocr);
        var close = new Button { Text = "×", Bounds = new Rectangle(354, 10, 32, 30) };
        close.Click += delegate { Close(); };
        Controls.Add(close);
        int left = 10;
        foreach (string command in new[] { "Редактировать", "Сохранить", "Закрепить" })
        {
            var button = new Button { Text = command, Bounds = new Rectangle(left, 72, 122, 34) };
            button.Click += delegate { Close(); action(command, shot); };
            Controls.Add(button);
            left += 128;
        }
        Prefs.Apply(this);
        bool animate = Prefs.Animations;
        if (animate) Opacity = .05;
        Shown += delegate
        {
            Rectangle work = Screen.FromPoint(Cursor.Position).WorkingArea;
            Location = new Point(work.Right - Width - 16, work.Bottom - Height - 16);
            age.Start();
            timer.Interval = animate ? 16 : 200;
            timer.Start();
        };
        timer.Tick += delegate
        {
            if (Bounds.Contains(Cursor.Position)) { age.Restart(); Opacity = 1; return; }
            long remaining = Prefs.Duration * 1000L - age.ElapsedMilliseconds;
            if (remaining <= 0) { Close(); return; }
            if (animate) Opacity = Math.Min(1, Math.Min(remaining / 180.0, Math.Max(Opacity, age.ElapsedMilliseconds / 160.0)));
            timer.Interval = animate && (remaining <= 380 || age.ElapsedMilliseconds < 180) ? 16 : 150;
        };
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing) timer.Dispose();
        base.Dispose(disposing);
        if (disposing) { regular.Dispose(); strong.Dispose(); }
    }
}
