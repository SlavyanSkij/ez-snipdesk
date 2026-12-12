using System;
using System.Drawing;
using System.Windows.Forms;

// Compile with src/*.cs and /main:EditorTests. Uses synthetic pixels only.
internal static class EditorTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    [STAThread]
    private static void Main()
    {
        var image = new Bitmap(320, 220);
        using (Graphics g = Graphics.FromImage(image))
            g.Clear(Color.Teal);
        using (var frame = CaptureFrame.FromImage(image))
        using (var overlay = new SelectionOverlay(frame, frame.Bounds, true))
        using (var e = new SelectionEditor(frame, frame.OriginalArea))
        {
            overlay.EditWholeImage();
            var bar = (SelectionToolbar)overlay.Controls[0];
            foreach (string name in new[] { "pen", "text", "oval", "number", "marker", "blur", "pixelate", "picker", "move" })
                bar.Items[name].PerformClick();
            Point a = frame.OriginalArea.Location + new Size(30, 30);
            Point b = a + new Size(50, 50);
            e.Tool = AnnotationTool.Cover;
            e.Begin(a);
            e.Finish(b);
            e.Tool = AnnotationTool.Select;
            e.Begin(a);
            e.Finish(b);
            Check(e.HasSelection, "Select moved cover");
            using (Bitmap result = e.CreateResult())
                Check(result.GetPixel(35, 35).ToArgb() == Color.Teal.ToArgb() &&
                    result.GetPixel(85, 85).ToArgb() == Color.Black.ToArgb(), "Move cover");
            e.DeleteSelected();
            e.Undo();
            e.Undo();
            e.Redo();
            using (Bitmap result = e.CreateResult())
                Check(result.GetPixel(85, 85).ToArgb() == Color.Black.ToArgb(), "Redo cover move");
            e.Tool = AnnotationTool.Text;
            e.AddText(a, "Old");
            e.AddText(a, "New");
            Check(!e.CanRedo && e.TextAt(a) == "New", "Replace text and discard redo");
            e.Undo();
            Check(e.TextAt(a) == "Old", "Undo text edit");
            e.Tool = AnnotationTool.Picker;
            e.Begin(b + new Size(5, 5));
            Check(e.ColorValue.ToArgb() == Color.Black.ToArgb(), "Picker uses composited image");
            foreach (AnnotationTool tool in new[] { AnnotationTool.Marker, AnnotationTool.Number,
                AnnotationTool.Oval, AnnotationTool.Blur, AnnotationTool.Pixelate })
            {
                e.Tool = tool;
                e.Begin(a);
                e.Finish(b + new Size(70, 70));
                e.Undo();
                e.Redo();
            }
            Console.WriteLine("Editor tests passed");
        }
    }
}
