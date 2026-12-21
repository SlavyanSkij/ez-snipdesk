using System;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;

// Interactive desktop only. Capture a neutral, owned window without using the clipboard.
internal sealed class LongCaptureTests : Form
{
    private int offset;
    protected override void OnPaint(PaintEventArgs e)
    {
        for (int y=0;y<Height;y++)
        {
            int row = y + offset;
            using (var pen = new Pen(Color.FromArgb(row%256,(row*13)%256,row/16)))
                e.Graphics.DrawLine(pen,0,y,Width,y);
        }
    }
    protected override void OnMouseWheel(MouseEventArgs e)
    {
        offset = Math.Min(240,offset+80);
        Refresh();
    }

    [STAThread]
    static int Main()
    {
        using (var test = new LongCaptureTests { ClientSize = new Size(480,450),
            StartPosition = FormStartPosition.CenterScreen, TopMost = true, ShowInTaskbar = false })
        {
            int result = 1;
            test.Shown += async delegate
            {
                try
                {
                    await Task.Delay(250);
                    if (Form.ActiveForm != test) throw new Exception("Test window is not active.");
                    var rect = test.RectangleToScreen(new Rectangle(30,40,360,320));
                    using (var progress = new ScrollProgress(rect))
                    using (var image = await progress.Run(true,new [] { Screen.FromControl(test).Bounds }))
                    {
                        if (image == null || image.Height != 560 || test.offset != 240)
                            throw new Exception("Automatic scroll failed");
                        Console.WriteLine("Live scroll of neutral window passed.");
                        result = 0;
                    }
                }
                catch (Exception ex) { Console.WriteLine(ex.Message); }
                finally { test.Close(); }
            };
            Application.Run(test);
            return result;
        }
    }
}
