using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Windows.Forms;

internal static class HistoryStoreTests
{
    private static readonly List<string> errors = new List<string>();
    private static string root, directory;
    private static void Check(bool success, string reason)
    {
        if (!success) throw new Exception(reason + " " + string.Join(" ", errors));
    }
    private static void WaitFor(Func<bool> done, string reason)
    {
        var clock = Stopwatch.StartNew();
        while (!done() && clock.ElapsedMilliseconds < 5000)
        {
            Application.DoEvents();
            Thread.Sleep(10);
        }
        Check(done(), reason);
    }
    private static Shot Sample(bool cover, int days)
    {
        using (var memory = new MemoryStream())
        using (var sample = new Bitmap(400, 200))
        {
            using (var g = Graphics.FromImage(sample)) g.Clear(cover ? Color.Black : Color.Teal);
            sample.Save(memory, ImageFormat.Png);
            return new Shot(memory.ToArray(), sample.Size, DateTime.Now.AddDays(-days)) {
                Original = new byte[2048], Marks = new byte[512], HasCover = cover };
        }
    }

    private static ShotHistory Open()
    {
        var store = new ShotHistory();
        store.Initialize(root,errors.Add);
        return store;
    }

    [STAThread]
    private static void Main(string[] args)
    {
        root = Path.Combine(args[0], Guid.NewGuid().ToString("N"));
        directory = Path.Combine(root, "history-v1");
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        Prefs.Load(root);
        Check(!Prefs.Current.PersistHistory && !Prefs.History, "Private defaults");
        using (var store = Open())
        {
            store.Add(Sample(false, 0));
            Check(store.Items.Count == 0, "Disabled");
            Prefs.Current.History = true;
            store.Add(Sample(false, 0));
            Check(store.Items.Count == 1, "Memory history");
            store.Add(new Shot(new byte[16777217], new Size(1,1)));
            Prefs.Current.HistoryMiB = 16;
            store.Trim();
            Check(store.Items.Count == 1 && store.Items[0].Size.Width == 400, "Byte budget");
            Check(!Directory.Exists(directory), "Disk opt-in required");
            Prefs.Current.PersistHistory = true;
            Prefs.Current.HistoryDays = 1;
            store.Add(Sample(false, 5));
            store.Add(Sample(true, 0));
            Check(store.Items.Count == 2, "Expiry");
            Prefs.Save();
            WaitFor(() => errors.Count != 0 || Directory.Exists(directory) && Directory.GetFiles(directory,"*.ezh").Length == 2, "Save");
            Check(errors.Count == 0, "DPAPI write");
        }
        Prefs.Load(root);
        Check(Prefs.Current.PersistHistory && Prefs.Current.HistoryDays == 1 && Prefs.Current.HistoryMiB == 16, "Options");
        int flattened = 0;
        foreach (string path in Directory.GetFiles(directory, "*.ezh"))
        {
            byte[] data = ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
            using (var reader = new BinaryReader(new MemoryStream(data)))
            {
                reader.BaseStream.Position = 20;
                reader.ReadBytes(reader.ReadInt32());
                if (reader.ReadInt32() == 0)
                {
                    Check(reader.ReadInt32() == 0 && reader.BaseStream.Position == data.Length, "Covered payload contains source");
                    flattened++;
                }
            }
        }
        Check(flattened == 1, "Exactly one flattened shot");
        using (var store = Open())
        {
            WaitFor(() => store.Items.Count == 2, "Restore");
            foreach (Shot shot in store.Items)
            using (Bitmap picture = shot.Open())
            {
                if (picture.GetPixel(0,0).ToArgb() == Color.Black.ToArgb())
                    Check(shot.Marks == null && shot.Original == null, "Covered source restored");
                else Check(shot.Marks.Length == 512 && shot.Original.Length == 2048, "Missing source");
            }
            store.Remove(store.Items[0]);
            WaitFor(() => Directory.GetFiles(directory, "*.ezh").Length == 1, "Remove");
        }
        File.WriteAllBytes(Path.Combine(directory,Guid.NewGuid().ToString("N")+".ezh"),new byte[120]);
        using (var store = Open())
        {
            WaitFor(() => store.Items.Count == 1 && errors.Count == 1, "Corrupt file isolation");
            store.Clear();
            WaitFor(() => Directory.GetFiles(directory).Length == 0, "Clear");
            store.Add(Sample(false,0));
            Prefs.Current.PersistHistory = false;
            store.Trim();
            Check(store.Items.Count == 1, "Disable persistence preserves RAM");
            Prefs.Current.History = false;
            store.Trim();
            Check(store.Items.Count == 0, "Disable clears RAM");
        }
        Check(Directory.GetFiles(directory).Length == 0, "Pending save survived disable");
        Console.WriteLine("History storage, DPAPI, cover privacy, expiry, trim, deletion and recovery passed.");
    }
}
