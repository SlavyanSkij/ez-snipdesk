using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

// Load WinRT on demand so the portable EXE can start without OCR language packs.
internal static class LocalOcr
{
    private static Type RuntimeType(string name)
    {
        return Type.GetType(name + ", Windows, ContentType=WindowsRuntime", true);
    }

    private static async Task<object> AwaitOperation(object operation, Type result)
    {
        Type extensions = Type.GetType("System.WindowsRuntimeSystemExtensions, System.Runtime.WindowsRuntime, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089", true);
        MethodInfo method = extensions.GetMethods().First(m => m.Name == "AsTask" &&
            m.IsGenericMethodDefinition && m.GetGenericArguments().Length == 1 &&
            m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType.Name == "IAsyncOperation`1");
        Task task = (Task)method.MakeGenericMethod(result).Invoke(null, new[] { operation });
        await task.ConfigureAwait(false);
        return task.GetType().GetProperty("Result").GetValue(task, null);
    }

    internal static async Task<string> Read(Bitmap image)
    {
        Type engineType = RuntimeType("Windows.Media.Ocr.OcrEngine");
        object engine = engineType.GetMethod("TryCreateFromUserProfileLanguages").Invoke(null, null);
        if (engine == null) throw new InvalidOperationException("Установи распознавание текста для своего языка в Windows.");
        uint max = (uint)engineType.GetProperty("MaxImageDimension").GetValue(null, null);
        if (image.Width > max || image.Height > max)
            throw new InvalidOperationException("Для распознавания выбери область до " + max + " пикселей по каждой стороне.");
        Type software = RuntimeType("Windows.Graphics.Imaging.SoftwareBitmap");
        Type format = RuntimeType("Windows.Graphics.Imaging.BitmapPixelFormat");
        Type buffer = RuntimeType("Windows.Security.Cryptography.CryptographicBuffer");
        byte[] bytes = new byte[checked(image.Width * image.Height * 4)];
        var data = image.LockBits(new Rectangle(Point.Empty, image.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (int y = 0; y < image.Height; y++)
                System.Runtime.InteropServices.Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), bytes, y * image.Width * 4, image.Width * 4);
        }
        finally { image.UnlockBits(data); }
        object pixels = buffer.GetMethod("CreateFromByteArray").Invoke(null, new object[] { bytes });
        MethodInfo create = software.GetMethods().First(m => m.Name == "CreateCopyFromBuffer" && m.GetParameters().Length == 4);
        using (var bitmap = (IDisposable)create.Invoke(null, new object[] { pixels, Enum.Parse(format, "Bgra8"), image.Width, image.Height }))
        {
            Type result = RuntimeType("Windows.Media.Ocr.OcrResult");
            object operation = engineType.GetMethod("RecognizeAsync").Invoke(engine, new object[] { bitmap });
            object value = await AwaitOperation(operation, result).ConfigureAwait(false);
            return (string)result.GetProperty("Text").GetValue(value, null);
        }
    }
}
