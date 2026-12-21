using System;
using System.Globalization;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]
[assembly: AssemblyTitle(Brand.Name)]
[assembly: AssemblyProduct(Brand.Name)]
[assembly: AssemblyDescription(Brand.Name)]
[assembly: AssemblyVersion("1.1.0.0")]
[assembly: AssemblyFileVersion("1.1.0.0")]
[assembly: AssemblyInformationalVersion("1.1")]

internal static class Brand
{
    internal const string Name = "EZ SnipDesk";
}

internal static class Program
{
    [STAThread]
    private static void Main(string[] arguments)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        string executable = typeof(Program).Assembly.Location;
        bool confirming = arguments.Length > 0 && arguments[0] == "--update-start";
        try
        {
            if (UpdateInstallation.IsWorkerPath(executable))
            {
                UpdateInstallation.RunWorker(executable, arguments);
                return;
            }

            var installation = UpdateInstallation.ForExecutable(executable);
            if (confirming && (arguments.Length != 3 || installation == null))
                return;
            using (var instance = new UpdateInstallation.Guard(UpdateInstallation.AppMutex))
            {
                if (!instance.Acquired)
                {
                    if (!confirming)
                        MessageBox.Show(Brand.Name + " уже запущен. Значок находится рядом с часами.",
                            Brand.Name, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }

                Action confirm = null;
                if (confirming)
                    confirm = installation.ConfirmStartup(arguments[1], arguments[2]);
                else if (installation != null && installation.RecoverOnStartup())
                    return;

                using (var app = new TrayApp(installation))
                {
                    if (arguments.Length == 1 && arguments[0] == "--update-refused")
                        app.ShowIssue("Установка не удалась. Запущена предыдущая версия.");
                    if (arguments.Length == 1 && arguments[0] == "--update-restored")
                        app.ShowIssue("Прерванное обновление отменено. Запущена предыдущая версия.");
                    RunTray(app, confirm);
                }
            }
        }
        catch (Exception error)
        {
            if (!UpdateInstallation.IsOperationError(error))
                throw;
            if (!confirming)
                MessageBox.Show("Не удалось запустить EZ SnipDesk. Проверь доступ к папке программы " +
                    "и повтори запуск. После сбоя обновления резервная копия находится рядом с EXE.\n\n" +
                    error.Message, Brand.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private static void RunTray(TrayApp app, Action confirm)
    {
        if (confirm == null)
        {
            Application.Run(app);
            return;
        }

        EventHandler onIdle = null;
        onIdle = delegate
        {
            Application.Idle -= onIdle;
            try { confirm(); }
            catch (Exception error)
            {
                if (!UpdateInstallation.IsOperationError(error))
                    throw;
                app.ExitThread();
            }
        };
        Application.Idle += onIdle;
        try { Application.Run(app); }
        finally { Application.Idle -= onIdle; }
    }
}

internal sealed partial class TrayApp : ApplicationContext
{
    private readonly HotkeyWindow hotkeys;
    private readonly NotifyIcon tray;
    private readonly ContextMenuStrip menu;
    private readonly ToolStripMenuItem screenChoice;
    private readonly ToolStripMenuItem editorSetting;
    private readonly ToolStripMenuItem updateSetting;
    private readonly UpdateNotifications updates;
    private readonly UpdateInstallation installation;
    private UpdateDialog updateDialog;
    private bool offeredUpdate;
    private readonly ToolStripMenuItem areaItem;
    private readonly ToolStripMenuItem fullItem;
    private readonly ToolStripMenuItem repeatItem;
    private HotkeySettings hotkeySettings;
    private readonly Icon icon;
    private readonly System.Windows.Forms.Timer captureDelay;
    private readonly string settingsDirectory = Path.Combine(
        Environment.GetEnvironmentVariable("LOCALAPPDATA") ??
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ScreenClip");
    private string selectedDisplay;
    private bool capturing;
    private bool captureRegion;
    private bool repeatRegion;
    private RecentArea recentArea;

    public TrayApp(UpdateInstallation installation)
    {
        this.installation = installation;
        Prefs.Load(settingsDirectory);
        string settingsError = null;
        string settingPath = Path.Combine(settingsDirectory, "display.txt");
        Keys areaShortcut = HotkeyWindow.DefaultArea;
        Keys fullShortcut = HotkeyWindow.DefaultFull;
        Keys repeatShortcut = HotkeyWindow.DefaultRepeat;
        try
        {
            string path = Path.Combine(settingsDirectory, "hotkeys-v2.txt");
            if (!File.Exists(path))
                path = Path.Combine(settingsDirectory, "hotkeys.txt");
            if (File.Exists(path))
                HotkeyWindow.ReadShortcuts(File.ReadAllLines(path), out areaShortcut, out fullShortcut, out repeatShortcut);
        }
        catch (IOException)
        {
            settingsError = "Не удалось прочитать сохранённые горячие клавиши.";
        }
        catch (UnauthorizedAccessException)
        {
            settingsError = "Не удалось прочитать сохранённые горячие клавиши.";
        }
        try
        {
            selectedDisplay = File.Exists(settingPath) ? File.ReadAllText(settingPath).Trim() : "";
        }
        catch (IOException)
        {
            selectedDisplay = "";
            settingsError = "Не удалось прочитать сохранённый выбор экрана.";
        }
        catch (UnauthorizedAccessException)
        {
            selectedDisplay = "";
            settingsError = "Не удалось прочитать сохранённый выбор экрана.";
        }

        captureDelay = new System.Windows.Forms.Timer { Interval = 180 };
        captureDelay.Tick += delegate
        {
            captureDelay.Stop();
            Capture(captureRegion, repeatRegion);
        };

        hotkeys = new HotkeyWindow(areaShortcut, fullShortcut, repeatShortcut, HandleHotkey);
        hotkeys.LocalStop = delegate
        {
            if (!capturing && preferences == null && updateDialog == null && hotkeySettings == null &&
                preparing == 0 && queued == 0 && !retry.Active && pendingShots.Count == 0)
                ExitThread();
        };
        menu = new ContextMenuStrip();
        menu.Opening += delegate { RefreshScreens(); RefreshHistory(); RefreshRecovery(); };
        activeShortcut = new ActiveShortcut(delegate { Capture(false, false, true); });
        areaItem = new ToolStripMenuItem("Выделить область", null, delegate { QueueCapture(true); });
        fullItem = new ToolStripMenuItem("Снять весь экран", null, delegate { QueueCapture(false); });
        repeatItem = new ToolStripMenuItem("Повторить область", null, delegate { QueueCapture(true, true); }) { Enabled = false };
        UpdateShortcutLabels();

        screenChoice = new ToolStripMenuItem("Экран для полного кадра");
        editorSetting = new ToolStripMenuItem("Редактировать область после выделения")
        {
            Checked = File.Exists(Path.Combine(settingsDirectory, "region-editor.enabled"))
        };
        editorSetting.Click += delegate { ToggleRegionEditor(); };
        updateSetting = new ToolStripMenuItem("Уведомления об обновлениях");
        updateSetting.Click += delegate { ToggleUpdateNotifications(); };
        menu.Items.AddRange(new ToolStripItem[]
        {
            areaItem, fullItem, repeatItem, LongCaptureMenu(), historyMenu, recovery, new ToolStripSeparator(),
            new ToolStripMenuItem("Настройки…", null, delegate { OpenSettings(); }),
            new ToolStripMenuItem("Выход", null, delegate { if (AllowExit()) ExitThread(); })
        });

        icon = Icon.ExtractAssociatedIcon(typeof(TrayApp).Assembly.Location) ?? (Icon)SystemIcons.Application.Clone();
        tray = new NotifyIcon
        {
            Icon = icon,
            Text = Brand.Name + " — скриншоты в буфер обмена",
            ContextMenuStrip = menu,
            Visible = true
        };
        tray.MouseDoubleClick += delegate(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
                QueueCapture(true);
        };

        updates = new UpdateNotifications(settingsDirectory, typeof(TrayApp).Assembly.GetName().Version,
            GitHubReleases.GetLatestAsync, () => !capturing && preferences == null && hotkeySettings == null && updateDialog == null && !menu.Visible, ShowUpdateNotification);
        history.Initialize(settingsDirectory, ShowIssue);
        updateSetting.Checked = updates.Enabled;
        tray.BalloonTipShown += delegate { updates.ConfirmNotificationShown(); };
        tray.BalloonTipClosed += delegate { updates.CancelUnshownNotification(); };
        tray.BalloonTipClicked += delegate { OpenNotifiedUpdate(); };

        if (!hotkeys.AreaRegistered || !hotkeys.FullRegistered || !hotkeys.RepeatRegistered)
        {
            string unavailable = string.Join(" и ", new[]
            {
                hotkeys.AreaRegistered ? null : HotkeyWindow.Describe(hotkeys.Area),
                hotkeys.FullRegistered ? null : HotkeyWindow.Describe(hotkeys.Full),
                hotkeys.RepeatRegistered ? null : HotkeyWindow.Describe(hotkeys.Repeat)
            }.Where(label => label != null));
            ShowIssue("Не удалось назначить " + unavailable +
                ". Выбери другие сочетания в настройках.");
        }
        else if (settingsError != null)
            ShowIssue(settingsError);
    }

    private void ToggleRegionEditor()
    {
        string path = Path.Combine(settingsDirectory, "region-editor.enabled");
        try
        {
            if (editorSetting.Checked)
                File.Delete(path);
            else
            {
                Directory.CreateDirectory(settingsDirectory);
                File.WriteAllText(path, "enabled");
            }
            editorSetting.Checked = !editorSetting.Checked;
        }
        catch (IOException)
        {
            ShowIssue("Не удалось сохранить настройку редактора.");
        }
        catch (UnauthorizedAccessException)
        {
            ShowIssue("Не удалось сохранить настройку редактора.");
        }
    }

    private void UpdateShortcutLabels()
    {
        areaItem.ShortcutKeyDisplayString = hotkeys.AreaRegistered ? HotkeyWindow.Describe(hotkeys.Area) : "";
        fullItem.ShortcutKeyDisplayString = hotkeys.FullRegistered ? HotkeyWindow.Describe(hotkeys.Full) : "";
        repeatItem.ShortcutKeyDisplayString = hotkeys.RepeatRegistered ? HotkeyWindow.Describe(hotkeys.Repeat) : "";
    }

    private void HandleHotkey(Keys shortcut)
    {
        if (hotkeySettings != null)
            hotkeySettings.RecordRegisteredShortcut(shortcut);
        else if (updateDialog == null)
            Capture(shortcut != hotkeys.Full, shortcut == hotkeys.Repeat, false);
    }

    private void OpenHotkeySettings()
    {
        if (capturing || updateDialog != null)
            return;

        if (hotkeySettings != null)
        {
            hotkeySettings.Activate();
            return;
        }

        captureDelay.Stop();
        using (var dialog = new HotkeySettings(hotkeys.Area, hotkeys.Full, hotkeys.Repeat, ApplyHotkeys) { Icon = icon })
        {
            hotkeySettings = dialog;
            try
            {
                dialog.ShowDialog();
            }
            finally
            {
                hotkeySettings = null;
            }
        }
    }

    private string ApplyHotkeys(Keys area, Keys full, Keys repeat)
    {
        if (!HotkeyWindow.IsValid(area) || !HotkeyWindow.IsValid(full) || !HotkeyWindow.IsValid(repeat))
            return "Выбери допустимые сочетания клавиш.";
        if (area == full || area == repeat || full == repeat)
            return "Для каждого действия нужно отдельное сочетание клавиш.";

        try
        {
            Keys unavailable;
            if (!hotkeys.TryApply(area, full, repeat, delegate { SaveHotkeys(area, full, repeat); }, out unavailable))
                return HotkeyWindow.Describe(unavailable) + " занято или зарезервировано Windows.";
        }
        catch (IOException)
        {
            return "Не удалось сохранить горячие клавиши.";
        }
        catch (UnauthorizedAccessException)
        {
            return "Не удалось сохранить горячие клавиши.";
        }

        UpdateShortcutLabels();
        return null;
    }

    private void SaveHotkeys(Keys area, Keys full, Keys repeat)
    {
        Directory.CreateDirectory(settingsDirectory);
        string destination = Path.Combine(settingsDirectory, "hotkeys-v2.txt");
        string temporary = Path.Combine(settingsDirectory, "hotkeys-v2.tmp");
        File.WriteAllLines(temporary, new[]
        {
            ((int)area).ToString(CultureInfo.InvariantCulture),
            ((int)full).ToString(CultureInfo.InvariantCulture),
            ((int)repeat).ToString(CultureInfo.InvariantCulture)
        });
        if (File.Exists(destination))
            File.Replace(temporary, destination, null);
        else
            File.Move(temporary, destination);
    }

    private void RefreshScreens()
    {
        while (screenChoice.DropDownItems.Count > 0)
            screenChoice.DropDownItems[0].Dispose();

        var screens = Screen.AllScreens.OrderBy(screen => DisplayNumber(screen.DeviceName)).ToArray();
        Screen active = screens.FirstOrDefault(screen => screen.DeviceName == selectedDisplay);
        AddScreenChoice("Все мониторы", "", string.IsNullOrEmpty(selectedDisplay));
        foreach (Screen screen in screens)
        {
            string label = string.Format("Монитор {0} · {1} × {2}{3}",
                DisplayNumber(screen.DeviceName), screen.Bounds.Width, screen.Bounds.Height,
                screen.Primary ? " · основной" : "");
            bool current = active == screen ||
                (active == null && !string.IsNullOrEmpty(selectedDisplay) && screen.Primary);
            AddScreenChoice(label, screen.DeviceName, current);
        }
    }

    private static int DisplayNumber(string deviceName)
    {
        string digits = new string(deviceName.Reverse().TakeWhile(char.IsDigit).Reverse().ToArray());
        int number;
        return int.TryParse(digits, out number) ? number : 0;
    }

    private void AddScreenChoice(string label, string device, bool current)
    {
        var item = new ToolStripMenuItem(label) { Checked = current };
        item.Click += delegate
        {
            selectedDisplay = device;
            try
            {
                Directory.CreateDirectory(settingsDirectory);
                File.WriteAllText(Path.Combine(settingsDirectory, "display.txt"), device);
            }
            catch (IOException)
            {
                ShowIssue("Выбор действует до закрытия программы. Сохранить его не удалось.");
            }
            catch (UnauthorizedAccessException)
            {
                ShowIssue("Выбор действует до закрытия программы. Сохранить его не удалось.");
            }
        };
        screenChoice.DropDownItems.Add(item);
    }

    private void QueueCapture(bool region, bool repeat = false)
    {
        if (capturing || hotkeySettings != null || updateDialog != null)
            return;

        captureRegion = region;
        repeatRegion = repeat;
        captureDelay.Stop();
        captureDelay.Start();
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmFlush();

    private async void Capture(bool region, bool repeat = false, bool active = false)
    {
        if (capturing || updateDialog != null || hotkeySettings != null)
            return;

        captureDelay.Stop();
        if (!HasCapacity()) return;
        capturing = true;
        try
        {
            if (menu.Visible || notice != null)
            {
                menu.Close();
                DismissNotice();
                DwmFlush();
            }
            Prefs.RefreshTheme();
            Screen[] screens = Screen.AllScreens;
            if (active)
            {
                var target = WindowTarget.Foreground();
                if (target == null) { ShowIssue("Выбери окно для снимка."); return; }
                await CaptureWindow(target, null, false);
                return;
            }
            if (repeat)
            {
                CaptureRecentArea(screens);
                return;
            }
            if (!region && !string.IsNullOrEmpty(selectedDisplay))
            {
                Screen target = screens.FirstOrDefault(screen => screen.DeviceName == selectedDisplay)
                    ?? screens.FirstOrDefault(screen => screen.Primary)
                    ?? screens[0];
                screens = new[] { target };
            }

            using (CaptureFrame frame = CaptureFrame.Grab(screens.Select(screen => screen.Bounds).ToArray()))
            {
                if (!region)
                {
                    CopyImage(frame.TakeImage());
                    return;
                }

                using (var overlay = new SelectionOverlay(frame, Screen.FromPoint(Cursor.Position).Bounds, editorSetting.Checked))
                {
                    overlay.IsolateWindow = true;
                    DialogResult completed = overlay.ShowDialog();
                    if (completed == DialogResult.Retry)
                    {
                        if (!await CaptureWindow(overlay.ChosenWindow,frame,editorSetting.Checked)) return;
                    }
                    else if (completed != DialogResult.OK && completed != DialogResult.Yes)
                        return;

                    if (completed == DialogResult.OK)
                    {
                        CopyEdited(overlay);
                    }
                    Rectangle bounds = overlay.Selection;
                    bounds.Offset(frame.Bounds.Location);
                    recentArea = new RecentArea(bounds, screens);
                    repeatItem.Enabled = true;
                }
            }
        }
        catch (UnauthorizedAccessException)
        {
            ShowIssue("Windows не разрешила захват этого окна.");
        }
        catch (ExternalException)
        {
            ShowIssue("Не удалось сделать снимок или записать его в буфер. Попробуй ещё раз.");
        }
        catch (OutOfMemoryException)
        {
            ShowIssue("Не хватает памяти. Выбери меньшую область или один монитор.");
        }
        catch (ArgumentException)
        {
            ShowIssue("Не удалось снять экран. Попробуй ещё раз.");
        }
        finally
        {
            capturing = false;
        }
    }

    private void CaptureRecentArea(Screen[] screens)
    {
        if (recentArea == null)
        {
            ShowIssue("Сначала выдели область для снимка.");
            return;
        }

        if (recentArea.Matches(screens))
        {
            using (CaptureFrame frame = CaptureFrame.Grab(screens.Select(screen => screen.Bounds).ToArray(), recentArea.Bounds))
            {
                if (recentArea.Matches(Screen.AllScreens))
                {
                    CopyImage(frame.TakeImage());
                    return;
                }
            }
        }

        recentArea = null;
        repeatItem.Enabled = false;
        ShowIssue("Расположение или размер мониторов изменились. Выдели область заново.");
    }

    internal static DataObject CreateImageData(Bitmap image, MemoryStream png)
    {
        image.Save(png, ImageFormat.Png);
        png.Position = 0;
        var data = new DataObject();
        data.SetData(DataFormats.Bitmap, true, image);
        data.SetData("PNG", false, png);
        return data;
    }

    private void ToggleUpdateNotifications()
    {
        bool enabled = !updates.Enabled;
        bool saved = updates.SetEnabled(enabled);
        updateSetting.Checked = updates.Enabled;
        if (!enabled)
            offeredUpdate = false;
        if (!saved)
            ShowIssue("Настройка уведомлений действует до закрытия программы. Сохранить её не удалось.");
    }

    private void ShowUpdateNotification(UpdateRelease release)
    {
        offeredUpdate = true;
        tray.ShowBalloonTip(7000, Brand.Name + " " + release.Name,
            "Вышла новая версия. Нажми, чтобы проверить обновление.", ToolTipIcon.Info);
    }

    private void OpenNotifiedUpdate()
    {
        if (!offeredUpdate)
            return;
        offeredUpdate = false;
        updates.ConfirmNotificationShown();
        OpenUpdateDialog();
    }

    private void OpenUpdateDialog()
    {
        if (capturing || hotkeySettings != null)
            return;
        if (updateDialog != null)
        {
            updateDialog.Activate();
            return;
        }

        captureDelay.Stop();
        if (!AllowExit()) return;
        DialogResult result;
        using (var dialog = new UpdateDialog(installation, icon))
        {
            updateDialog = dialog;
            try { result = dialog.ShowDialog(); }
            finally { updateDialog = null; }
        }
        if (result == DialogResult.OK)
            ExitThread();
    }

    internal void ShowIssue(string message)
    {
        updates.CancelUnshownNotification();
        offeredUpdate = false;
        tray.ShowBalloonTip(5000, Brand.Name, message, ToolTipIcon.Warning);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            closing = true;
            retry.Dispose();
            saving.GetAwaiter().GetResult();
            history.Dispose();
            updates.Dispose();
            DismissNotice();
            activeShortcut.Dispose();
            editorSetting.Dispose();
            updateSetting.Dispose();
            screenChoice.Dispose();
            captureDelay.Dispose();
            hotkeys.Dispose();
            tray.Visible = false;
            tray.Dispose();
            menu.Dispose();
            icon.Dispose();
        }

        base.Dispose(disposing);
    }

}
