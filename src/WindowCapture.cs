using System;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed partial class TrayApp
{
    internal static Bitmap ChooseWindowFrame(Func<bool> current, Func<bool> blocked,
        Func<Bitmap> capture, Func<Bitmap> fallback)
    {
        if (!current()) return null;
        if (blocked()) throw new UnauthorizedAccessException();
        Bitmap result = capture();
        try
        {
            if (!current()) return null;
            if (blocked()) throw new UnauthorizedAccessException();
            if (result == null) result = fallback();
            if (!current()) return null;
            if (blocked()) throw new UnauthorizedAccessException();
            Bitmap owned = result;
            result = null;
            return owned;
        }
        finally { if (result != null) result.Dispose(); }
    }

    private async Task<bool> CaptureWindow(WindowTarget.Target target, CaptureFrame frozen, bool edit)
    {
        uint sequence = ClipboardPayload.GetClipboardSequenceNumber();
        Rectangle[] displays = Screen.AllScreens.Select(s => s.Bounds).ToArray();
        Rectangle bounds = Rectangle.Intersect(target.Bounds,SystemInformation.VirtualScreen);
        if (bounds.Width < 2 || bounds.Height < 2) { ShowIssue("Окно за пределами рабочего стола."); return false; }
        bool cursor = Prefs.IncludeCursor;
        bool visibleOnly = false;
        Bitmap image = await Task.Run(delegate
        {
            return ChooseWindowFrame(() => target.Current, () => target.Blocked,
                () => GraphicsCapture.TryWindow(target.Handle, target.Bounds.Size, cursor),
                delegate
                {
                    visibleOnly = true;
                    if (frozen != null)
                    {
                        var crop = bounds;
                        crop.Offset(-frozen.Bounds.Left,-frozen.Bounds.Top);
                        return frozen.Crop(crop);
                    }
                    var active = WindowTarget.Foreground();
                    if (active == null || active.Handle != target.Handle) return null;
                    using (var frame = CaptureFrame.Grab(displays, bounds, cursor)) return frame.TakeImage();
                });
        });
        if (image == null) { ShowIssue("Окно изменилось. Повтори захват."); return false; }
        if (closing) { image.Dispose(); return false; }
        if (!edit)
        {
            CopyImage(image, null, sequence, visibleOnly);
            return true;
        }
        using (var frame = CaptureFrame.FromImage(image))
        using (var overlay = new SelectionOverlay(frame,Screen.FromPoint(Cursor.Position).Bounds,true))
        {
            overlay.EditWholeImage();
            var result = overlay.ShowDialog();
            if (result == DialogResult.OK) CopyEdited(overlay);
            return result == DialogResult.OK || result == DialogResult.Yes;
        }
    }
}
