using System;
using System.IO;
using System.Drawing;
using System.Diagnostics;
using System.Reflection;
using System.Windows.Forms;
using System.Drawing.Imaging;
internal static class TrayTests
{
    [STAThread]
    static void Main(string[] args)
    {
        Application.EnableVisualStyles();
        string dir = Path.Combine(args[0], "ScreenClip");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir,"updates.disabled"),"");
        Environment.SetEnvironmentVariable("LOCALAPPDATA", args[0]);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        Type type = typeof(TrayApp);
        using (var app = new TrayApp(null))
        using (var image = new Bitmap(400,200))
        using (var data = new MemoryStream())
        {
            Application.DoEvents();
            Console.WriteLine("Tray harness working set {0:F1} MiB", Process.GetCurrentProcess().WorkingSet64 / 1048576.0);
            type.GetMethod("RefreshScreens", flags).Invoke(app, null);
            var editor = (ToolStripMenuItem)type.GetField("editorSetting",flags).GetValue(app);
            editor.PerformClick();
            if (!editor.Checked || !File.Exists(Path.Combine(dir,"region-editor.enabled"))) throw new Exception("Editor setting");
            image.Save(data, ImageFormat.Png);
            var shot = new Shot(data.ToArray(), image.Size);
            Prefs.Current.Folder = dir;
            Prefs.Current.History = true;
            var history = (ShotHistory)type.GetField("history", flags).GetValue(app);
            history.Add(shot);
            type.GetMethod("RefreshHistory", flags).Invoke(app, null);
            var menu = (ToolStripMenuItem)type.GetField("historyMenu",flags).GetValue(app);
            if (menu.DropDownItems.Count != 1) throw new Exception("History");
            using (var settings = new SettingsForm(editor, (ToolStripMenuItem)type.GetField("updateSetting",flags).GetValue(app),
                (ToolStripMenuItem)type.GetField("screenChoice",flags).GetValue(app), delegate {}, delegate {}))
            {
                var field = type.GetField("preferences",flags);
                field.SetValue(app,settings);
                type.GetMethod("QueueCapture",flags).Invoke(app, new object[] {true,false});
                if (!((Timer)type.GetField("captureDelay",flags).GetValue(app)).Enabled)
                    throw new Exception("Settings blocked capture");
                field.SetValue(app,null);
            }
            type.GetMethod("RefreshHistory", flags).Invoke(app, null);
            ((Timer)type.GetField("captureDelay",flags).GetValue(app)).Stop();
            for (int i=0;i<3;i++) type.GetMethod("SaveCopy",flags).Invoke(app,new object[]{shot});
        }
        if (Directory.GetFiles(dir,"*.png").Length != 3 || Directory.GetFiles(dir,"*.tmp").Length != 0)
            throw new Exception("Pending saves on exit");
        Console.WriteLine("Tray settings, menu, timer, autosave checks passed.");
    }
}
