using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;

// Single-frame capture. All WinRT types are resolved on demand so the same
// binary also starts on Windows 10 versions that predate desktop WGC.
internal static class GraphicsCapture
{
    [ComImport, Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IGraphicsCaptureItemInterop
    {
        void CreateForWindow(IntPtr window, ref Guid iid, out IntPtr item);
    }

    [ComImport, Guid("5B0D3235-4DBA-4D44-865E-8F1D0E4FD04D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMemoryBufferByteAccess
    {
        void GetBuffer(out IntPtr bytes, out uint capacity);
    }

    [DllImport("d3d11.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags,
        IntPtr levels, uint count, uint sdkVersion, out IntPtr device, IntPtr level, IntPtr context);

    [DllImport("d3d11.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgi, out IntPtr device);

    [DllImport("kernel32.dll", EntryPoint = "RtlMoveMemory")]
    private static extern void CopyMemory(IntPtr destination, IntPtr source, UIntPtr count);

    private static Type GraphicsType(string name)
    {
        return Type.GetType("Windows.Graphics." + name + ", Windows, ContentType=WindowsRuntime", true);
    }

    private static IDisposable CreateDevice()
    {
        IntPtr d3d = IntPtr.Zero, dxgi = IntPtr.Zero, device = IntPtr.Zero;
        try
        {
            const int hardware = 1, bgraSupport = 0x20, sdk = 7;
            Marshal.ThrowExceptionForHR(D3D11CreateDevice(IntPtr.Zero, hardware, IntPtr.Zero,
                bgraSupport, IntPtr.Zero, 0, sdk, out d3d, IntPtr.Zero, IntPtr.Zero));
            var iid = new Guid("54EC77FA-1377-44E6-8C32-88FD5F44C84C");
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(d3d, ref iid, out dxgi));
            Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi, out device));
            return (IDisposable)Marshal.GetObjectForIUnknown(device);
        }
        finally
        {
            if (device != IntPtr.Zero) Marshal.Release(device);
            if (dxgi != IntPtr.Zero) Marshal.Release(dxgi);
            if (d3d != IntPtr.Zero) Marshal.Release(d3d);
        }
    }

    // Called on a worker. A capability check that fails before touching any
    // window means WGC is unavailable. Access denied for a target is final.
    internal static Bitmap TryWindow(IntPtr hwnd, Size expectedSize, bool includeCursor)
    {
        if (hwnd == IntPtr.Zero || expectedSize.Width < 1 || expectedSize.Height < 1 ||
            (long)expectedSize.Width * expectedSize.Height > 64000000) return null;
        bool targeting = false;
        try
        {
            Type sessionType = GraphicsType("Capture.GraphicsCaptureSession");
            if (!(bool)sessionType.GetMethod("IsSupported").Invoke(null, null)) return null;
            PropertyInfo cursor = sessionType.GetProperty("IsCursorCaptureEnabled");
            if (cursor == null && !includeCursor) return null;
            Type itemType = GraphicsType("Capture.GraphicsCaptureItem");
            var factory = WindowsRuntimeMarshal.GetActivationFactory(itemType) as IGraphicsCaptureItemInterop;
            if (factory == null) return null;
            Guid iid = GraphicsType("Capture.IGraphicsCaptureItem").GUID;
            IntPtr pointer = IntPtr.Zero;
            object item = null;
            try
            {
                targeting = true;
                factory.CreateForWindow(hwnd, ref iid, out pointer);
                item = Marshal.GetObjectForIUnknown(pointer);
                object size = itemType.GetProperty("Size").GetValue(item, null);
                if (!Matches(size, expectedSize)) return null;
                Task<Bitmap> capture = ReadFrame(item, size, expectedSize, includeCursor, sessionType, cursor);
                if (capture.Wait(1500))
                    return capture.GetAwaiter().GetResult();

                // GPU readback owns the frame until its asynchronous copy is
                // complete. Let it unwind and dispose any late result.
                capture.ContinueWith(t =>
                {
                    if (t.IsFaulted) { t.Exception.Handle(error => true); return; }
                    if (!t.IsCanceled && t.Result != null) t.Result.Dispose();
                }, TaskScheduler.Default);
                return null;
            }
            finally
            {
                if (pointer != IntPtr.Zero) Marshal.Release(pointer);
                GC.KeepAlive(item);
            }
        }
        catch (Exception error)
        {
            Exception cause = error.GetBaseException();
            if (targeting && (cause is UnauthorizedAccessException || cause.HResult == unchecked((int)0x80070005)))
                throw new UnauthorizedAccessException("Windows запретила захват этого окна.", cause);
            if (cause is OutOfMemoryException) throw;
            return null;
        }
    }

    private static bool Matches(object size, Size expected)
    {
        return (int)size.GetType().GetField("Width").GetValue(size) == expected.Width &&
               (int)size.GetType().GetField("Height").GetValue(size) == expected.Height;
    }

    private static async Task<Bitmap> ReadFrame(object item, object size, Size expected, bool includeCursor,
        Type sessionType, PropertyInfo cursor)
    {
        Type poolType = GraphicsType("Capture.Direct3D11CaptureFramePool");
        Type frameType = GraphicsType("Capture.Direct3D11CaptureFrame");
        object format = Enum.Parse(GraphicsType("DirectX.DirectXPixelFormat"), "B8G8R8A8UIntNormalized");
        using (var device = CreateDevice())
        using (var pool = (IDisposable)poolType.GetMethod("CreateFreeThreaded").Invoke(null,
            new object[] { device, format, 1, size }))
        using (var session = (IDisposable)poolType.GetMethod("CreateCaptureSession").Invoke(pool, new[] { item }))
        {
            if (cursor != null) cursor.SetValue(session, includeCursor, null);
            sessionType.GetMethod("StartCapture").Invoke(session, null);
            MethodInfo next = poolType.GetMethod("TryGetNextFrame");
            Stopwatch clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < 650)
            {
                using (var frame = (IDisposable)next.Invoke(pool, null))
                {
                    if (frame == null) { Thread.Sleep(8); continue; }
                    if (!Matches(frameType.GetProperty("ContentSize").GetValue(frame, null), expected)) return null;
                    using (var surface = (IDisposable)frameType.GetProperty("Surface").GetValue(frame, null))
                    using (var bitmap = await CopySurface(surface).ConfigureAwait(false))
                        return ReadPixels(bitmap, expected);
                }
            }
            return null;
        }
    }

    private static async Task<IDisposable> CopySurface(object surface)
    {
        Type software = GraphicsType("Imaging.SoftwareBitmap");
        object operation = software.GetMethod("CreateCopyFromSurfaceAsync",
            new[] { GraphicsType("DirectX.Direct3D11.IDirect3DSurface") }).Invoke(null, new[] { surface });
        Type extensions = Type.GetType("System.WindowsRuntimeSystemExtensions, System.Runtime.WindowsRuntime, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089", true);
        MethodInfo asTask = extensions.GetMethods().First(m => m.Name == "AsTask" && m.IsGenericMethodDefinition &&
            m.GetGenericArguments().Length == 1 && m.GetParameters().Length == 1 &&
            m.GetParameters()[0].ParameterType.Name == "IAsyncOperation`1");
        var task = (Task)asTask.MakeGenericMethod(software).Invoke(null, new[] { operation });
        await task.ConfigureAwait(false);
        return (IDisposable)task.GetType().GetProperty("Result").GetValue(task, null);
    }

    internal static Bitmap ReadPixels(object bitmap, Size expected)
    {
        Type software = GraphicsType("Imaging.SoftwareBitmap");
        if (software.GetProperty("BitmapPixelFormat").GetValue(bitmap, null).ToString() != "Bgra8") return null;
        Type bufferType = GraphicsType("Imaging.BitmapBuffer");
        object read = Enum.Parse(GraphicsType("Imaging.BitmapBufferAccessMode"), "Read");
        using (var buffer = (IDisposable)software.GetMethod("LockBuffer").Invoke(bitmap, new[] { read }))
        using (var reference = (IDisposable)bufferType.GetMethod("CreateReference").Invoke(buffer, null))
        {
            object plane = bufferType.GetMethod("GetPlaneDescription").Invoke(buffer, new object[] { 0 });
            if (!Matches(plane, expected)) return null;
            int first = (int)plane.GetType().GetField("StartIndex").GetValue(plane);
            int stride = (int)plane.GetType().GetField("Stride").GetValue(plane);
            IntPtr pixels;
            uint capacity;
            ((IMemoryBufferByteAccess)reference).GetBuffer(out pixels, out capacity);
            int row = checked(expected.Width * 4);
            long end = first + (long)(expected.Height - 1) * stride + row;
            if (pixels == IntPtr.Zero || first < 0 || stride < row || end > capacity || end > int.MaxValue) return null;
            var result = new Bitmap(expected.Width, expected.Height, PixelFormat.Format32bppRgb);
            try
            {
                var data = result.LockBits(new Rectangle(Point.Empty, expected), ImageLockMode.WriteOnly, result.PixelFormat);
                try
                {
                    for (int y = 0; y < expected.Height; y++)
                        CopyMemory(IntPtr.Add(data.Scan0, y * data.Stride), IntPtr.Add(pixels, first + y * stride), (UIntPtr)row);
                }
                finally { result.UnlockBits(data); }
                return result;
            }
            catch { result.Dispose(); throw; }
        }
    }
}
