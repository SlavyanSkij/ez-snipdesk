using System;
using System.Drawing;

internal static class WindowCaptureTests
{
    static void Main()
    {
        int fallback = 0;
        Func<Bitmap> gdi = delegate { fallback++; return new Bitmap(9,8); };
        Func<Bitmap> modern = () => new Bitmap(7,6);
        using (var result = TrayApp.ChooseWindowFrame(()=>true,()=>false,modern,gdi))
            if (result.Width != 7 || fallback != 0) throw new Exception("Window capture priority");
        using (var result = TrayApp.ChooseWindowFrame(()=>true,()=>false,()=>null,gdi))
            if (result.Width != 9 || fallback != 1) throw new Exception("Fallback");
        int calls = 0;
        using (var result = TrayApp.ChooseWindowFrame(()=>++calls==1,()=>false,modern,gdi))
            if (result != null) throw new Exception("Stale target");
        foreach (bool denyAtStart in new[]{true,false})
        {
            bool refused = false;
            calls = 0;
            try { TrayApp.ChooseWindowFrame(()=>true,()=>denyAtStart || ++calls>1,()=>null,gdi); }
            catch (UnauthorizedAccessException) { refused=true; }
            if (!refused || fallback!=1) throw new Exception("Protected window");
        }
        Console.WriteLine("Capture choice, stale and protected target checks passed.");
    }
}
