using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal sealed partial class TrayApp
{
    private SettingsForm preferences;
    private ShotNotice notice;
    private readonly ShotHistory history = new ShotHistory();
    private readonly ToolStripMenuItem historyMenu = new ToolStripMenuItem("История");
    private ActiveShortcut activeShortcut;

    private sealed class ActiveShortcut : NativeWindow, IDisposable
    {
        private readonly Action capture;
        internal readonly bool Registered;
        [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);
        [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
        internal ActiveShortcut(Action action)
        {
            capture = action;
            CreateHandle(new CreateParams { Parent = new IntPtr(-3) });
            Registered = RegisterHotKey(Handle, 1, 0x4006, (uint)Keys.F8);
        }
        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x312 && message.WParam.ToInt32() == 1) capture();
            else base.WndProc(ref message);
        }
        public void Dispose()
        {
            if (Registered) UnregisterHotKey(Handle, 1);
            DestroyHandle();
        }
    }

    private void OpenSettings()
    {
        if (preferences != null) { preferences.Activate(); return; }
        if (capturing || updateDialog != null || hotkeySettings != null) return;
        captureDelay.Stop();
        RefreshScreens();
        using (var form = new SettingsForm(editorSetting, updateSetting, screenChoice, OpenHotkeySettings, OpenUpdateDialog))
        {
            preferences = form;
            form.OptionsChanged += history.Trim;
            form.Icon = icon;
            try { form.ShowDialog(); }
            finally { preferences = null; history.Trim(); DismissNotice(); }
        }
    }

    private void RefreshHistory()
    {
        historyMenu.Visible = Prefs.History;
        historyMenu.Enabled = history.Items.Count > 0;
        while (historyMenu.DropDownItems.Count > 0) historyMenu.DropDownItems[0].Dispose();
        if (history.Items.Count >= 2)
            historyMenu.DropDownItems.Add("Склеить два последних кадра прокрутки", null,
                delegate { ShotAction("Склеить", history.Items[0]); });
        foreach (Shot item in history.Items)
        {
            var entry = new ToolStripMenuItem(item.Label);
            foreach (string command in new[] { "Копировать", "Редактировать", "Распознать текст", "Сохранить", "Закрепить", "Удалить" })
                entry.DropDownItems.Add(command, null, delegate { ShotAction(command, item); });
            historyMenu.DropDownItems.Add(entry);
        }
    }

    private void DismissNotice()
    {
        if (notice != null) { notice.Close(); notice = null; }
    }

    private void ShotAction(string command, Shot shot)
    {
        if (capturing || hotkeySettings != null || updateDialog != null) return;
        captureDelay.Stop();
        DismissNotice();
        if (command == "Удалить") { history.Remove(shot); return; }
        capturing = true;
        try
        {
            if (command == "Распознать текст") { ReadText(shot); return; }
            if (command == "Закрепить") { new PinnedShot(shot.Open()).Show(); return; }
            if (command == "Редактировать")
            {
                using (var frame = CaptureFrame.FromImage(shot.Open()))
                using (var overlay = new SelectionOverlay(frame, Screen.FromPoint(Cursor.Position).Bounds, true))
                {
                    overlay.EditWholeImage();
                    if (overlay.ShowDialog() == DialogResult.OK)
                        using (var result = overlay.CreateResult()) CopyImage(result);
                }
                return;
            }
            using (var image = shot.Open())
            {
                if (command == "Склеить")
                {
                    using (var prior = history.Items[1].Open())
                    using (var joined = Scrolling.Join(prior, image)) CopyImage(joined);
                }
                else if (command == "Копировать")
                {
                    using (var png = new MemoryStream())
                        Clipboard.SetDataObject(CreateImageData(image, png), true, 10, 50);
                }
                else
                {
                    ScreenshotPng.Prompt(image, null);
                }
            }
        }
        catch (Exception ex) { ShowIssue("Не удалось обработать снимок. " + ex.Message); }
        finally { capturing = false; }
    }

    private void ReadText(Shot shot)
    {
        using (var dialog = new Form { Text = "Распознавание текста · EZ SnipDesk", Icon = icon,
            StartPosition = FormStartPosition.CenterScreen, ClientSize = new Size(600, 370),
            MinimumSize = new Size(410, 260), Padding = new Padding(16) })
        {
            var text = new TextBox { Multiline = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical,
                Text = "Распознавание на устройстве…", ReadOnly = true, AccessibleName = "Распознанный текст" };
            var hint = new Label { Dock = DockStyle.Top, Height = 44,
                Text = "Если запущен EZ Translator, выдели текст и нажми Ctrl+C дважды для перевода." };
            var copy = new Button { Dock = DockStyle.Bottom, Height = 40, Text = "Копировать текст", Enabled = false };
            copy.Click += delegate
            {
                if (text.TextLength == 0) return;
                try { Clipboard.SetText(text.Text); copy.Text = "Скопировано"; }
                catch (ExternalException) { copy.Text = "Буфер занят. Повторить"; }
            };
            dialog.Controls.AddRange(new Control[] { text, copy, hint });
            Prefs.Apply(dialog);
            dialog.Shown += async delegate
            {
                try
                {
                    string value = await System.Threading.Tasks.Task.Run(async delegate
                    {
                        using (var image = shot.Open()) return await LocalOcr.Read(image);
                    });
                    if (dialog.IsDisposed) return;
                    copy.Enabled = !string.IsNullOrWhiteSpace(value);
                    text.Text = copy.Enabled ? value : "Текст не найден. Попробуй выделить меньшую область.";
                    text.ReadOnly = !copy.Enabled;
                    text.Focus();
                    text.SelectAll();
                }
                catch (Exception ex)
                {
                    if (!dialog.IsDisposed) text.Text = ex is InvalidOperationException ? ex.Message :
                        "Распознавание недоступно. Проверь языковые компоненты Windows.";
                }
            };
            dialog.ShowDialog();
        }
    }

    private void CopyImage(Bitmap image)
    {
        Shot shot = null;
        using (var png = new MemoryStream())
        {
            Clipboard.SetDataObject(CreateImageData(image, png), true, 10, 50);
            if (Prefs.History || Prefs.Notify || Prefs.AutoSave) shot = new Shot(png.ToArray(), image.Size);
        }
        if (Prefs.Sound) System.Media.SystemSounds.Asterisk.Play();
        if (Prefs.History) history.Add(shot);
        if (Prefs.AutoSave) SaveCopy(shot);
        if (!Prefs.Notify) return;
        DismissNotice();
        notice = new ShotNotice(shot, ShotAction, image);
        notice.FormClosed += delegate { notice = null; };
        notice.Show();
    }

    private System.Threading.Tasks.Task saving = System.Threading.Tasks.Task.FromResult(0);
    private int queued;

    private void SaveCopy(Shot shot)
    {
        if (System.Threading.Interlocked.Increment(ref queued) > 4)
        {
            System.Threading.Interlocked.Decrement(ref queued);
            ShowIssue("Снимок в буфере. Очередь автосохранения заполнена, файл не записан.");
            return;
        }
        string folder = Prefs.Folder, pattern = Prefs.Pattern, format = Prefs.Format;
        DateTime time = DateTime.Now;
        var ui = System.Threading.SynchronizationContext.Current;
        saving = saving.ContinueWith(delegate(System.Threading.Tasks.Task previous)
        {
            try
            {
                using (var image = shot.Open()) Shot.Export(image, folder, pattern, format, time);
            }
            catch (Exception ex)
            {
                string message = "Снимок в буфере, но файл не сохранён. " + ex.Message;
                if (ui != null) ui.Post(delegate { if (tray.Visible) ShowIssue(message); }, null);
            }
            finally { System.Threading.Interlocked.Decrement(ref queued); }
        }, System.Threading.Tasks.TaskScheduler.Default);
    }
}
