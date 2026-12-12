using System;
using System.Drawing;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal static class CaptionPaintTests
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr key, IntPtr data);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern uint GetPixel(IntPtr dc, int x, int y);

    [STAThread]
    static int Main()
    {
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        Application.EnableVisualStyles();
        try { TestTyping(); return 0; }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }

    private static void TestTyping()
    {
        using (var font = new Font("Segoe UI", 20, FontStyle.Bold, GraphicsUnit.Pixel))
        using (var host = new Form { ShowInTaskbar = false, ClientSize = new Size(400, 110) })
        {
            var background = new Bitmap(400, 110);
            using (var g = Graphics.FromImage(background)) g.Clear(Color.Teal);
            var type = typeof(SelectionOverlay).GetNestedType("CaptionInput", BindingFlags.NonPublic);
            var input = (TextBox)Activator.CreateInstance(type, new object[] { background });
            input.Multiline = true;
            input.BorderStyle = BorderStyle.None;
            input.Dock = DockStyle.Fill;
            input.ForeColor = Color.White;
            input.BackColor = Color.Black;
            input.Font = font;
            host.Controls.Add(input);
            host.Show();
            input.Focus();
            Application.DoEvents();
            foreach (char key in "Тест прозрачного фона\rВторая строка\rТретья строка\b")
            {
                SendMessage(input.Handle, 0x102, (IntPtr)key, IntPtr.Zero);
                // Inspect the unused end of each line before WM_PAINT hides any native fill.
                IntPtr dc = GetDC(input.Handle);
                try
                {
                    for (int y = 3; y < 97; y += 5)
                    {
                        uint pixel = GetPixel(dc, 380, y);
                        if (pixel == 0xffffff || pixel == 0xffffffff)
                            throw new Exception("Unexpected white line or unreadable pixel at " + y);
                    }
                }
                finally { ReleaseDC(input.Handle, dc); }
                input.Update();
            }
            if (!input.Visible || input.Lines.Length != 3 || input.Lines[2] != "Третья строк")
                throw new Exception("Multiline input or backspace failed");
            Console.WriteLine("Caption paint checks passed.");
        }
    }
}
