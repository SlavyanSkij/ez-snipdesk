using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

// The sequence check and both transfers happen under the same clipboard lock.
internal sealed class ClipboardPayload : IDisposable
{
    [DllImport("user32.dll")] internal static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] private static extern bool OpenClipboard(IntPtr owner);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern bool EmptyClipboard();
    [DllImport("user32.dll")] private static extern IntPtr SetClipboardData(uint format, IntPtr value);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern uint RegisterClipboardFormat(string name);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalAlloc(uint flags, UIntPtr size);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr memory);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(IntPtr memory);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalFree(IntPtr memory);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr bitmap);
    private IntPtr bitmap, png;
    internal ClipboardPayload(Bitmap image, byte[] bytes)
    {
        try
        {
            bitmap = image.GetHbitmap();
            png = GlobalAlloc(2, (UIntPtr)bytes.Length);
            IntPtr data = GlobalLock(png);
            if (data == IntPtr.Zero) throw new OutOfMemoryException();
            try { Marshal.Copy(bytes, 0, data, bytes.Length); }
            finally { GlobalUnlock(png); }
        }
        catch { Dispose(); throw; }
    }

    internal enum Result { Busy, Changed, Failed, Copied }

    internal Result Write(IntPtr owner, uint sequence)
    {
        uint format = RegisterClipboardFormat("PNG");
        if (format == 0) return Result.Failed;
        if (!OpenClipboard(owner)) return Result.Busy;
        try
        {
            if (sequence != GetClipboardSequenceNumber()) return Result.Changed;
            if (!EmptyClipboard()) return Result.Failed;
            if (SetClipboardData(format,png) != IntPtr.Zero) png = IntPtr.Zero;
            if (SetClipboardData(2,bitmap) != IntPtr.Zero) bitmap = IntPtr.Zero;
            return png == IntPtr.Zero && bitmap == IntPtr.Zero ? Result.Copied : Result.Failed;
        }
        finally { CloseClipboard(); }
    }

    public void Dispose()
    {
        if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
        if (png != IntPtr.Zero) GlobalFree(png);
        bitmap = png = IntPtr.Zero;
    }
}

internal sealed class CopyRetry : IDisposable
{
    private readonly Timer timer = new Timer { Interval = 80 };
    private Func<ClipboardPayload.Result> attempt;
    private Action<bool> done;
    private int tries;
    internal CopyRetry() { timer.Tick += delegate { Tick(); }; }
    internal void Start(Func<ClipboardPayload.Result> write, Action<bool> complete)
    {
        Cancel();
        attempt = write;
        done = complete;
        tries = 0;
        Tick();
    }
    internal void Tick()
    {
        if (attempt == null) return;
        ClipboardPayload.Result result;
        try { result = attempt(); }
        catch (ExternalException) { result = ClipboardPayload.Result.Failed; }
        if (result == ClipboardPayload.Result.Busy && ++tries < 12) timer.Start();
        else Finish(result == ClipboardPayload.Result.Copied);
    }
    private void Finish(bool ok)
    {
        timer.Stop();
        var action = done;
        done = null;
        attempt = null;
        if (action != null) action(ok);
    }
    internal bool Active { get { return done != null; } }
    internal void Cancel() { Finish(false); }
    public void Dispose() { Cancel(); timer.Dispose(); }
}

internal sealed partial class TrayApp
{
    private readonly CopyRetry retry = new CopyRetry();
    private readonly List<Shot> pendingShots = new List<Shot>();
    private readonly ToolStripMenuItem recovery = new ToolStripMenuItem("Нескопированные снимки");

    private void Recover(Shot shot, string reason)
    {
        if (!pendingShots.Contains(shot)) pendingShots.Add(shot);
        if (!closing && tray.Visible) ShowIssue(reason + " Открой «Нескопированные снимки» в трее, чтобы повторить или сохранить.");
    }

    private void RefreshRecovery()
    {
        recovery.Visible = pendingShots.Count != 0;
        while (recovery.DropDownItems.Count > 0) recovery.DropDownItems[0].Dispose();
        foreach (Shot item in pendingShots)
        {
            var entry = new ToolStripMenuItem(item.Label);
            foreach (string command in new[] { "Копировать", "Сохранить", "Удалить" })
                entry.DropDownItems.Add(command, null, delegate {
                    if (command == "Удалить") pendingShots.Remove(item);
                    else ShotAction(command, item);
                });
            recovery.DropDownItems.Add(entry);
        }
    }

    private void Deliver(Shot shot, ClipboardPayload payload, uint sequence, Bitmap preview)
    {
        retry.Start(() => payload.Write(hotkeys.Handle, sequence), delegate(bool copied)
        {
            payload.Dispose();
            using (preview)
            {
                if (!copied) { Recover(shot, "Буфер занят или уже изменился."); return; }
                if (!shot.SaveFailed) pendingShots.Remove(shot);
                if (Prefs.Sound) System.Media.SystemSounds.Asterisk.Play();
                if (preview == null || !Prefs.Notify || capturing) return;
                DismissNotice();
                notice = new ShotNotice(shot, ShotAction, preview);
                notice.FormClosed += delegate { notice = null; };
                notice.Show();
            }
        });
    }
}
