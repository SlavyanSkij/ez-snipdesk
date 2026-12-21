using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class HistoryForm : Form
{
    private readonly ShotHistory history;
    private readonly ListBox list = new ListBox {
        Dock = DockStyle.Fill, DrawMode = DrawMode.OwnerDrawFixed, IntegralHeight = false,
        BorderStyle = BorderStyle.None, AccessibleName = "Снимки от новых к старым"
    };
    private readonly FlowLayoutPanel actions = new FlowLayoutPanel {
        Dock = DockStyle.Right, Width = 210, FlowDirection = FlowDirection.TopDown,
        AutoScroll = true, WrapContents = false, Padding = new Padding(12, 0, 0, 0)
    };
    private readonly Label summary = new Label { Dock = DockStyle.Top, Height = 40 };
    private readonly Font body = new Font("Segoe UI", 10);
    private readonly Font heading = new Font("Segoe UI", 13, FontStyle.Bold);
    private readonly Dictionary<Shot, Bitmap> previews = new Dictionary<Shot, Bitmap>();
    private readonly Timer refresh = new Timer { Interval = 1000 };
    private bool loading;
    internal string Command { get; private set; }
    internal Shot Selected { get; private set; }

    internal HistoryForm(ShotHistory history)
    {
        this.history = history;
        Text = "История · EZ SnipDesk";
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = body;
        summary.Font = heading;
        Padding = new Padding(16);
        ClientSize = new Size(714, 524);
        MinimumSize = new Size(600, 360);
        Controls.AddRange(new Control[] { list, actions, summary });
        foreach (var command in new[] { "Копировать", "Редактировать", "Сохранить", "Закрепить",
            "Распознать текст", "Склеить", "Удалить", "Очистить историю" })
        {
            var button = new Button {
                Text = command == "Склеить" ? "Склеить два последних" : command, Tag = command,
                Width = 174, Height = 38, Margin = new Padding(2, command == "Удалить" ? 16 : 2, 0, 5)
            };
            button.Click += delegate { RunCommand(command); };
            actions.Controls.Add(button);
        }
        Prefs.Apply(this);
        list.BackColor = Prefs.Surface;
        actions.Controls[0].ForeColor = Prefs.Accent;
        list.DrawItem += DrawRow;
        list.MouseDoubleClick += delegate(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && list.IndexFromPoint(e.Location) >= 0)
                RunCommand("Редактировать");
        };
        list.KeyDown += delegate(object sender, KeyEventArgs e)
        {
            string command = e.KeyData == Keys.Enter ? "Редактировать" :
                e.KeyData == Keys.Delete ? "Удалить" :
                e.KeyData == (Keys.Control | Keys.C) ? "Копировать" :
                e.KeyData == (Keys.Control | Keys.S) ? "Сохранить" : null;
            if (command == null) return;
            e.SuppressKeyPress = true;
            RunCommand(command);
        };
        KeyPreview = true;
        KeyDown += delegate(object sender, KeyEventArgs e) { if (e.KeyCode == Keys.Escape) Close(); };
        Shown += delegate
        {
            list.ItemHeight = RowHeight(DeviceDpi);
            RefreshList();
            list.Focus();
            refresh.Start();
        };
        refresh.Tick += delegate
        {
            if (!list.Items.Cast<Shot>().SequenceEqual(history.Items)) RefreshList();
        };
        FormClosed += delegate { refresh.Stop(); };
    }

    // Win32 owner-drawn list rows are limited to 255 physical pixels.
    private static int RowHeight(int dpi) { return Math.Min(255, dpi); }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        list.ItemHeight = RowHeight(e.DeviceDpiNew);
        list.Invalidate();
    }

    private void RunCommand(string command)
    {
        if (command == "Очистить историю")
        {
            if (MessageBox.Show(this, "Удалить все снимки из истории? Сохранённые отдельно файлы останутся.",
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
            {
                history.Clear();
                RefreshList();
            }
            return;
        }
        var shot = list.SelectedItem as Shot;
        if (shot == null || !history.Items.Contains(shot) ||
            command == "Склеить" && !list.Items.Cast<Shot>().Take(2).SequenceEqual(history.Items.Take(2)))
        {
            RefreshList();
            return;
        }
        if (command == "Удалить")
        {
            history.Remove(shot);
            RefreshList();
            list.Focus();
            return;
        }
        if (command == "Склеить" && history.Items.Count < 2) return;
        Selected = command == "Склеить" ? history.Items[0] : shot;
        Command = command;
        DialogResult = DialogResult.OK;
    }

    private void RefreshList()
    {
        var current = list.SelectedItem as Shot;
        int index = Math.Max(0, list.SelectedIndex);
        list.BeginUpdate();
        try
        {
            list.Items.Clear();
            foreach (var shot in history.Items) list.Items.Add(shot);
            int count = list.Items.Count;
            list.SelectedIndex = current != null && list.Items.Contains(current)
                ? list.Items.IndexOf(current) : Math.Min(index, count - 1);
            summary.Text = count == 0 ? "История пуста" :
                string.Format("Снимков в истории — {0}    ·    {1:N1} МиБ", count, history.Items.Sum(s => (long)s.Length) / 1048576.0);
            foreach (Control button in actions.Controls)
                button.Enabled = count >= ((string)button.Tag == "Склеить" ? 2 : 1);
        }
        finally { list.EndUpdate(); }
        foreach (var shot in previews.Keys.Where(s => !history.Items.Contains(s)).ToArray())
        {
            if (previews[shot] != null) previews[shot].Dispose();
            previews.Remove(shot);
        }
        LoadPreviews();
    }

    // Decode one flattened export at a time, never the editable source under a cover.
    private async void LoadPreviews()
    {
        if (loading) return;
        loading = true;
        try
        {
            while (!IsDisposed && Visible)
            {
                Shot shot = list.Items.Cast<Shot>().FirstOrDefault(s => !previews.ContainsKey(s));
                if (shot == null) break;
                Bitmap image = await Task.Run(() => Thumbnail(shot));
                if (IsDisposed || !Visible || !list.Items.Contains(shot))
                {
                    if (image != null) image.Dispose();
                    continue;
                }
                previews.Add(shot, image);
                list.Invalidate(list.GetItemRectangle(list.Items.IndexOf(shot)));
            }
        }
        finally { loading = false; }
    }

    private static Bitmap Thumbnail(Shot shot)
    {
        try
        {
            using (var stream = new MemoryStream(shot.png, false))
            using (var decoded = Image.FromStream(stream))
            {
                double ratio = Math.Min(256.0 / decoded.Width, 144.0 / decoded.Height);
                return new Bitmap(decoded, Math.Max(1, (int)(decoded.Width * ratio)), Math.Max(1, (int)(decoded.Height * ratio)));
            }
        }
        catch (ArgumentException) { return null; }
        catch (OutOfMemoryException) { return null; }
        catch (System.Runtime.InteropServices.ExternalException) { return null; }
    }

    private void DrawRow(object sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= list.Items.Count) return;
        Shot shot = (Shot)list.Items[e.Index];
        e.DrawBackground();
        int h = e.Bounds.Height, gap = h / 8;
        Rectangle box = new Rectangle(e.Bounds.Left + gap, e.Bounds.Top + gap, h * 4 / 3, h - gap * 2);
        Bitmap preview;
        if (previews.TryGetValue(shot, out preview) && preview != null)
        {
            double ratio = Math.Min((double)box.Width / preview.Width, (double)box.Height / preview.Height);
            int w = Math.Max(1, (int)(preview.Width * ratio)), height = Math.Max(1, (int)(preview.Height * ratio));
            e.Graphics.DrawImage(preview, box.X + (box.Width - w) / 2, box.Y + (box.Height - height) / 2, w, height);
        }
        int x = box.Right + gap;
        var text = new Rectangle(x, box.Y, Math.Max(1, e.Bounds.Right - x - gap), box.Height / 2);
        const TextFormatFlags flags = TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
        TextRenderer.DrawText(e.Graphics, shot.Created.ToLocalTime().ToString("dd.MM.yyyy   HH:mm:ss"),
            body, text, e.ForeColor, flags | TextFormatFlags.Bottom);
        text.Y += text.Height;
        TextRenderer.DrawText(e.Graphics, shot.Size.Width + " × " + shot.Size.Height + " пикс.",
            body, text, e.ForeColor, flags | TextFormatFlags.Top);
        e.DrawFocusRectangle();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            refresh.Dispose();
            foreach (Bitmap image in previews.Values) if (image != null) image.Dispose();
            previews.Clear();
        }
        base.Dispose(disposing);
        if (disposing) { body.Dispose(); heading.Dispose(); }
    }
}
