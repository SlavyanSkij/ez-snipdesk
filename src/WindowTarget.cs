using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;

internal static class WindowTarget
{
    internal static Rectangle ActiveBounds()
    {
        IntPtr active = GetForegroundWindow();
        return active == IntPtr.Zero || active == GetShellWindow() ? Rectangle.Empty : VisibleBounds(active);
    }

    private static Rectangle VisibleBounds(IntPtr window)
    {
        if (!IsWindowVisible(window) || IsIconic(window))
            return Rectangle.Empty;

        NativeRect bounds;
        if (DwmBounds(window, 9, out bounds, 16) != 0 && !GetWindowRect(window, out bounds))
            return Rectangle.Empty;
        if (bounds.Right <= bounds.Left || bounds.Bottom <= bounds.Top)
            return Rectangle.Empty;

        int cloaked;
        if (DwmInteger(window, 14, out cloaked, 4) == 0 && cloaked != 0)
            return Rectangle.Empty;

        var className = new StringBuilder(32);
        GetClassName(window, className, className.Capacity);
        if (className.ToString() == "WorkerW" || className.ToString() == "Progman")
            return Rectangle.Empty;
        return Rectangle.FromLTRB(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom);
    }

    public static Rectangle[] Snapshot()
    {
        var windows = new List<Rectangle>();
        IntPtr shell = GetShellWindow();
        EnumWindows(delegate(IntPtr window, IntPtr unused)
        {
            Rectangle rectangle = window == shell ? Rectangle.Empty : VisibleBounds(window);
            if (!rectangle.IsEmpty)
                windows.Add(rectangle);
            return true;
        }, IntPtr.Zero);
        return windows.ToArray();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }

    private delegate bool WindowCallback(IntPtr window, IntPtr parameter);

    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback, IntPtr parameter);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out NativeRect bounds);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr window, StringBuilder name, int capacity);
    [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")]
    private static extern int DwmBounds(IntPtr window, int attribute, out NativeRect bounds, int size);
    [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")]
    private static extern int DwmInteger(IntPtr window, int attribute, out int value, int size);
}
