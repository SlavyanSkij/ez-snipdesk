using System;
using System.Globalization;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle(Brand.Name)]
[assembly: AssemblyProduct(Brand.Name)]
[assembly: AssemblyDescription(Brand.Name)]
[assembly: AssemblyVersion("0.10.0.0")]
[assembly: AssemblyFileVersion("0.10.0.0")]
[assembly: AssemblyInformationalVersion("0.10")]

internal static class Brand
{
    internal const string Name = "EZ SnipDesk";
}

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        bool firstInstance;
        using (var instance = new Mutex(true, @"Local\ScreenClip.3BDC12", out firstInstance))
        {
            if (!firstInstance)
            {
                MessageBox.Show(Brand.Name + " уже запущен. Значок находится рядом с часами.",
                    Brand.Name, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            using (var app = new TrayApp())
                Application.Run(app);
        }
    }
}

internal sealed class TrayApp : ApplicationContext
{
    private readonly HotkeyWindow hotkeys;
    private readonly NotifyIcon tray;
    private readonly ContextMenuStrip menu;
    private readonly ToolStripMenuItem screenChoice;
    private readonly ToolStripMenuItem editorSetting;
    private readonly ToolStripMenuItem updateSetting;
    private readonly UpdateNotifications updates;
    private Uri offeredUpdatePage;
    private readonly ToolStripMenuItem areaItem;
    private readonly ToolStripMenuItem fullItem;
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

    public TrayApp()
    {
        string settingsError = null;
        string settingPath = Path.Combine(settingsDirectory, "display.txt");
        Keys areaShortcut = HotkeyWindow.DefaultArea;
        Keys fullShortcut = HotkeyWindow.DefaultFull;
        try
        {
            string path = Path.Combine(settingsDirectory, "hotkeys.txt");
            if (File.Exists(path))
            {
                string[] lines = File.ReadAllLines(path);
                int area, full;
                if (lines.Length == 2 && int.TryParse(lines[0], out area) &&
                    int.TryParse(lines[1], out full) && area != full &&
                    HotkeyWindow.IsValid((Keys)area) && HotkeyWindow.IsValid((Keys)full))
                {
                    areaShortcut = (Keys)area;
                    fullShortcut = (Keys)full;
                }
            }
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
            Capture(captureRegion);
        };

        hotkeys = new HotkeyWindow(areaShortcut, fullShortcut, HandleHotkey);
        menu = new ContextMenuStrip();
        menu.Opening += delegate { RefreshScreens(); };
        areaItem = new ToolStripMenuItem("Выделить область", null, delegate { QueueCapture(true); });
        fullItem = new ToolStripMenuItem("Снять весь экран", null, delegate { QueueCapture(false); });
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
            areaItem, fullItem, screenChoice, new ToolStripSeparator(), editorSetting,
            new ToolStripMenuItem("Горячие клавиши…", null, delegate { OpenHotkeySettings(); }),
            updateSetting,
            new ToolStripMenuItem("Выход", null, delegate { ExitThread(); })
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
            GitHubReleases.GetLatestAsync, () => !capturing && hotkeySettings == null && !menu.Visible, ShowUpdateNotification);
        updateSetting.Checked = updates.Enabled;
        tray.BalloonTipClicked += delegate { OpenUpdatePage(); };

        if (!hotkeys.AreaRegistered || !hotkeys.FullRegistered)
        {
            string unavailable = string.Join(" и ", new[]
            {
                hotkeys.AreaRegistered ? null : HotkeyWindow.Describe(hotkeys.Area),
                hotkeys.FullRegistered ? null : HotkeyWindow.Describe(hotkeys.Full)
            }.Where(label => label != null));
            ShowIssue("Не удалось назначить " + unavailable +
                ". Выбери другие сочетания в меню «Горячие клавиши».");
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
    }

    private void HandleHotkey(Keys shortcut)
    {
        if (hotkeySettings != null)
            hotkeySettings.RecordRegisteredShortcut(shortcut);
        else
            Capture(shortcut == hotkeys.Area);
    }

    private void OpenHotkeySettings()
    {
        if (capturing)
            return;

        if (hotkeySettings != null)
        {
            hotkeySettings.Activate();
            return;
        }

        captureDelay.Stop();
        using (var dialog = new HotkeySettings(hotkeys.Area, hotkeys.Full, ApplyHotkeys) { Icon = icon })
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

    private string ApplyHotkeys(Keys area, Keys full)
    {
        if (!HotkeyWindow.IsValid(area) || !HotkeyWindow.IsValid(full))
            return "Выбери допустимые сочетания клавиш.";
        if (area == full)
            return "Для области и полного экрана нужны разные сочетания.";

        try
        {
            Keys unavailable;
            if (!hotkeys.TryApply(area, full, delegate { SaveHotkeys(area, full); }, out unavailable))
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

    private void SaveHotkeys(Keys area, Keys full)
    {
        Directory.CreateDirectory(settingsDirectory);
        string destination = Path.Combine(settingsDirectory, "hotkeys.txt");
        string temporary = Path.Combine(settingsDirectory, "hotkeys.tmp");
        File.WriteAllLines(temporary, new[]
        {
            ((int)area).ToString(CultureInfo.InvariantCulture),
            ((int)full).ToString(CultureInfo.InvariantCulture)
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

    private void QueueCapture(bool region)
    {
        if (capturing || hotkeySettings != null)
            return;

        captureRegion = region;
        captureDelay.Stop();
        captureDelay.Start();
    }

    private void Capture(bool region)
    {
        if (capturing)
            return;

        captureDelay.Stop();
        capturing = true;
        try
        {
            Screen[] screens = Screen.AllScreens;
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
                    CopyImage(frame.Image);
                    return;
                }

                using (var overlay = new SelectionOverlay(frame, Screen.FromPoint(Cursor.Position).Bounds, editorSetting.Checked))
                {
                    if (overlay.ShowDialog() != DialogResult.OK)
                        return;

                    using (Bitmap crop = overlay.CreateResult())
                        CopyImage(crop);
                }
            }
        }
        catch (ExternalException)
        {
            ShowIssue("Не удалось сделать снимок или записать его в буфер. Попробуй ещё раз.");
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

    private static void CopyImage(Bitmap image)
    {
        using (var png = new MemoryStream())
        {
            image.Save(png, ImageFormat.Png);
            png.Position = 0;
            var data = new DataObject();
            data.SetData(DataFormats.Bitmap, true, image);
            data.SetData("PNG", false, png);
            Clipboard.SetDataObject(data, true, 10, 50);
        }
    }

    private void ToggleUpdateNotifications()
    {
        bool enabled = !updates.Enabled;
        bool saved = updates.SetEnabled(enabled);
        updateSetting.Checked = updates.Enabled;
        if (!enabled)
            offeredUpdatePage = null;
        if (!saved)
            ShowIssue("Настройка уведомлений действует до закрытия программы. Сохранить её не удалось.");
    }

    private void ShowUpdateNotification(UpdateRelease release)
    {
        offeredUpdatePage = release.Page;
        tray.ShowBalloonTip(7000, Brand.Name + " " + release.Name,
            "Вышла новая версия. Нажми, чтобы открыть страницу обновления на GitHub.", ToolTipIcon.Info);
    }

    private void OpenUpdatePage()
    {
        Uri page = offeredUpdatePage;
        offeredUpdatePage = null;
        if (page == null)
            return;

        try
        {
            Process.Start(new ProcessStartInfo(page.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Win32Exception)
        {
            ShowIssue("Не удалось открыть страницу обновления на GitHub.");
        }
    }

    private void ShowIssue(string message)
    {
        offeredUpdatePage = null;
        tray.ShowBalloonTip(5000, Brand.Name, message, ToolTipIcon.Warning);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            updates.Dispose();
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
