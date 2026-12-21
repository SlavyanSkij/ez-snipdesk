using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using Microsoft.Win32;

internal sealed class SettingsForm : Form
{
    private readonly ToolStripMenuItem editor, updates, screens;
    private readonly Action hotkeys, check;
    private readonly FlowLayoutPanel menu = Stack();
    private readonly FlowLayoutPanel pane = Stack();
    private readonly Timer fade = new Timer { Interval = 15 };
    private readonly Font heading;
    private readonly Font body = new Font("Segoe UI", 10);
    private readonly SettingsViewport content, navigation;
    private int page;
    private int ScalePx(int value) { return (int)Math.Round(value * DeviceDpi / 96.0); }

    private static FlowLayoutPanel Stack()
    {
        return new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = false };
    }

    public SettingsForm(ToolStripMenuItem editor, ToolStripMenuItem updates, ToolStripMenuItem screens,
        Action hotkeys, Action check)
    {
        this.editor = editor;
        this.updates = updates;
        this.screens = screens;
        this.hotkeys = hotkeys;
        this.check = check;
        Text = "Настройки · EZ SnipDesk";
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = body;
        heading = new Font(Font.FontFamily, 17, FontStyle.Bold);
        ClientSize = new Size(780, 600);
        MinimumSize = new Size(740, 520);
        StartPosition = FormStartPosition.CenterScreen;
        KeyPreview = true;
        KeyDown += delegate(object sender, KeyEventArgs e) { if (e.KeyCode == Keys.Escape) Close(); };
        navigation = new SettingsViewport(menu) { Dock = DockStyle.Left, Width = 220 };
        menu.Padding = new Padding(12, 21, 6, 12);
        content = new SettingsViewport(pane) { Dock = DockStyle.Fill };
        pane.Padding = new Padding(18, 12, 6, 18);
        Controls.Add(content);
        Controls.Add(navigation);
        string[] labels = { "Основные", "Захват", "Редактор", "Горячие клавиши", "Внешний вид",
            "Уведомления", "Сохранение", "История", "Обновления", "О программе" };
        foreach (string label in labels)
        {
            int index = menu.Controls.Count;
            Button tab = new Button { Text = label, TextAlign = ContentAlignment.MiddleLeft, Width = 170,
                Height = 36, Padding = new Padding(7, 0, 0, 0) };
            tab.Click += delegate { ShowPage(index); };
            menu.Controls.Add(tab);
        }
        Shown += delegate
        {
            ShowPage(0);
            if (Opacity < 1)
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                fade.Tick += delegate
                {
                    Opacity = Math.Min(1, .65 + clock.Elapsed.TotalMilliseconds / 450);
                    if (Opacity >= 1) fade.Stop();
                };
                fade.Start();
            }
        };
        if (Prefs.Animations) Opacity = .65;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) fade.Dispose();
        base.Dispose(disposing);
        if (disposing) { heading.Dispose(); body.Dispose(); }
    }

    private void PaintTheme()
    {
        Prefs.Apply(this);
        navigation.BackColor = menu.BackColor = Prefs.Surface;
        content.Invalidate();
        for (int i = 0; i < menu.Controls.Count; i++)
        {
            var tab = (Button)menu.Controls[i];
            tab.FlatAppearance.BorderSize = 0;
            tab.ForeColor = i == page ? Prefs.Accent : Prefs.Foreground;
            tab.BackColor = i == page ? Prefs.Background : Prefs.Surface;
        }
    }

    private void ShowPage(int index)
    {
        page = index;
        pane.SuspendLayout();
        while (pane.Controls.Count != 0) pane.Controls[0].Dispose();
        content.ScrollTo(0);
        var o = Prefs.Current;
        var title = Note(menu.Controls[index].Text);
        title.Font = heading;
        switch (index)
        {
            case 0:
                Note("После запуска программа остаётся в трее. Двойной щелчок по значку начинает выделение.");
                bool auto;
                if (TryStartup(null, out auto))
                {
                    var startup = Toggle("Запускать вместе с Windows", auto, null);
                    startup.Click += delegate
                    {
                        bool actual;
                        if (!TryStartup(startup.Checked, out actual)) startup.Checked = !startup.Checked;
                        else startup.Checked = actual;
                    };
                }
                Toggle("Звук после захвата", o.Sound, v => o.Sound = v);
                break;
            case 1:
                if (screens.DropDownItems.Count > 0)
                {
                    string[] names = new string[screens.DropDownItems.Count];
                    int selected = 0;
                    for (int i = 0; i < names.Length; i++)
                    {
                        var item = (ToolStripMenuItem)screens.DropDownItems[i];
                        names[i] = item.Text;
                        if (item.Checked) selected = i;
                    }
                    Choice("Для полного кадра", names, names[selected], v =>
                    {
                        int n = Array.IndexOf(names, v);
                        screens.DropDownItems[n].PerformClick();
                        foreach (ToolStripMenuItem item in screens.DropDownItems) item.Checked = item == screens.DropDownItems[n];
                    });
                }
                Toggle("Показывать лупу возле курсора", o.Magnifier, v => o.Magnifier = v);
                Toggle("Добавлять курсор в снимок", o.IncludeCursor, v => o.IncludeCursor = v);
                Toggle("Показывать подсказки при захвате", o.Hints, v => o.Hints = v);
                break;
            case 2:
                MenuToggle(editor, "Открывать редактор после выделения");
                Note("Когда редактор выключен, снимок сразу копируется в буфер. В редакторе нажми Enter для копирования или Esc для отмены.");
                Number("Прозрачность фона при вводе текста, %", o.TextTransparency, 0, 100, v => o.TextTransparency = v);
                Note("100% полностью показывает снимок под текстом. Фон поля не попадает в готовый снимок.");
                break;
            case 3:
                Note("Назначь сочетания для выделения, полного кадра и повтора последней области. Новые сочетания нужно сохранить в открывшемся окне.");
                Note("Ctrl+Shift+F8 снимает активное окно, если сочетание свободно.");
                Command("Настроить сочетания…", hotkeys);
                break;
            case 4:
                Choice("Тема приложения", new[] { "Системная", "Светлая", "Тёмная" }, o.Theme,
                    v => { o.Theme = v; PaintTheme(); });
                Toggle("Плавные переходы", o.Animations, v => o.Animations = v);
                Note("Если в Windows отключены анимации или включена высокая контрастность, переходы отключаются автоматически.");
                break;
            case 5:
                Toggle("Показывать уведомление после снимка", o.Notify, v => o.Notify = v);
                Toggle("Показывать миниатюру снимка", o.Preview, v => o.Preview = v);
                Number("Длительность, секунд", o.Duration, 1, 30, v => o.Duration = v);
                break;
            case 6:
                Toggle("Сохранять файл при копировании", o.AutoSave, v => o.AutoSave = v);
                Label location = Note(o.Folder);
                Command("Выбрать папку…", delegate
                {
                    using (var dialog = new FolderBrowserDialog { SelectedPath = o.Folder })
                    if (dialog.ShowDialog(this) == DialogResult.OK)
                    {
                        location.Text = o.Folder = dialog.SelectedPath;
                        Save();
                    }
                });
                Choice("Формат", new[] { "PNG", "JPG", "WebP" }, o.Format, v => o.Format = v);
                Note("Имя без расширения. {date} — дата, {time} — время.");
                var pattern = new TextBox { Width = ScalePx(330), MaxLength = 100, Text = o.Pattern, AccessibleName = "Шаблон имени" };
                pattern.Validating += delegate
                {
                    string value = pattern.Text.Trim();
                    if (value.Length == 0 || value.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                    {
                        pattern.Text = o.Pattern;
                        Warn("Недопустимое имя файла. Восстановлен прежний шаблон.");
                    }
                    else if (value != o.Pattern) { o.Pattern = value; Save(); }
                };
                pane.Controls.Add(pattern);
                break;
            case 7:
                var history = Toggle("Хранить историю снимков в памяти", o.History, null);
                var persist = Toggle("Сохранять историю после выхода", o.PersistHistory, v => o.PersistHistory = v);
                persist.Enabled = o.History;
                history.Click += delegate
                {
                    persist.Enabled = o.History = history.Checked;
                    if (!o.History) persist.Checked = o.PersistHistory = false;
                    Save();
                };
                Note("История хранит оригиналы в памяти. При сохранении на диске Windows шифрует всю историю для твоей учётной записи. Снимки с плашками сохраняются на диске без слоёв.");
                Note("Выключение сохранения удаляет историю с диска. Выключение истории также очищает её в памяти.");
                Number("Максимум снимков", o.Limit, 1, 50, v => o.Limit = v);
                Number("Лимит памяти, МиБ", o.HistoryMiB, 16, 512, v => o.HistoryMiB = v);
                Number("Хранить дней (0 — без ограничения)", o.HistoryDays, 0, 365, v => o.HistoryDays = v);
                break;
            case 8:
                MenuToggle(updates, "Автоматически проверять обновления");
                Note("Проверка обращается к GitHub при запуске и затем раз в сутки. Для установки понадобится твоё подтверждение.");
                Command("Проверить сейчас", check);
                break;
            case 9:
                Note("EZ SnipDesk " + Application.ProductVersion);
                Note("Снимки и разметка для Windows. Выдели область и вставь результат через Ctrl+V.");
                break;
        }
        PaintTheme();
        pane.ResumeLayout(true);
    }

    private Label Note(string text)
    {
        var label = new Label { AutoSize = true, MaximumSize = new Size(ScalePx(425), 0),
            Margin = new Padding(3, ScalePx(10), 3, ScalePx(8)), Text = text, UseMnemonic = false };
        pane.Controls.Add(label);
        return label;
    }

    private void Command(string label, Action click)
    {
        var button = new Button { Text = label, AutoSize = true, Padding = new Padding(9, 4, 9, 4),
            Margin = new Padding(3, ScalePx(12), 3, 3) };
        button.Click += delegate { click(); };
        pane.Controls.Add(button);
    }

    private sealed class Switch : CheckBox
    {
        private readonly Timer timer = new Timer { Interval = 15 };
        private readonly System.Diagnostics.Stopwatch clock = new System.Diagnostics.Stopwatch();
        private float position, start;

        public Switch()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.Opaque |
                ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            timer.Tick += delegate
            {
                float t = Math.Min(1, clock.ElapsedMilliseconds / 150f);
                position = start + ((Checked ? 1f : 0f) - start) * t * (2 - t);
                if (t >= 1) timer.Stop();
                Invalidate();
            };
        }

        protected override void OnCheckedChanged(EventArgs e)
        {
            if (IsHandleCreated && Prefs.Animations)
            {
                start = position;
                clock.Restart();
                timer.Start();
            }
            else
            {
                timer.Stop();
                position = Checked ? 1 : 0;
            }
            base.OnCheckedChanged(e);
        }

        public override Size GetPreferredSize(Size proposedSize)
        {
            Size size = TextRenderer.MeasureText(Text, Font);
            return new Size(size.Width + Font.Height * 3, Font.Height + 7);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            // CheckBox may skip its background paint when visual styles are enabled.
            g.Clear(BackColor);
            int h = Font.Height, y = (Height - h) / 2;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (var track = new Pen(Checked ? Prefs.Accent : SystemColors.GrayText, h))
            using (var dot = new SolidBrush(Checked && Prefs.Dark ? Prefs.Background : Color.White))
            {
                track.StartCap = track.EndCap = System.Drawing.Drawing2D.LineCap.Round;
                g.DrawLine(track, h / 2 + 1, Height / 2, h + h / 2 + 1, Height / 2);
                g.FillEllipse(dot, 4 + h * position, y + 3, h - 6, h - 6);
            }
            TextRenderer.DrawText(g, Text, Font, new Rectangle(h * 2 + 9, 0, Width - h * 2 - 9, Height),
                ForeColor, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, ClientRectangle, ForeColor, BackColor);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) timer.Dispose();
            base.Dispose(disposing);
        }
    }

    private CheckBox Toggle(string label, bool value, Action<bool> update)
    {
        var box = new Switch { Text = label, Checked = value, AutoSize = true, Margin = new Padding(3, 9, 3, 6) };
        if (update != null) box.Click += delegate { update(box.Checked); Save(); };
        pane.Controls.Add(box);
        return box;
    }

    private void MenuToggle(ToolStripMenuItem item, string label)
    {
        var box = Toggle(label, item.Checked, null);
        box.Click += delegate { item.PerformClick(); box.Checked = item.Checked; };
    }

    private void Number(string label, int value, int min, int max, Action<int> update)
    {
        var field = new NumericUpDown { Minimum = min, Maximum = max, Value = value, Width = ScalePx(90), AccessibleName = label };
        field.ValueChanged += delegate { update((int)field.Value); Save(); };
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        row.Controls.Add(field);
        row.Controls.Add(new Label { AutoSize = true, Text = label, Margin = new Padding(6, 5, 0, 0) });
        pane.Controls.Add(row);
    }

    private void Choice(string label, string[] items, string value, Action<string> update)
    {
        Note(label);
        var box = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = ScalePx(335), AccessibleName = label };
        box.FlatStyle = FlatStyle.Flat;
        box.DrawMode = DrawMode.OwnerDrawFixed;
        box.ItemHeight = Font.Height + ScalePx(6);
        box.DrawItem += delegate(object sender, DrawItemEventArgs e)
        {
            bool selected = (e.State & DrawItemState.Selected) != 0;
            Color background = selected ? SystemColors.Highlight : box.BackColor;
            using (var fill = new SolidBrush(background)) e.Graphics.FillRectangle(fill, e.Bounds);
            string caption = e.Index < 0 ? box.Text : (string)box.Items[e.Index];
            TextRenderer.DrawText(e.Graphics, caption, box.Font, e.Bounds,
                selected ? SystemColors.HighlightText : box.ForeColor,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
            e.DrawFocusRectangle();
        };
        box.Items.AddRange(items);
        box.SelectedIndex = Math.Max(0, Array.IndexOf(items, value));
        box.SelectionChangeCommitted += delegate { update((string)box.SelectedItem); Save(); };
        pane.Controls.Add(box);
    }

    internal event Action OptionsChanged;

    private void Warn(string message)
    {
        MessageBox.Show(this, message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    private void Save()
    {
        if (OptionsChanged != null) OptionsChanged();
        try { Prefs.Save(); }
        catch (IOException) { Warn("Записать настройки не удалось. Они действуют до выхода."); }
        catch (UnauthorizedAccessException) { Warn("Нет доступа к папке настроек. Изменения действуют до выхода."); }
    }

    internal static bool StartupDisabled(object approval)
    {
        byte[] state = approval as byte[];
        return state != null && state.Length >= 4 && BitConverter.ToUInt32(state, 0) == 3;
    }

    private bool TryStartup(bool? set, out bool enabled)
    {
        enabled = false;
        try
        {
            using (var key = set == true ? Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run") :
                Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", set.HasValue))
            {
                if (key == null) return true;
                string command = "\"" + Application.ExecutablePath + "\"";
                if (set == true) key.SetValue("EZ SnipDesk", command);
                if (set == false && object.Equals(key.GetValue("EZ SnipDesk"), command)) key.DeleteValue("EZ SnipDesk", false);
                if (!object.Equals(key.GetValue(Brand.Name), command)) return true;
                using (var approval = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", set == true))
                {
                    // Respect Task Manager until the user explicitly switches startup back on.
                    if (approval != null && StartupDisabled(approval.GetValue(Brand.Name)))
                    {
                        if (set != true) return true;
                        approval.DeleteValue(Brand.Name, false);
                    }
                    enabled = true;
                }
                return true;
            }
        }
        catch (Exception ex)
        {
            if (!(ex is UnauthorizedAccessException || ex is System.Security.SecurityException || ex is IOException)) throw;
            if (set.HasValue) Warn("Нет доступа к настройке автозапуска Windows.");
            return false;
        }
    }
}
