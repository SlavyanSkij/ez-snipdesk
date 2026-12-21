using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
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
            form.OptionsChanged += delegate
            {
                history.Trim();
                if (!Prefs.History)
                {
                    DismissNotice();
                    foreach (var shot in pendingShots) shot.Marks = shot.Original = null;
                    RefreshHistory();
                }
            };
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
        if (history.Items.Count > 0) historyMenu.DropDownItems.Add("Открыть историю…", null, delegate
        {
            if (capturing) return;
            using (var form = new HistoryForm(history) { Icon = icon })
            {
                capturing = true;
                try { form.ShowDialog(); }
                finally { capturing = false; }
                if (form.DialogResult == DialogResult.OK && form.Selected != null) ShotAction(form.Command,form.Selected);
            }
        });
        if (history.Items.Count >= 2)
            historyMenu.DropDownItems.Add("Склеить два последних кадра прокрутки", null,
                delegate { if (history.Items.Count >= 2) ShotAction("Склеить", history.Items[0]); });
        foreach (Shot item in history.Items.Take(5))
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

    private async void ShotAction(string command, Shot shot)
    {
        if (capturing || hotkeySettings != null || updateDialog != null) return;
        captureDelay.Stop();
        DismissNotice();
        if ((command == "Редактировать" || command == "Склеить") && !HasCapacity()) return;
        if (command == "Удалить") { history.Remove(shot); return; }
        capturing = true;
        try
        {
            if (command == "Распознать текст") { ReadText(shot); return; }
            if (command == "Закрепить") { new PinnedShot(await Task.Run(() => shot.Open())).Show(); return; }
            if (command == "Редактировать")
            {
                using (var frame = CaptureFrame.FromImage(await Task.Run(() => shot.OpenOriginal())))
                using (var overlay = new SelectionOverlay(frame, Screen.FromPoint(Cursor.Position).Bounds, true))
                {
                    overlay.EditWholeImage(shot.Marks);
                    if (overlay.ShowDialog() == DialogResult.OK)
                        CopyEdited(overlay);
                }
                return;
            }
            uint sequence = ClipboardPayload.GetClipboardSequenceNumber();
            if (command == "Копировать") { ++generation; retry.Cancel(); }
            Shot prior = command == "Склеить" && history.Items.Count >= 2 ? history.Items[1] : null;
            using (var image = await Task.Run(() => shot.Open()))
            {
                if (command == "Склеить")
                {
                    if (prior == null) return;
                    using (var first = await Task.Run(() => prior.Open()))
                        CopyImage(await Task.Run(() => Scrolling.Join(first, image)), null, sequence);
                }
                else if (command == "Копировать")
                {
                    if (!shot.IsPng) { ShowIssue("Ошибка PNG. Сохрани снимок в файл."); return; }
                    Deliver(shot, await Task.Run(() => new ClipboardPayload(image, shot.png)), sequence, null);
                }
                else
                {
                    if (await ScreenshotPng.PromptAsync(image, null)) pendingShots.Remove(shot);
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

    private bool HasCapacity()
    {
        if (inFlightBytes + savingBytes < 192L * 1024 * 1024 && pendingShots.Count + queued + preparing < 64 && pendingShots.Sum(x => (long)x.Length) < 192L * 1024 * 1024) return true;
        ShowIssue("Сначала дождись сохранения или разбери нескопированные снимки в трее.");
        return false;
    }

    private bool AllowExit()
    {
        if (capturing || preparing != 0 || queued != 0)
        {
            ShowIssue("Дождись завершения обработки снимков.");
            return false;
        }
        retry.Cancel();
        return pendingShots.Count == 0 || MessageBox.Show("В памяти остались снимки для восстановления. Закрыть программу и удалить их?",
            Brand.Name, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
    }

    private long inFlightBytes, savingBytes;
    private int generation, preparing;
    private bool closing;
    private Task preparation = Task.FromResult(0);

    private void CopyEdited(SelectionOverlay overlay)
    {
        Bitmap result = overlay.CreateResult();
        EditSource source = null;
        try { source = overlay.CaptureLayers(); }
        catch (Exception) { ShowIssue("Разметка сохранена только на изображении."); }
        CopyImage(result,source);
    }

    private async void CopyImage(Bitmap owned, EditSource source = null, uint? expectedSequence = null, bool visibleOnly = false)
    {
        int request = ++generation;
        retry.Cancel();
        uint sequence = expectedSequence ?? ClipboardPayload.GetClipboardSequenceNumber();
        DateTime time = DateTime.Now;
        int historyEpoch = history.Epoch;
        bool remember = Prefs.History, save = Prefs.AutoSave;
        string folder = Prefs.Folder, pattern = Prefs.Pattern, format = Prefs.Format;
        long cost = (long)owned.Width * owned.Height * (source == null ? 4 : 8);
        inFlightBytes += cost;
        preparing++;
        try
        {
            var work = PreparedShot.Queue(preparation, owned, Prefs.Notify, time, source);
            preparation = work.ContinueWith(delegate(Task<PreparedShot> completed) {}, TaskScheduler.Default);
            using (var job = await work)
            {
                if (closing) return;
                Shot shot = job.Shot;
                if (!Prefs.History || historyEpoch != history.Epoch) shot.Original = shot.Marks = null;
                if (save) QueueSave(shot,folder,pattern,format);
                if (remember && Prefs.History && historyEpoch == history.Epoch)
                {
                    try
                    {
                        history.Add(shot);
                        if (history.Items.Contains(shot)) shot.Status += "В истории";
                        else ShowIssue("Снимок превышает лимит истории.");
                    }
                    catch (Exception) { ShowIssue("Не удалось добавить снимок в историю."); }
                }
                if (visibleOnly && shot.Status.Length == 0) shot.Status = "Видимая часть окна";
                if (request != generation || job.Payload == null)
                {
                    Recover(shot, request != generation ? "Есть более новый снимок." : "Ошибка подготовки буфера.");
                    return;
                }
                Deliver(shot, job.Payload, sequence, job.Preview);
                job.Payload = null;
                job.Preview = null;
            }
        }
        catch (Exception) { if (!closing) ShowIssue("Ошибка обработки снимка. Проверь доступную память."); }
        finally { inFlightBytes -= cost; preparing--; }
    }

    private System.Threading.Tasks.Task saving = System.Threading.Tasks.Task.FromResult(0);
    private int queued;

    private void SaveCopy(Shot shot)
    {
        QueueSave(shot, Prefs.Folder, Prefs.Pattern, Prefs.Format);
    }

    private void QueueSave(Shot shot, string folder, string pattern, string format)
    {
        queued++;
        int length = shot.Length;
        savingBytes += length;
        DateTime time = shot.Created;
        shot.Status = "Запись…  ";
        var ui = System.Threading.SynchronizationContext.Current;
        saving = saving.ContinueWith(delegate(System.Threading.Tasks.Task previous)
        {
            bool saved = false;
            try
            {
                using (var image = format == "PNG" && shot.IsPng ? null : shot.Open())
                    Shot.Export(image, folder, pattern, format, time, shot.IsPng ? shot.png : null);
                saved = true;
            }
            catch (Exception) { saved = false; }
            if (ui != null) ui.Post(delegate
            {
                queued--;
                savingBytes -= length;
                if (closing) return;
                if (saved) shot.Status = shot.Status.Replace("Запись…", "Файл сохранён");
                else
                {
                    shot.SaveFailed = true;
                    shot.Status = "Ошибка записи";
                    Recover(shot, "Автосохранение не удалось.");
                }
            }, null);
        }, System.Threading.Tasks.TaskScheduler.Default);
    }
}
