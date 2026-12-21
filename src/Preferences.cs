using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Windows.Forms;
using Microsoft.Win32;

internal static class Prefs
{
    [DataContract]
    internal sealed class Options
    {
        [DataMember] public bool Animations = true;
        [DataMember] public bool Sound, Magnifier, IncludeCursor, AutoSave, History;
        [DataMember] public bool PersistHistory;
        [DataMember] public int HistoryMiB = 128, HistoryDays;
        [DataMember] public bool Hints = true, Notify = true, Preview = true;
        [DataMember] public int TextTransparency = 70;
        [OnDeserializing] private void Defaults(StreamingContext context)
        {
            TextTransparency = 70;
            HistoryMiB = 128;
        }
        [DataMember] public int Duration = 4, Limit = 10;
        [DataMember] public string Format = "PNG", Pattern = "Snip_{date}_{time}", Theme = "Системная";
        [DataMember] public string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "EZ SnipDesk");
    }

    internal static Options Current = new Options();
    private static string path;
    public static bool Sound { get { return Current.Sound; } }
    public static bool Magnifier { get { return Current.Magnifier; } }
    public static bool IncludeCursor { get { return Current.IncludeCursor; } }
    public static bool Hints { get { return Current.Hints; } }
    public static bool Notify { get { return Current.Notify; } }
    public static bool Preview { get { return Current.Preview; } }
    public static bool AutoSave { get { return Current.AutoSave; } }
    public static bool History { get { return Current.History; } }
    public static int Duration { get { return Current.Duration; } }
    public static int Limit { get { return Current.Limit; } }
    public static string Folder { get { return Current.Folder; } }
    public static string Pattern { get { return Current.Pattern; } }
    public static string Format { get { return Current.Format; } }

    [DllImport("user32.dll")]
    private static extern bool SystemParametersInfo(uint action, uint parameter, out int value, uint flags);
    public static bool Animations
    {
        get
        {
            int enabled;
            return Current.Animations && !SystemInformation.HighContrast &&
                SystemParametersInfo(0x1042, 0, out enabled, 0) && enabled != 0;
        }
    }

    public static bool Dark { get; private set; }
    public static Color Background { get { return SystemInformation.HighContrast ? SystemColors.Window :
        Dark ? Color.FromArgb(26, 32, 44) : Color.FromArgb(246, 248, 252); } }
    public static Color Foreground { get { return SystemInformation.HighContrast ? SystemColors.WindowText :
        Dark ? Color.FromArgb(233, 239, 251) : Color.FromArgb(29, 47, 76); } }
    public static Color Accent { get { return SystemInformation.HighContrast ? SystemColors.Highlight :
        Dark ? Color.FromArgb(143, 191, 255) : Color.FromArgb(23, 88, 186); } }
    public static Color Surface { get { return SystemInformation.HighContrast ? SystemColors.Window :
        Dark ? Color.FromArgb(39, 48, 65) : Color.White; } }

    public static void RefreshTheme()
    {
        Dark = Current.Theme == "Тёмная";
        if (Current.Theme != "Системная") return;
        try
        {
            Dark = object.Equals(Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme", 1), 0);
        }
        catch (UnauthorizedAccessException) { }
        catch (System.Security.SecurityException) { }
        catch (IOException) { }
    }

    public static void Load(string directory)
    {
        path = Path.Combine(directory, "preferences.json");
        Current = new Options();
        try
        {
            if (File.Exists(path))
            using (var stream = File.OpenRead(path))
            {
                var value = (Options)new DataContractJsonSerializer(typeof(Options)).ReadObject(stream);
                if (value != null && value.Duration >= 1 && value.Duration <= 30 && value.Limit >= 1 && value.Limit <= 50 &&
                    value.TextTransparency >= 0 && value.TextTransparency <= 100 &&
                    Array.IndexOf(new[] { "PNG", "JPG", "WebP" }, value.Format) >= 0 &&
                    !string.IsNullOrWhiteSpace(value.Folder) && !string.IsNullOrWhiteSpace(value.Pattern))
                {
                    if (value.HistoryMiB < 16 || value.HistoryMiB > 512) value.HistoryMiB = 128;
                    if (value.HistoryDays < 0 || value.HistoryDays > 365) value.HistoryDays = 0;
                    if (!value.History) value.PersistHistory = false;
                    Current = value;
                }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (SerializationException) { }
        catch (System.Xml.XmlException) { }
        RefreshTheme();
    }

    internal static void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string temp = path + ".tmp";
        using (var file = File.Create(temp))
            new DataContractJsonSerializer(typeof(Options)).WriteObject(file, Current);
        if (File.Exists(path)) File.Replace(temp, path, null);
        else File.Move(temp, path);
    }

    public static void Apply(Form form)
    {
        RefreshTheme();
        Style(form);
    }

    internal static void Style(Control control)
    {
        control.BackColor = control is TextBoxBase || control is ComboBox || control is NumericUpDown || control is Button ?
            Surface : Background;
        control.ForeColor = control.ForeColor == Color.Firebrick || control.ForeColor == Color.Salmon ?
            (Dark ? Color.Salmon : Color.Firebrick) : Foreground;
        var link = control as LinkLabel;
        if (link != null) link.LinkColor = Accent;
        var button = control as Button;
        if (button != null)
        {
            button.FlatStyle = FlatStyle.Flat;
            button.FlatAppearance.BorderColor = Dark ? Color.SlateGray : Color.LightSteelBlue;
            button.FlatAppearance.MouseOverBackColor = Dark ? Color.FromArgb(50, 72, 101) : Color.FromArgb(223, 236, 255);
        }
        foreach (Control child in control.Controls) Style(child);
    }
}
