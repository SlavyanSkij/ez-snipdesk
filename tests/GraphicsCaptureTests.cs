using System;
using System.Drawing;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;

internal static class GraphicsCaptureTests
{
    private static void Check(bool success, string reason)
    {
        if (!success) throw new Exception(reason);
    }

    [STAThread]
    private static void Main(string[] args)
    {
        Check(GraphicsCapture.TryWindow(IntPtr.Zero, new Size(800, 600), true) == null, "Missing HWND");
        Check(GraphicsCapture.TryWindow(new IntPtr(1), Size.Empty, false) == null, "Invalid area");
        Check(GraphicsCapture.TryWindow(new IntPtr(1), new Size(32000,32000), true) == null, "Allocation limit");
        TestPixels();
        TestPool();
        using (var window = new Form { FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false,
            StartPosition = FormStartPosition.CenterScreen, BackColor = Color.SteelBlue, ClientSize = new Size(320, 240) })
        using (var cover = new Form { FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false,
            StartPosition = FormStartPosition.Manual, BackColor = Color.Gold, ClientSize = new Size(180, 120) })
        {
            window.Show();
            cover.Location = new Point(window.Left + 70, window.Top + 60);
            cover.Show(window);
            Application.DoEvents();
            IntPtr hwnd = window.Handle;
            Size size = window.Size;
            var task = Task.Run(() => GraphicsCapture.TryWindow(hwnd, size, false));
            while (!task.IsCompleted) { Application.DoEvents(); System.Threading.Thread.Sleep(10); }
            using (var image = task.GetAwaiter().GetResult())
            {
                if (image == null)
                {
                    if (args.Contains("-RequireWgc") || SupportsWindowCapture())
                        throw new Exception("WGC did not return a frame");
                    Console.WriteLine("SKIP live WGC: window capture not available or access restricted.");
                }
                else
                {
                    Check(image.Size == size, "Window dimensions");
                    Check(image.GetPixel(size.Width / 2, size.Height / 2).ToArgb() == Color.SteelBlue.ToArgb(),
                        "Unexpected covering window");
                    Console.WriteLine("Live WGC returned the underlying window");
                }
            }
        }
        Console.WriteLine("Graphics capture guard checks passed");
    }

    private static bool SupportsWindowCapture()
    {
        Type type = Type.GetType("Windows.Graphics.Capture.GraphicsCaptureSession, Windows, ContentType=WindowsRuntime");
        if (type == null || type.GetProperty("IsCursorCaptureEnabled") == null) return false;
        try { return (bool)type.GetMethod("IsSupported").Invoke(null, null); }
        catch (TargetInvocationException e)
        {
            if (!(e.GetBaseException() is UnauthorizedAccessException)) throw;
            return false;
        }
    }

    private static void TestPool()
    {
        Type pool = Type.GetType("Windows.Graphics.Capture.Direct3D11CaptureFramePool, Windows, ContentType=WindowsRuntime");
        if (pool == null || pool.GetMethod("CreateFreeThreaded") == null)
        {
            Console.WriteLine("SKIP frame pool: unsupported Windows version");
            return;
        }
        Type format = Type.GetType("Windows.Graphics.DirectX.DirectXPixelFormat, Windows, ContentType=WindowsRuntime", true);
        object size = Activator.CreateInstance(Type.GetType("Windows.Graphics.SizeInt32, Windows, ContentType=WindowsRuntime", true));
        size.GetType().GetField("Width").SetValue(size, 16);
        size.GetType().GetField("Height").SetValue(size, 16);
        try
        {
            MethodInfo create = typeof(GraphicsCapture).GetMethod("CreateDevice", BindingFlags.Static | BindingFlags.NonPublic);
            using (var device = (IDisposable)create.Invoke(null, null))
            using (var frames = (IDisposable)pool.GetMethod("CreateFreeThreaded").Invoke(null,
                new object[] { device, Enum.Parse(format, "B8G8R8A8UIntNormalized"), 1, size }))
                Check(frames != null, "Empty frame pool");
        }
        catch (TargetInvocationException error)
        {
            if (SupportsWindowCapture()) throw;
            Console.WriteLine("SKIP frame pool: {0}", error.GetBaseException().Message);
            return;
        }
        Console.WriteLine("D3D11 device and WinRT frame pool passed");
    }

    private static void TestPixels()
    {
        Type software = Type.GetType("Windows.Graphics.Imaging.SoftwareBitmap, Windows, ContentType=WindowsRuntime");
        if (software == null) { Console.WriteLine("SKIP SoftwareBitmap: unavailable"); return; }
        var size = new Size(17, 13);
        var bytes = new byte[size.Width * size.Height * 4];
        for (int i = 0; i < bytes.Length; i += 4)
        {
            bytes[i] = 45;
            bytes[i + 1] = (byte)(i / 4);
            bytes[i + 2] = 155;
            bytes[i + 3] = 255;
        }
        Type crypto = Type.GetType("Windows.Security.Cryptography.CryptographicBuffer, Windows, ContentType=WindowsRuntime", true);
        Type format = Type.GetType("Windows.Graphics.Imaging.BitmapPixelFormat, Windows, ContentType=WindowsRuntime", true);
        object input = crypto.GetMethod("CreateFromByteArray").Invoke(null, new object[] { bytes });
        MethodInfo create = software.GetMethods().First(m => m.Name == "CreateCopyFromBuffer" && m.GetParameters().Length == 4);
        using (var source = (IDisposable)create.Invoke(null, new object[] { input, Enum.Parse(format, "Bgra8"), size.Width, size.Height }))
        {
            Check(GraphicsCapture.ReadPixels(source, new Size(16, 13)) == null, "Reject resized frame");
            using (var result = GraphicsCapture.ReadPixels(source, size))
                for (int y = 0; y < size.Height; y++)
                    for (int x = 0; x < size.Width; x++)
                        Check(result.GetPixel(x, y).ToArgb() == Color.FromArgb(155, y * size.Width + x, 45).ToArgb(),
                            "Pixel order and row alignment");
        }
        Console.WriteLine("WinRT BGRA readback passed");
    }
}
