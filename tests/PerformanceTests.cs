using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal static class PerformanceTests
{
    [DllImport("user32.dll")] static extern int GetGuiResources(IntPtr process, int kind);

    [STAThread]
    static void Main(string[] args)
    {
        Prefs.Load(args[0]);
        Application.EnableVisualStyles();
        Console.WriteLine("Displays: {0}", string.Join(", ", Array.ConvertAll(Screen.AllScreens, x => x.Bounds.ToString())));
        var process = Process.GetCurrentProcess();
        string settings = Path.Combine(args[0],"ScreenClip");
        Directory.CreateDirectory(settings);
        File.WriteAllText(Path.Combine(settings,"updates.disabled"),"");
        Environment.SetEnvironmentVariable("LOCALAPPDATA",args[0]);
        using (var app = new TrayApp(null))
        using (var stop = new Timer { Interval = 5000 })
        {
            Application.DoEvents();
            stop.Tick += delegate { stop.Stop(); app.ExitThread(); };
            double start = process.TotalProcessorTime.TotalMilliseconds;
            stop.Start();
            Application.Run(app);
            process.Refresh();
            Console.WriteLine("Idle 5s: CPU {0:F2}ms, working set {1:F1} MiB",
                process.TotalProcessorTime.TotalMilliseconds-start,process.WorkingSet64/1048576.0);
        }
        foreach (var size in new[] { new Size(1920,1080), new Size(2560,1440), new Size(3840,2160), new Size(4480,1440) })
        using (var image = new Bitmap(size.Width, size.Height, PixelFormat.Format24bppRgb))
        {
            var random = new Random(123);
            var bits = image.LockBits(new Rectangle(Point.Empty,size),ImageLockMode.WriteOnly,image.PixelFormat);
            var row = new byte[bits.Stride];
            for (int y=0;y<size.Height;y++) {
                random.NextBytes(row);
                Marshal.Copy(row,0,IntPtr.Add(bits.Scan0,y*bits.Stride),row.Length);
            }
            image.UnlockBits(bits);
            double[] legacy = new double[5], baseline = new double[5], times = new double[5], ui = new double[5], overlay = new double[5];
            for (int i=-1;i<5;i++)
            {
                int k = Math.Max(0,i);
                using (var png = new MemoryStream())
                {
                    var clock = Stopwatch.StartNew();
                    TrayApp.CreateImageData(image,png);
                    legacy[k] = clock.Elapsed.TotalMilliseconds;
                    using (var payload = new ClipboardPayload(image,png.ToArray()))
                    using (var thumb = new Bitmap(image,156,(int)(156.0*image.Height/image.Width)))
                        baseline[k] = clock.Elapsed.TotalMilliseconds;
                    clock.Restart();
                    var work = PreparedShot.Queue(System.Threading.Tasks.Task.FromResult(0),(Bitmap)image.Clone(),true,DateTime.Now);
                    ui[k] = clock.Elapsed.TotalMilliseconds;
                    using (var job = work.GetAwaiter().GetResult())
                    {
                        times[k] = clock.Elapsed.TotalMilliseconds;
                        if(job.Payload == null || job.Preview == null) throw new Exception("Missing payload");
                    }
                }
                using (var frame = CaptureFrame.FromImage((Bitmap)image.Clone()))
                {
                    var clock = Stopwatch.StartNew();
                    using (var view = new SelectionOverlay(frame, Screen.PrimaryScreen.Bounds,true))
                        overlay[k] = clock.Elapsed.TotalMilliseconds;
                }
            }
            Array.Sort(baseline); Array.Sort(legacy); Array.Sort(times); Array.Sort(ui); Array.Sort(overlay);
            GC.Collect(); GC.WaitForPendingFinalizers(); process.Refresh();
            Console.WriteLine("Legacy UI {0:F2}ms, synchronous equivalent {1:F2}ms",legacy[2],baseline[2]);
            Console.WriteLine("{0} prepared {1:F2}ms UI {2:F2}ms overlay ctor {3:F2}ms GDI {4}",size,times[2],ui[2],overlay[2],GetGuiResources(process.Handle,0));
        }
        int before = GetGuiResources(process.Handle,0);
        for (int i=0;i<400;i++)
        {
            using (var job = PreparedShot.Queue(System.Threading.Tasks.Task.FromResult(0),new Bitmap(480,240),true,DateTime.Now).Result)
                if (job.Payload == null) throw new Exception("GDI allocation failed");
        }
        GC.Collect(); GC.WaitForPendingFinalizers();
        int after = GetGuiResources(process.Handle,0);
        Console.WriteLine("400 jobs, GDI {0} -> {1}",before,after);
        if (after > before + 2) throw new Exception("GDI growth");
    }
}
