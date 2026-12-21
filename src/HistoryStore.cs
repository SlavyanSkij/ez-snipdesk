using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

// The UI owns the list and the index. Only the serial worker touches the disk.
// A pending write holds a weak reference so eviction also releases queued images.
internal sealed partial class ShotHistory
{
    private readonly Dictionary<Shot, string> files = new Dictionary<Shot, string>();
    private readonly System.Windows.Forms.Timer cleanup = new System.Windows.Forms.Timer { Interval = 60000 };
    private Task tail = Task.FromResult(0);
    private string directory;
    private Action<string> issue;
    private SynchronizationContext ui;
    private volatile bool disposed;
    private bool persistent;
    private volatile int generation;
    private bool wasEnabled;
    internal int Epoch { get; private set; }

    internal void Initialize(string settingsDirectory, Action<string> onError)
    {
        directory = Path.Combine(settingsDirectory, "history-v1");
        issue = onError;
        ui = SynchronizationContext.Current;
        cleanup.Tick += delegate { Trim(); };
        persistent = Prefs.History && Prefs.Current.PersistHistory;
        if (persistent)
        {
            int epoch = generation;
            long budget = Budget;
            int limit = Prefs.Limit;
            Queue(delegate { Load(epoch, budget, limit); });
        }
        Trim();
    }

    private void Post(Action action)
    {
        if (disposed) return;
        if (ui == null) action();
        else ui.Post(delegate { if (!disposed) action(); }, null);
    }

    private void Warn(string message)
    {
        if (issue != null) Post(delegate { issue(message); });
    }

    private void Queue(Action action)
    {
        Action run = delegate
        {
            try
            {
                if (Directory.Exists(directory) &&
                    (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException();
                action();
            }
            catch (Exception)
            {
                Warn("Не удалось обновить историю на диске. Проверь доступ к папке ScreenClip\\history-v1.");
            }
        };
        // Non-UI callers have no message pump to dispatch restored shots.
        if (ui == null) run();
        else tail = tail.ContinueWith(delegate(Task previous) { run(); }, TaskScheduler.Default);
    }

    private void SyncStore()
    {
        if (directory == null || disposed) return;
        if (wasEnabled && !Prefs.History) Epoch++;
        wasEnabled = Prefs.History;
        cleanup.Enabled = Prefs.History && Prefs.Current.HistoryDays > 0;
        bool enabled = Prefs.History && Prefs.Current.PersistHistory;
        if (persistent && !enabled) Purge();
        persistent = enabled;
        if (!persistent) return;
        // A first opt-in may include older in-memory entries. Write them oldest first
        // so the latest file also represents the latest capture on the next launch.
        for (int i = items.Count - 1; i >= 0; i--)
        {
            Shot shot = items[i];
            if (files.ContainsKey(shot)) continue;
            string path = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".ezh");
            files.Add(shot, path);
            int epoch = generation;
            var weak = new WeakReference(shot);
            Queue(delegate
            {
                Shot value = weak.Target as Shot;
                if (epoch != generation || value == null) return;
                Write(path, value);
            });
        }
    }

    private void Forget(Shot shot)
    {
        string path;
        if (!files.TryGetValue(shot, out path)) return;
        files.Remove(shot);
        Queue(delegate { File.Delete(path); });
    }

    private void Purge()
    {
        Epoch++;
        generation++;
        files.Clear();
        if (directory == null || disposed) return;
        Queue(delegate
        {
            if (!Directory.Exists(directory)) return;
            bool failed = false;
            foreach (string path in OwnFiles())
            {
                try { File.Delete(path); }
                catch (IOException) { failed = true; }
                catch (UnauthorizedAccessException) { failed = true; }
            }
            if (failed) Warn("Часть файлов истории не удалось удалить. Проверь папку ScreenClip\\history-v1.");
        });
    }

    private IEnumerable<string> OwnFiles()
    {
        foreach (string path in Directory.EnumerateFiles(directory))
        {
            string extension = Path.GetExtension(path);
            Guid id;
            if ((extension == ".ezh" || extension == ".tmp") &&
                Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out id))
                yield return path;
        }
    }

    private void Load(int epoch, long budget, int limit)
    {
        if (!Directory.Exists(directory)) return;
        bool failed = false;
        foreach (string path in OwnFiles().OrderByDescending(File.GetLastWriteTimeUtc))
        {
            if (epoch != generation || disposed) return;
            try
            {
                if (Path.GetExtension(path) == ".tmp" || limit <= 0 ||
                    new FileInfo(path).Length > budget + 4096)
                {
                    File.Delete(path);
                    continue;
                }
                Shot shot = Read(path);
                if (shot.Length > budget || Expired(shot))
                {
                    File.Delete(path);
                    continue;
                }
                budget -= shot.Length;
                limit--;
                Post(delegate
                {
                    if (epoch != generation || !persistent) return;
                    files.Add(shot, path);
                    items.Add(shot);
                    items.Sort((a,b) => b.Created.CompareTo(a.Created));
                    Trim();
                });
            }
            catch (Exception) { failed = true; }
        }
        if (failed) Warn("Часть истории не удалось прочитать. Проверь доступ к файлам и учётную запись Windows.");
    }

    // Only the final pixels may survive a restart when an opaque cover is present.
    private static void Write(string path, Shot shot)
    {
        byte[] source = shot.HasCover ? null : shot.Original;
        byte[] marks = shot.HasCover ? null : shot.Marks;
        int length = checked(32 + shot.png.Length + (source == null ? 0 : source.Length) +
            (marks == null ? 0 : marks.Length));
        byte[] plain = new byte[length];
        byte[] encrypted;
        try
        {
            using (var writer = new BinaryWriter(new MemoryStream(plain)))
            {
                writer.Write(0x31485A45); // EZH1
                writer.Write(shot.Created.ToUniversalTime().Ticks);
                writer.Write(shot.Size.Width);
                writer.Write(shot.Size.Height);
                foreach (byte[] bytes in new[] { shot.png, source, marks })
                {
                    writer.Write(bytes == null ? 0 : bytes.Length);
                    if (bytes != null) writer.Write(bytes);
                }
            }
            encrypted = ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser);
        }
        finally { Array.Clear(plain, 0, plain.Length); }
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string temporary = Path.ChangeExtension(path, ".tmp");
        bool created = false;
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                stream.Write(encrypted, 0, encrypted.Length);
                stream.Flush(true);
            }
            File.Move(temporary, path);
            created = false;
        }
        finally { if (created) File.Delete(temporary); }
    }

    private static Shot Read(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException();
        byte[] plain = ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
        try
        {
            using (var reader = new BinaryReader(new MemoryStream(plain, false)))
            {
                if (reader.ReadInt32() != 0x31485A45) throw new InvalidDataException();
                var created = new DateTime(reader.ReadInt64(), DateTimeKind.Utc).ToLocalTime();
                var size = new Size(reader.ReadInt32(), reader.ReadInt32());
                if (size.Width <= 0 || size.Height <= 0 || (long)size.Width * size.Height > 134217728)
                    throw new InvalidDataException();
                byte[] png = ReadPart(reader);
                if (png == null) throw new InvalidDataException();
                var shot = new Shot(png, size, created) { Original = ReadPart(reader), Marks = ReadPart(reader) };
                if (reader.BaseStream.Position != plain.Length) throw new InvalidDataException();
                return shot;
            }
        }
        finally { Array.Clear(plain, 0, plain.Length); }
    }

    private static byte[] ReadPart(BinaryReader reader)
    {
        int count = reader.ReadInt32();
        if (count < 0 || count > reader.BaseStream.Length - reader.BaseStream.Position)
            throw new InvalidDataException();
        return count == 0 ? null : reader.ReadBytes(count);
    }

    public void Dispose()
    {
        disposed = true;
        cleanup.Dispose();
        tail.GetAwaiter().GetResult();
        items.Clear();
        files.Clear();
    }
}
