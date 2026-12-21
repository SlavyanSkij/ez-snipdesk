using System;
using System.Drawing;
using System.Reflection;

// Compile with src/*.cs and /main:TextModelTests. No desktop or clipboard access.
internal static class TextModelTests
{
    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
    }

    private static void Main()
    {
        var image = new Bitmap(400, 250);
        using (Graphics g = Graphics.FromImage(image))
            g.Clear(Color.White);
        Rectangle area = new Rectangle(25, 30, 320, 180);
        using (var frame = (CaptureFrame)Activator.CreateInstance(typeof(CaptureFrame),
            BindingFlags.NonPublic | BindingFlags.Instance, null,
            new object[] { new Rectangle(Point.Empty, image.Size), image }, null))
        using (var editor = new SelectionEditor(frame, area))
        using (var preview = new Bitmap(image.Width, image.Height))
        using (Graphics graphics = Graphics.FromImage(preview))
        {
            Rectangle box = new Rectangle(45, 50, 105, 50);
            editor.SetText(box, "Тест", Color.Blue, false);
            Rectangle bounds;
            string value;
            Color ink;
            Point grab = new Point(50, 55);
            Check(editor.TryText(grab, out bounds, out value, out ink) && bounds == box &&
                ink == Color.Blue && value == "Тест", "Overlay coordinates");
            editor.SetText(bounds, "Перенос слов и строк", Color.Red, true);
            Check(editor.TextAt(grab) == "Перенос слов и строк", "Replace text");
            editor.Undo();
            Check(editor.TextAt(grab) == "Тест", "Undo replacement");
            editor.Redo();
            using (Font shortText = SelectionEditor.FitText("ABC", box.Size))
            using (Font longText = SelectionEditor.FitText("Перенос слов и строк", box.Size))
                Check(shortText.Size > longText.Size && longText.Size > 1, "Fit and wrap");

            editor.Tool = AnnotationTool.Pen;
            Check(editor.HitObject(grab), "Hit text");
            editor.BeginSelection(grab);
            editor.Paint(graphics, area);
            Point end = new Point(500, 300);
            Rectangle dirty = editor.Move(end);
            editor.Paint(graphics, Rectangle.Intersect(area, dirty));
            int red = 0;
            for (int y = area.Top; y < area.Bottom; y++)
            for (int x = area.Left; x < area.Right; x++)
            {
                Color pixel = preview.GetPixel(x, y);
                if (x < 200) Check(pixel.ToArgb() == Color.White.ToArgb(), "Ghost on drag");
                if (pixel.R > pixel.G) red++;
            }
            Check(red > 20, "Live text preview");
            editor.Finish(end);
            Check(editor.Tool == AnnotationTool.Pen && !editor.HitObject(grab), "Independent selection");
            Check(editor.TryText(new Point(area.Right - 1, area.Bottom - 1), out bounds, out value, out ink)
                && area.Contains(bounds) && bounds.Size == box.Size, "Clamped text");
            editor.Undo();
            Check(editor.TextAt(grab) != null, "Undo drag");
            editor.BeginSelection(grab);
            editor.Move(end);
            editor.CancelStroke();
            Check(editor.TextAt(grab) != null, "Cancel drag");
            editor.SetText(box, "", Color.Red, true);
            Check(!editor.HitObject(grab), "Remove empty text");
            editor.Undo();
            editor.Tool = AnnotationTool.Arrow;
            editor.Begin(new Point(185,55)); editor.Finish(new Point(260,100));
            editor.Tool = AnnotationTool.Cover;
            editor.Begin(new Point(50,150)); editor.Finish(new Point(80,172));
            editor.Reframe(new Rectangle(30,35,310,175));
            using (var source = editor.Snapshot())
            using (var restored = new SelectionEditor(frame,new Rectangle(30,35,310,175)))
            {
                Check(source.HasCover,"Cover flag");
                restored.Restore(source.Marks);
                Check(restored.TextAt(grab) == editor.TextAt(grab),"Reopened caption");
                using(var first=editor.CreateResult())
                using(var second=restored.CreateResult())
                    for(int y=0;y<first.Height;y++)
                    for(int x=0;x<first.Width;x++)
                        Check(first.GetPixel(x,y)==second.GetPixel(x,y),"Layer pixel mismatch");
                var arrow = new Point(185,55);
                restored.BeginSelection(arrow); restored.Finish(arrow);
                restored.Restyle(Color.Green,8);
                Check(restored.SelectedWidth==8 && restored.SelectedColor.G==128,"Restyle existing arrow");
                restored.Undo(); restored.Redo();
                restored.BeginSelection(arrow); restored.Finish(arrow);
                restored.DeleteSelected();
                Check(!restored.HitObject(arrow),"Delete reopened arrow");
                restored.Undo();
                Check(restored.HitObject(arrow),"Undo deletion");
                restored.SetText(box,"После открытия",Color.Red,true);
                Check(restored.TextAt(grab)=="После открытия","Edit reopened text");
            }
        }
        Console.WriteLine("Text model tests passed.");
    }
}
