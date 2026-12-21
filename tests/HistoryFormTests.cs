using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

internal static class HistoryFormTests
{
    [DllImport("user32.dll")] private static extern int GetGuiResources(IntPtr process, int kind);
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;

    private static void Check(bool success, string reason)
    {
        if (!success) throw new Exception(reason);
    }

    private static Shot Sample(Color background, int width, int height)
    {
        using (var stream = new MemoryStream())
        using (var image = new Bitmap(width, height))
        using (var canvas = Graphics.FromImage(image))
        {
            canvas.Clear(background);
            canvas.Flush();
            image.Save(stream, ImageFormat.Png);
            return new Shot(stream.ToArray(), image.Size);
        }
    }

    private static void WaitFor(Func<bool> ready)
    {
        var clock = Stopwatch.StartNew();
        while (!ready() && clock.ElapsedMilliseconds < 5000)
        {
            Application.DoEvents();
            Thread.Sleep(5);
        }
        Check(ready(), "History window timeout");
    }

    [STAThread]
    private static void Main(string[] args)
    {
        Application.EnableVisualStyles();
        Prefs.Load(args[0]);
        Prefs.Current.History = true;
        var process = Process.GetCurrentProcess();
        int baseline = 0;
        foreach (var theme in new[] { "Светлая", "Тёмная" })
        {
            Prefs.Current.Theme = theme;
            using (var history = new ShotHistory())
            {
                var prior = Sample(Color.Teal, 96, 720);
                var current = Sample(Color.Black, 720, 128);
                current.Original = Sample(Color.Red, 720, 128).png;
                current.HasCover = true;
                history.Add(prior);
                history.Add(current);
                using (var form = new HistoryForm(history))
                {
                    var list = form.Controls.OfType<ListBox>().Single();
                    var buttons = form.Controls.OfType<FlowLayoutPanel>().Single().Controls.Cast<Button>().ToList();
                    var previews = (Dictionary<Shot, Bitmap>)typeof(HistoryForm).GetField("previews", Hidden).GetValue(form);
                    form.Show();
                    WaitFor(() => previews.Count == 2);
                    Check(previews[current].GetPixel(30, 12).R == 0, "Preview revealed masked pixels");
                    Check(list.SelectedItem == current && list.BackColor == Prefs.Surface, "History order and theme");
                    Check(buttons.All(b => b.Width >= TextRenderer.MeasureText(b.Text, b.Font).Width), "Clipped button");
                    Check(!list.Bounds.IntersectsWith(buttons[0].Parent.Bounds), "Overlapping controls");
                    foreach (int dpi in new[] { 96, 144, 240 })
                    using (var row = new Bitmap(4 * dpi, dpi))
                    {
                        row.SetResolution(dpi, dpi);
                        using (var g = Graphics.FromImage(row))
                        {
                            var draw = new DrawItemEventArgs(g, list.Font, new Rectangle(Point.Empty, row.Size),
                                0, DrawItemState.Default, list.ForeColor, list.BackColor);
                            typeof(HistoryForm).GetMethod("DrawRow", Hidden).Invoke(form, new object[] { list, draw });
                            Check(row.GetPixel(dpi, dpi / 2).ToArgb() == Color.Black.ToArgb(), "Masked row at DPI " + dpi);
                        }
                    }
                    list.SelectedIndex = 1;
                    buttons.Single(b => (string)b.Tag == "Удалить").PerformClick();
                    Check(history.Items.Single() == current && list.SelectedItem == current &&
                        !buttons.Single(b => (string)b.Tag == "Склеить").Enabled && !previews.ContainsKey(prior), "Delete and refresh");
                    buttons.Single(b => (string)b.Tag == "Копировать").PerformClick();
                    Check(form.Command == "Копировать" && form.Selected == current && form.DialogResult == DialogResult.OK,
                        "Quick action");
                }
                history.Clear();
                using (var empty = new HistoryForm(history))
                {
                    empty.Show();
                    Application.DoEvents();
                    Check(empty.Controls.OfType<FlowLayoutPanel>().Single().Controls.Cast<Button>().All(b => !b.Enabled),
                        "Empty list actions");
                }
                using (var pending = new HistoryForm(history))
                {
                    history.Add(current);
                    pending.Show();
                    pending.Close();
                }
                Application.DoEvents();
                int count = GetGuiResources(process.Handle, 0);
                if (baseline == 0) baseline = count;
                Check(count <= baseline + 12, "Unreleased GDI handles");
            }
        }
        Console.WriteLine("History window, previews and cleanup passed.");
    }
}
