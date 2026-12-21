using System;
using System.IO;
using System.Drawing;
using System.Reflection;
using System.Windows.Forms;

internal static class PreferencesTests
{
    [STAThread]
    public static void Main()
    {
        Application.EnableVisualStyles();
        if (!SettingsForm.StartupDisabled(new byte[] { 3, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0 }) ||
            SettingsForm.StartupDisabled(new byte[] { 2, 0, 0, 0 }) ||
            SettingsForm.StartupDisabled(null) || SettingsForm.StartupDisabled(new byte[] { 3 }))
            throw new Exception("Windows startup approval");
        string path = Path.Combine(Path.GetTempPath(), "snipdesk-prefs-" + Guid.NewGuid());
        Prefs.Load(path);
        if (Prefs.History || Prefs.AutoSave || Prefs.Duration != 4) throw new Exception("Unsafe defaults");
        if (Prefs.Current.TextTransparency != 70) throw new Exception("Transparency default");
        Prefs.Current.TextTransparency = 35;
        Prefs.Current.Duration = 5;
        Prefs.Current.Theme = "Тёмная";
        Prefs.Save();
        Prefs.Load(path);
        if (!Prefs.Dark || Prefs.Duration != 5) throw new Exception("Roundtrip");
        if (Prefs.Current.TextTransparency != 35) throw new Exception("Transparency roundtrip");
        string file = Path.Combine(path, "preferences.json");
        File.WriteAllText(file, File.ReadAllText(file).Replace("\"TextTransparency\":35,", ""));
        Prefs.Load(path);
        if (Prefs.Current.TextTransparency != 70 || Prefs.Duration != 5) throw new Exception("Legacy preferences");
        Prefs.Current.Duration = 7;
        Prefs.Save();
        Prefs.Load(path);
        if (Prefs.Duration != 7) throw new Exception("Replace");
        File.WriteAllText(Path.Combine(path, "preferences.json"), "{bad");
        Prefs.Load(path);
        if (Prefs.Duration != 4) throw new Exception("Malformed preferences");
        using (var editor = new ToolStripMenuItem())
        using (var updates = new ToolStripMenuItem())
        using (var screens = new ToolStripMenuItem())
        {
            screens.DropDownItems.Add(new ToolStripMenuItem("Все мониторы"));
            using (var form = new SettingsForm(editor, updates, screens, delegate {}, delegate {}))
            {
                var page = typeof(SettingsForm).GetMethod("ShowPage", BindingFlags.NonPublic | BindingFlags.Instance);
                var pane = (FlowLayoutPanel)typeof(SettingsForm).GetField("pane", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(form);
                foreach (string theme in new[] { "Тёмная", "Светлая" })
                {
                    Prefs.Current.Theme = theme;
                    var viewport = (SettingsViewport)pane.Parent;
                    page.Invoke(form, new object[] { 1 });
                    pane.Controls.Add(new Panel { Height = viewport.Height + 200 });
                    pane.PerformLayout();
                    typeof(Control).GetMethod("OnMouseWheel", BindingFlags.NonPublic | BindingFlags.Instance)
                        .Invoke(pane, new object[] { new MouseEventArgs(MouseButtons.None, 0, 1, 1, -120) });
                    if (SystemInformation.MouseWheelScrollLines != 0 && pane.Top >= 0)
                        throw new Exception("Wheel scrolling");
                    viewport.ScrollTo(int.MaxValue);
                    if (pane.Bottom != viewport.Height) throw new Exception("Scroll limit");
                    for (int i = 0; i < 10; i++)
                    {
                        page.Invoke(form, new object[] { i });
                        pane.PerformLayout();
                        if (pane.Top != 0 || pane.AutoScroll) throw new Exception("Page scroll reset");
                        foreach (Control control in pane.Controls)
                        {
                            var toggle = control as CheckBox;
                            if (toggle == null) continue;
                            using (var buffer = new Bitmap(toggle.Width, toggle.Height))
                            using (var graphics = Graphics.FromImage(buffer))
                            using (var paint = new PaintEventArgs(graphics, toggle.ClientRectangle))
                            {
                                graphics.Clear(Color.Magenta);
                                toggle.GetType().GetMethod("OnPaint", BindingFlags.NonPublic | BindingFlags.Instance)
                                    .Invoke(toggle, new object[] { paint });
                                if (buffer.GetPixel(0,0).ToArgb() != toggle.BackColor.ToArgb())
                                    throw new Exception("Stale switch background on page " + i);
                            }
                        }
                    }
                }
            }
        }
        Console.WriteLine("Settings pages and preference tests passed.");
    }
}
