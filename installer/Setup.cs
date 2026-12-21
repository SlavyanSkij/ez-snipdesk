using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyVersion("1.1.0.0")]
[assembly: AssemblyFileVersion("1.1.0.0")]
[assembly: AssemblyInformationalVersion("1.1")]
[assembly: AssemblyTitle("EZ SnipDesk Setup")]

internal static class Setup
{
    [STAThread]
    static int Main()
    {
        try
        {
            string target;
            bool acquired;
            using (var guard = new Mutex(true, @"Local\ScreenClip.3BDC12", out acquired))
            {
                if (!acquired)
                    throw new InvalidOperationException("Закрой EZ SnipDesk через «Выход» в трее и повтори установку.");
                try
                {
                    target = Install(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        Environment.GetFolderPath(Environment.SpecialFolder.Programs));
                }
                finally { guard.ReleaseMutex(); }
            }
            Process.Start(new ProcessStartInfo(target) { WorkingDirectory = Path.GetDirectoryName(target), UseShellExecute = false });
            MessageBox.Show("EZ SnipDesk установлен. Значок программы ищи в трее.\nCtrl+Shift+F9 — снимок области.", "EZ SnipDesk");
            return 0;
        }
        catch (Exception error)
        {
            MessageBox.Show(error.Message, "EZ SnipDesk — установка", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    internal static string Install(string local, string programs)
    {
        if (String.IsNullOrEmpty(local) || String.IsNullOrEmpty(programs))
            throw new IOException("Недоступны папки текущего пользователя.");
        string folder = Path.Combine(local, "Programs", "EZ SnipDesk");
        Directory.CreateDirectory(folder);
        string target = Path.Combine(folder, "EZ SnipDesk.exe");
        string temp = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var input = Assembly.GetExecutingAssembly().GetManifestResourceStream("Payload"))
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
                input.CopyTo(output);
            if (File.Exists(target))
            {
                if (AssemblyName.GetAssemblyName(target).Version > AssemblyName.GetAssemblyName(temp).Version)
                    throw new IOException("Уже установлена более новая версия EZ SnipDesk.");
                File.Replace(temp, target, target + ".bak");
            }
            else File.Move(temp, target);
        }
        finally { File.Delete(temp); }

        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
        dynamic shortcut = shell.CreateShortcut(Path.Combine(programs, "EZ SnipDesk.lnk"));
        shortcut.TargetPath = target;
        shortcut.WorkingDirectory = folder;
        shortcut.Arguments = "";
        shortcut.Save();
        return target;
    }
}
