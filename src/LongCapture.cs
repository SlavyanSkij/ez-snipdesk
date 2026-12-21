using System;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed partial class TrayApp
{
    private ToolStripMenuItem LongCaptureMenu()
    {
        var item = new ToolStripMenuItem("Длинный снимок");
        item.DropDownItems.Add("Прокручивать автоматически", null, delegate { StartLongCapture(true); });
        item.DropDownItems.Add("Прокручивать вручную", null, delegate { StartLongCapture(false); });
        return item;
    }

    private async void StartLongCapture(bool automatic)
    {
        if (capturing || preferences != null || updateDialog != null || hotkeySettings != null || !HasCapacity()) return;
        captureDelay.Stop();
        capturing = true;
        try
        {
            DismissNotice();
            await Task.Delay(200);
            Rectangle[] screens = Screen.AllScreens.Select(s => s.Bounds).ToArray();
            Rectangle bounds;
            using (var desktop = CaptureFrame.Grab(screens))
            using (var overlay = new SelectionOverlay(desktop,Screen.FromPoint(Cursor.Position).Bounds,false))
            {
                if (overlay.ShowDialog() != DialogResult.OK) return;
                bounds = overlay.Selection;
                bounds.Offset(desktop.Bounds.Location);
            }
            if (bounds.Width < 64 || bounds.Height < 160 || (long)bounds.Width * bounds.Height > 12*1024*1024)
            {
                ShowIssue("Выдели содержимое окна от 64 × 160 до 12 мегапикселей.");
                return;
            }
            DwmFlush();
            using (var progress = new ScrollProgress(bounds))
            using (var result = await progress.Run(automatic, screens))
            {
                if (result == null) return;
                using (var frame = CaptureFrame.FromImage(result))
                using (var overlay = new SelectionOverlay(frame, Screen.FromPoint(Cursor.Position).Bounds,true))
                {
                    overlay.EditWholeImage();
                    if (overlay.ShowDialog() == DialogResult.OK) CopyEdited(overlay);
                }
            }
        }
        catch (Exception ex) { ShowIssue("Длинный снимок остановлен. " + ex.Message); }
        finally { capturing = false; }
    }
}

internal sealed class ScrollProgress : Form
{
    private readonly Rectangle area;
    private readonly Label label = new Label { Bounds = new Rectangle(10,9,242,38) };
    private readonly Timer timer = new Timer { Interval = 35 };
    private readonly Point center;
    private IntPtr target, child;
    private uint pid;
    private Rectangle original;
    private bool stop, cancel;
    protected override bool ShowWithoutActivation { get { return true; } }
    protected override CreateParams CreateParams
    {
        get { var p = base.CreateParams; p.ExStyle |= 0x08000000; return p; }
    }

    internal ScrollProgress(Rectangle region)
    {
        area = region;
        center = new Point(area.Left+area.Width/2,area.Top+area.Height/2);
        TopMost = true;
        ShowInTaskbar = false;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ClientSize = new Size(430,54);
        var done = new Button { Text = "Готово", Bounds = new Rectangle(254,9,74,34) };
        var abort = new Button { Text = "Отмена", Bounds = new Rectangle(334,9,86,34) };
        done.Click += delegate { stop = true; };
        abort.Click += delegate { cancel = true; };
        Controls.AddRange(new Control[] {label,done,abort});
        Prefs.Apply(this);
        timer.Tick += delegate
        {
            if (GetAsyncKeyState(27) < 0) cancel = true;
            if (target != IntPtr.Zero && !Controlled()) stop = true;
        };
    }

    internal static Point Place(Rectangle region, Rectangle[] screens, Size size)
    {
        foreach (var screen in screens)
        foreach (int x in new[] { screen.Right-size.Width-6, screen.Left+6 })
        foreach (int y in new[] { screen.Top+6, screen.Bottom-size.Height-6 })
        {
            var box = new Rectangle(new Point(x,y),size);
            if (screen.Contains(box) && !region.IntersectsWith(Rectangle.Inflate(box,4,4))) return box.Location;
        }
        return new Point(region.Left+6,region.Top+6);
    }

    private bool Controlled()
    {
        uint current;
        return GetForegroundWindow() == target && GetAncestor(child,2) == target &&
            GetWindowThreadProcessId(target,out current) != 0 && current == pid &&
            global::WindowTarget.ActiveBounds() == original && WindowFromPoint(center) == child;
    }

    private bool Wheel()
    {
        IntPtr result;
        int point = (center.X & 65535) | (center.Y << 16);
        // Address only the selected control. Never inject input into the foreground queue.
        return Controlled() && SendMessageTimeout(child,0x020A,new IntPtr(-120 << 16),
            new IntPtr(point),2,200,out result) != IntPtr.Zero;
    }

    private CaptureFrame Read(Rectangle[] screens)
    {
        bool hide = Visible && Bounds.IntersectsWith(area);
        if (hide) { Hide(); DwmFlush(); }
        try
        {
            if (!Controlled()) throw new InvalidOperationException("Окно изменилось.");
            return CaptureFrame.Grab(screens,area,false);
        }
        finally { if (hide) Show(); }
    }

    internal async Task<Bitmap> Run(bool automatic, Rectangle[] screens)
    {
        child = WindowFromPoint(center);
        IntPtr root = GetAncestor(child,2);
        if (child == IntPtr.Zero || root == IntPtr.Zero || root == GetDesktopWindow() || root == GetShellWindow())
            throw new InvalidOperationException("Выдели прокручиваемую часть окна.");
        Location = Place(area,Screen.AllScreens.Select(s=>s.WorkingArea).ToArray(),Size);
        label.Text = "Подготовка…  Esc — отмена";
        Show();
        timer.Start();
        bool registered = RegisterHotKey(Handle,71,0x4000,27);
        try
        {
            if (GetForegroundWindow() != root) SetForegroundWindow(root);
            await Task.Delay(300);
            if (cancel || stop) return null;
            target = root;
            GetWindowThreadProcessId(target,out pid);
            original = global::WindowTarget.ActiveBounds();
            if (original.IsEmpty || !original.Contains(center) || !Controlled())
                throw new InvalidOperationException("Активируй окно и повтори выделение.");
            using (var first = Read(screens))
            using (var join = new ScrollJoiner(first.Image))
            {
                int count = 1, same = 0;
                string reason = null;
                while (!stop && !cancel && count < 150)
                {
                    label.Text = (automatic ? "Автопрокрутка" : "Прокручивай вниз по шагу") +
                        "\nКадров " + count + "  ·  " + join.Height + " px  ·  Esc — отмена";
                    if (!Controlled()) break;
                    if (automatic && !Wheel()) { reason = "Окно не приняло прокрутку. Попробуй ручной режим."; break; }
                    await Task.Delay(automatic ? 470 : 430);
                    if (stop || cancel || !Controlled()) break;
                    try
                    {
                        using (var next = Read(screens))
                        {
                            if (!Controlled()) break;
                            if (await Task.Run(() => join.Append(next.Image))) { count++; same = 0; }
                            else if (automatic && ++same >= 3)
                            {
                                if (count == 1) reason = "Кадр не меняется. Проверь область или попробуй ручной режим.";
                                break;
                            }
                        }
                    }
                    catch (Exception error) { reason = error.Message; break; }
                }
                Hide();
                if (cancel) return null;
                if (reason != null) MessageBox.Show(reason + "\nОткрою собранную часть.",Brand.Name,
                    MessageBoxButtons.OK,MessageBoxIcon.Information);
                return await Task.Run(() => join.Finish());
            }
        }
        finally
        {
            timer.Stop();
            if (registered) UnregisterHotKey(Handle,71);
            Hide();
        }
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == 0x312 && message.WParam.ToInt32() == 71) { cancel = true; return; }
        base.WndProc(ref message);
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing) timer.Dispose();
        base.Dispose(disposing);
    }

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hwnd,int id,uint modifiers,uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hwnd,int id);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr h,uint flag);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetDesktopWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h,out uint id);
    [DllImport("user32.dll")] private static extern IntPtr SendMessageTimeout(IntPtr h,uint msg,IntPtr wp,IntPtr lp,uint flags,uint timeout,out IntPtr result);
    [DllImport("dwmapi.dll")] private static extern int DwmFlush();
}
