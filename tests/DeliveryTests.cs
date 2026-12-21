using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

internal static class DeliveryTests
{
    [DllImport("user32.dll")] static extern bool OpenClipboard(IntPtr handle);
    [DllImport("user32.dll")] static extern bool CloseClipboard();

    [STAThread]
    static void Main(string[] args)
    {
        string profile = Directory.CreateDirectory(Path.Combine(args[0],"delivery")).FullName;
        string folder = Directory.CreateDirectory(Path.Combine(profile,"ScreenClip")).FullName;
        Environment.SetEnvironmentVariable("LOCALAPPDATA",profile);
        File.WriteAllText(Path.Combine(folder,"updates.disabled"),"");
        using (var app = new TrayApp(null))
        using (var owner = new Control())
        {
            IntPtr hwnd = owner.Handle;
            Application.DoEvents();
            Prefs.Current.AutoSave = Prefs.Current.History = true;
            Prefs.Current.Notify = false;
            Prefs.Current.Folder = folder;
            Prefs.Current.Limit = 20;
            var flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var type = typeof(TrayApp);
            var history = (ShotHistory)type.GetField("history",flags).GetValue(app);
            var pending = (System.Collections.Generic.List<Shot>)type.GetField("pendingShots",flags).GetValue(app);
            var copy = type.GetMethod("CopyImage",flags);
            // Never empty or inspect the user's clipboard. Use a sequence far outside the test interval.
            uint stale = ClipboardPayload.GetClipboardSequenceNumber() ^ 0x80000000u;
            using (var image = new Bitmap(60,40))
            using (var payload = new ClipboardPayload(image,new byte[] {1}))
            {
                if (OpenClipboard(hwnd))
                {
                    try
                    {
                        var test = System.Threading.Tasks.Task.Run(() => payload.Write(IntPtr.Zero,stale));
                        if (test.Result != ClipboardPayload.Result.Busy) throw new Exception("Lock was ignored");
                    }
                    finally { CloseClipboard(); }
                    if (payload.Write(hwnd,stale) != ClipboardPayload.Result.Changed) throw new Exception("Stale write");
                    Console.WriteLine("OS lock and stale clipboard rejected.");
                }
                else Console.WriteLine("SKIP native clipboard lock: clipboard unavailable.");
            }
            for (int i=0;i<12;i++)
            {
                var image = new Bitmap(240,150);
                image.SetPixel(0,0,Color.FromArgb(i,22,44));
                copy.Invoke(app,new object[] {image,null,stale,false});
            }
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while(clock.ElapsedMilliseconds<8000 && (history.Items.Count!=12 || pending.Count!=12 ||
                (int)type.GetField("queued",flags).GetValue(app)!=0))
            {
                Application.DoEvents();
                Thread.Sleep(10);
            }
            if (Directory.GetFiles(folder,"*.png").Length!=12 || history.Items.Count!=12 || pending.Count!=12)
                throw new Exception("Delivery dropped shots");
            var seen = new bool[12];
            foreach(var shot in history.Items)
            using(var image=shot.Open()) seen[image.GetPixel(0,0).R]=true;
            if(Array.IndexOf(seen,false)>=0) throw new Exception("Frame replaced");
            Console.WriteLine("12 rapid captures preserved in files, history and recovery.");
        }
    }
}
