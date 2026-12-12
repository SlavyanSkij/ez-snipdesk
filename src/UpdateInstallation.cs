using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

internal sealed class UpdateInstallation
{
    internal const string AppMutex = @"Local\ScreenClip.3BDC12";
    private const string WorkerName = "worker.exe";
    private readonly string target;
    private readonly string root;
    private readonly string guardName;
    private string Worker { get { return Path.Combine(root, WorkerName); } }
    private string Payload { get { return Path.Combine(root, "package.exe"); } }
    private string Journal { get { return Path.Combine(root, "pending"); } }
    private string Accepted { get { return Path.Combine(root, "accepted"); } }
    private string Previous { get { return Path.Combine(root, "previous.exe"); } }
    private string Scratch { get { return Path.Combine(root, "write.tmp"); } }

    private sealed class Transaction
    {
        internal readonly string Token;
        internal readonly string OldHash;
        internal readonly string NewHash;

        internal Transaction(string token, string oldHash, string newHash)
        {
            Token = token;
            OldHash = oldHash;
            NewHash = newHash;
        }

        internal string EventName { get { return @"Local\EZSnipDesk.Update.Ready." + Token; } }
    }

    private UpdateInstallation(string executable)
    {
        target = Path.GetFullPath(executable);
        root = target + ".update";
        using (var sha = SHA256.Create())
            guardName = @"Global\EZSnipDesk.Update." + Convert.ToBase64String(sha.ComputeHash(
                Encoding.Unicode.GetBytes(target.ToUpperInvariant()))).Replace('/', '_');
    }

    internal static UpdateInstallation ForExecutable(string executable)
    {
        string name = Path.GetFileName(executable);
        return Regex.IsMatch(name, @"\AEZ(?: SnipDesk|\.SnipDesk(?:\.v[0-9]+(?:\.[0-9]+){1,3})?)\.exe\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) ? new UpdateInstallation(executable) : null;
    }

    internal async Task InstallAsync(UpdatePackage package, string downloaded)
    {
        Transaction transaction = await Task.Run(() => Prepare(package, downloaded));
        try
        {
            await Task.Run(() => HandOff(transaction, "--apply-update"));
        }
        catch
        {
            using (var guard = new Guard(guardName))
            {
                if (guard.Acquired)
                using (new DirectoryPins(root))
                {
                    ValidatePaths();
                    if (Matches(target, transaction.OldHash))
                        TryClearPending();
                }
            }
            throw;
        }
    }

    private Transaction Prepare(UpdatePackage package, string downloaded)
    {
        RequireStandardUser();
        using (var guard = new Guard(guardName))
        using (var pins = new DirectoryPins(Path.GetDirectoryName(root)))
        {
            if (!guard.Acquired)
                throw new IOException("Обновление уже выполняется.");
            ValidatePaths();
            if (File.Exists(Journal))
                throw new IOException("Перезапусти приложение для завершения предыдущего обновления.");
            if (package.Release.Version <= UpdatePackage.ReadExecutableVersion(target))
                throw new InvalidDataException("Установить можно только более новую версию.");
            var security = new DirectorySecurity();
            security.SetAccessRuleProtection(true, false);
            security.AddAccessRule(new FileSystemAccessRule(CurrentUser(), FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None,
                AccessControlType.Allow));
            Directory.CreateDirectory(root, security);
            pins.Add(root);
            ValidatePaths();
            File.Delete(Accepted);
            WriteAtomically(Worker, stream => Copy(target, stream));
            WriteAtomically(Payload, stream => Copy(downloaded, stream));
            package.Verify(Payload);
            WriteAtomically(Previous, stream => Copy(Worker, stream));
            var transaction = new Transaction(Guid.NewGuid().ToString("N"), UpdatePackage.HashOf(Worker),
                package.Hash.ToUpperInvariant());
            WriteText(Journal, transaction.Token + "\n" + transaction.OldHash + "\n" + transaction.NewHash);
            return transaction;
        }
    }

    // True means the caller must exit so the worker can update or recover this installation.
    internal bool RecoverOnStartup()
    {
        if (!File.Exists(Journal) || !CanInstall)
            return false;
        Transaction transaction;
        using (var guard = new Guard(guardName))
        using (new DirectoryPins(root))
        {
            if (!guard.Acquired)
                return true;
            ValidatePaths();
            if (!File.Exists(Journal))
                return false;
            transaction = ReadTransaction();
            if (Matches(target, transaction.OldHash) ||
                (IsAccepted(transaction) && Matches(target, transaction.NewHash)))
            {
                TryClearPending();
                return false;
            }
        }
        HandOff(transaction, "--recover-update");
        return true;
    }

    internal Action ConfirmStartup(string token, string pid)
    {
        RequireStandardUser();
        using (new DirectoryPins(root))
        {
            ValidatePaths();
            if (ReadTransaction().Token != token)
                throw new InvalidDataException("Не совпадают данные запуска обновлённой версии.");
        }
        return delegate
        {
            using (new DirectoryPins(root))
            using (Process worker = FindProcess(pid, Worker))
            {
                ValidatePaths();
                Transaction transaction = ReadTransaction();
                if (transaction.Token != token)
                    throw new InvalidDataException("Обновление изменилось до подтверждения запуска.");
                ValidateWorker(transaction);
                ValidateCandidate(transaction);
                WriteText(Accepted, token);
            }
        };
    }

    internal static bool IsWorkerPath(string path)
    {
        return string.Equals(Path.GetFileName(path), WorkerName, StringComparison.OrdinalIgnoreCase) &&
            Path.GetDirectoryName(path).EndsWith(".exe.update", StringComparison.OrdinalIgnoreCase);
    }

    internal static void RunWorker(string executable, string[] arguments)
    {
        RequireStandardUser();
        string directory = Path.GetDirectoryName(executable);
        var installation = ForExecutable(directory.Substring(0, directory.Length - ".update".Length));
        if (installation == null || !SamePath(executable, installation.Worker))
            return;
        bool apply = arguments.Length == 3 && arguments[0] == "--apply-update";
        bool recovery = arguments.Length == 0 || (arguments.Length == 3 && arguments[0] == "--recover-update");
        if (!apply && !recovery)
            return;

        string result = null;
        Transaction transaction;
        using (var guard = new Guard(installation.guardName))
        using (new DirectoryPins(installation.root))
        {
            if (!guard.Acquired)
                return;
            installation.ValidatePaths();
            transaction = installation.ReadTransaction();
            installation.ValidateWorker(transaction);
            if (arguments.Length == 3)
            {
                if (!installation.WaitForParent(arguments, transaction))
                    return;
            }
            else
            {
                using (var app = new Guard(AppMutex))
                {
                    if (!app.Acquired)
                        return;
                    result = installation.Complete(transaction, false);
                }
            }
            if (arguments.Length == 3)
                result = installation.Complete(transaction, apply);
        }

        if (result != null)
            installation.Restart(result, result.Length == 0 ? transaction.NewHash : transaction.OldHash);
    }

    private void Restart(string result, string expectedHash)
    {
        using (new DirectoryPins(root))
        {
            ValidatePaths();
            using (File.Open(target, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (!Matches(target, expectedHash))
                    throw new InvalidDataException("Проверка EXE перед перезапуском не прошла.");
                using (Start(target, result)) { }
            }
        }
    }

    private void HandOff(Transaction transaction, string mode)
    {
        RequireStandardUser();
        using (new DirectoryPins(root))
        {
            ValidatePaths();
            StartWorker(transaction, mode);
        }
    }

    private void StartWorker(Transaction transaction, string mode)
    {
        using (File.Open(Worker, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (var ready = new EventWaitHandle(false, EventResetMode.ManualReset, transaction.EventName))
        using (var current = Process.GetCurrentProcess())
        {
            ValidateWorker(transaction);
            using (var worker = Start(Worker, mode + " " + transaction.Token + " " + current.Id))
            {
                if (!ready.WaitOne(TimeSpan.FromSeconds(8)))
                {
                    Stop(worker);
                    throw new IOException("Служебная копия не смогла начать обновление.");
                }
            }
        }
    }

    private bool WaitForParent(string[] arguments, Transaction transaction)
    {
        if (arguments[1] != transaction.Token)
            return false;
        using (var parent = FindProcess(arguments[2], target))
        using (var ready = EventWaitHandle.OpenExisting(transaction.EventName))
        {
            return ready.Set() && parent.WaitForExit(30000);
        }
    }

    private string Complete(Transaction transaction, bool apply)
    {
        ValidatePaths();
        if (IsAccepted(transaction))
        {
            ValidateCandidate(transaction);
            TryClearPending();
            return "";
        }

        if (!apply)
        {
            Restore(transaction);
            return "--update-restored";
        }

        try
        {
            if (!Matches(target, transaction.OldHash) || !Matches(Previous, transaction.OldHash) ||
                !Matches(Payload, transaction.NewHash) ||
                UpdatePackage.ReadExecutableVersion(Payload) <= UpdatePackage.ReadExecutableVersion(Worker))
                throw new InvalidDataException("Версия или содержимое файлов изменились перед установкой.");

            File.Replace(Payload, target, null);
            if (WaitForStartup(transaction))
            {
                ValidateCandidate(transaction);
                TryClearPending();
                return null;
            }
        }
        catch (Exception error)
        {
            // Preserve a confirmed transaction if its files subsequently fail validation.
            if (!IsOperationError(error) || IsAccepted(transaction))
                throw;
        }
        Restore(transaction);
        return "--update-refused";
    }

    private bool WaitForStartup(Transaction transaction)
    {
        Process candidate;
        using (var current = Process.GetCurrentProcess())
        using (File.Open(target, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            ValidateCandidate(transaction);
            candidate = Start(target, "--update-start " + transaction.Token + " " + current.Id);
        }

        using (candidate)
        {
            var elapsed = Stopwatch.StartNew();
            bool accepted = false;
            try
            {
                while (elapsed.Elapsed < TimeSpan.FromSeconds(20) && !candidate.WaitForExit(100))
                {
                    accepted = IsAccepted(transaction);
                    if (accepted)
                        return true;
                }
                return false;
            }
            finally
            {
                if (!accepted)
                    Stop(candidate);
            }
        }
    }

    private void Restore(Transaction transaction)
    {
        ValidatePaths();
        ValidateWorker(transaction);
        if (!Matches(target, transaction.OldHash))
        {
            if (!Matches(Previous, transaction.OldHash))
                throw new InvalidDataException("Резервная копия не совпадает с предыдущей версией.");
            if (File.Exists(target))
            {
                ValidateCandidate(transaction);
                File.Replace(Previous, target, null);
            }
            else
                File.Move(Previous, target);
        }
        TryClearPending();
    }

    private void ValidateCandidate(Transaction transaction)
    {
        ValidatePaths();
        if (!Matches(target, transaction.NewHash) ||
            UpdatePackage.ReadExecutableVersion(target) <= UpdatePackage.ReadExecutableVersion(Worker))
            throw new InvalidDataException("EXE изменился вне обновления. Резервная копия сохранена.");
    }

    private void TryClearPending()
    {
        // Decide the transaction before attempting to remove leftover staging files.
        foreach (string file in new[] { Journal, Payload, Scratch, Accepted })
        {
            try { File.Delete(file); }
            catch (IOException) { return; }
            catch (UnauthorizedAccessException) { return; }
        }
    }

    private static void Stop(Process process)
    {
        if (process.HasExited)
            return;
        try { process.Kill(); }
        catch (InvalidOperationException) { if (!process.HasExited) throw; }
        if (!process.WaitForExit(5000))
            throw new IOException("Не удалось закрыть служебный процесс обновления.");
    }

    private bool IsAccepted(Transaction transaction)
    {
        return File.Exists(Accepted) && new FileInfo(Accepted).Length == transaction.Token.Length &&
            File.ReadAllText(Accepted) == transaction.Token;
    }

    private Transaction ReadTransaction()
    {
        if (!File.Exists(Journal) || new FileInfo(Journal).Length > 256)
            throw new InvalidDataException("Журнал обновления отсутствует или повреждён.");
        string[] fields = File.ReadAllLines(Journal);
        Guid token;
        if (fields.Length != 3 || !Guid.TryParseExact(fields[0], "N", out token) ||
            !UpdatePackage.IsHash(fields[1]) || !UpdatePackage.IsHash(fields[2]) ||
            string.Equals(fields[1], fields[2], StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Журнал обновления повреждён.");
        return new Transaction(fields[0], fields[1], fields[2]);
    }

    private void ValidateWorker(Transaction transaction)
    {
        if (!Matches(Worker, transaction.OldHash))
            throw new InvalidDataException("Служебная копия не совпадает с файлом, который предстоит заменить.");
        UpdatePackage.ReadExecutableVersion(Worker);
    }

    private void ValidatePaths()
    {
        if (target.StartsWith(@"\\", StringComparison.Ordinal) ||
            new DriveInfo(Path.GetPathRoot(target)).DriveType == DriveType.Network)
            throw new IOException("Для обновления перенеси EZ SnipDesk на локальный диск.");
        for (string directory = root; directory != null; directory = Path.GetDirectoryName(directory))
            RejectLink(directory);
        RejectLink(target);
        VerifyInstallAccess(Directory.GetAccessControl(Path.GetDirectoryName(target)));
        if (File.Exists(target))
            VerifyInstallAccess(File.GetAccessControl(target));
        if (Directory.Exists(root))
        {
            var directorySecurity = Directory.GetAccessControl(root);
            if (!directorySecurity.AreAccessRulesProtected)
                throw new IOException("Папка обновления должна иметь отдельные права доступа.");
            VerifyPrivateAccess(directorySecurity);
        }
        foreach (string file in new[] { Worker, Payload, Journal, Accepted, Previous, Scratch })
        {
            RejectLink(file);
            if (File.Exists(file))
                VerifyPrivateAccess(File.GetAccessControl(file));
        }
    }

    private static void VerifyInstallAccess(FileSystemSecurity security)
    {
        var user = CurrentUser();
        const FileSystemRights modify = FileSystemRights.WriteData | FileSystemRights.AppendData |
            FileSystemRights.WriteAttributes | FileSystemRights.WriteExtendedAttributes |
            FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles |
            FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership;
        var owner = (SecurityIdentifier)security.GetOwner(typeof(SecurityIdentifier));
        if (!IsTrustedInstallerIdentity(owner, user))
            throw new IOException("Перенеси EZ SnipDesk в свою папку для встроенного обновления.");
        foreach (FileSystemAccessRule rule in security.GetAccessRules(true, true, typeof(SecurityIdentifier)))
        {
            if (rule.AccessControlType == AccessControlType.Allow && (rule.FileSystemRights & modify) != 0 &&
                (rule.PropagationFlags & PropagationFlags.InheritOnly) == 0 &&
                !IsTrustedInstallerIdentity((SecurityIdentifier)rule.IdentityReference, user))
                throw new IOException("Для обновления перенеси EZ SnipDesk в папку без общего доступа на запись.");
        }
    }

    private static bool IsTrustedInstallerIdentity(SecurityIdentifier identity, SecurityIdentifier user)
    {
        return user.Equals(identity) || identity.IsWellKnown(WellKnownSidType.LocalSystemSid) ||
            identity.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid);
    }

    private static void VerifyPrivateAccess(FileSystemSecurity security)
    {
        var user = CurrentUser();
        if (!user.Equals(security.GetOwner(typeof(SecurityIdentifier))))
            throw new IOException("Файлы обновления должны принадлежать текущему пользователю.");
        foreach (FileSystemAccessRule rule in security.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            if (rule.AccessControlType == AccessControlType.Allow && !user.Equals(rule.IdentityReference))
                throw new IOException("К файлам обновления есть доступ у другого пользователя.");
    }

    // Open ancestors in order and withhold delete sharing so another process cannot swap a
    // validated directory for a different one between validation and a later file operation.
    private sealed class DirectoryPins : IDisposable
    {
        private readonly List<SafeFileHandle> handles = new List<SafeFileHandle>();

        internal DirectoryPins(string directory)
        {
            if (directory.StartsWith(@"\\", StringComparison.Ordinal) ||
                new DriveInfo(Path.GetPathRoot(directory)).DriveType == DriveType.Network)
                throw new IOException("Для обновления перенеси EZ SnipDesk на локальный диск.");

            var chain = new Stack<string>();
            for (string part = directory; Path.GetDirectoryName(part) != null; part = Path.GetDirectoryName(part))
                chain.Push(part);
            try
            {
                foreach (string part in chain)
                    Add(part);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        internal void Add(string directory)
        {
            const uint readAttributes = 0x80;
            const uint openExisting = 3;
            const uint backupSemantics = 0x02000000;
            const uint openReparsePoint = 0x00200000;
            SafeFileHandle handle = CreateFile(directory, readAttributes, FileShare.Read, IntPtr.Zero,
                openExisting, backupSemantics | openReparsePoint, IntPtr.Zero);
            if (handle.IsInvalid)
            {
                int error = Marshal.GetLastWin32Error();
                handle.Dispose();
                throw new Win32Exception(error, "Не удалось защитить путь к папке обновления.");
            }
            handles.Add(handle);
            RejectLink(directory);
        }

        public void Dispose()
        {
            for (int index = handles.Count - 1; index >= 0; index--)
                handles[index].Dispose();
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFile(string name, uint access, FileShare share,
            IntPtr security, uint creation, uint flags, IntPtr template);
    }

    private static SecurityIdentifier CurrentUser()
    {
        using (var identity = WindowsIdentity.GetCurrent())
            return identity.User;
    }

    internal static bool CanInstall
    {
        get
        {
            using (var identity = WindowsIdentity.GetCurrent())
                return !identity.IsSystem &&
                    !new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    private static void RequireStandardUser()
    {
        if (!CanInstall)
            throw new UnauthorizedAccessException("Для обновления запусти EZ SnipDesk без прав администратора.");
    }

    private static void RejectLink(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Обновление через ссылки и точки перенаправления Windows отключено.");
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
    }

    private void WriteText(string path, string value)
    {
        WriteAtomically(path, stream =>
        {
            byte[] data = Encoding.ASCII.GetBytes(value);
            stream.Write(data, 0, data.Length);
        });
    }

    private void WriteAtomically(string path, Action<FileStream> write)
    {
        File.Delete(Scratch);
        using (var stream = new FileStream(Scratch, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            write(stream);
            stream.Flush(true);
        }
        if (File.Exists(path))
            File.Replace(Scratch, path, null);
        else
            File.Move(Scratch, path);
    }

    private static void Copy(string path, Stream destination)
    {
        using (var source = File.OpenRead(path))
            source.CopyTo(destination);
    }

    private static bool Matches(string path, string hash)
    {
        return File.Exists(path) && new FileInfo(path).Length <= UpdatePackage.MaxSize &&
            string.Equals(UpdatePackage.HashOf(path), hash, StringComparison.OrdinalIgnoreCase);
    }

    private static bool SamePath(string first, string second)
    {
        return string.Equals(Path.GetFullPath(first), Path.GetFullPath(second), StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsProcessExecutable(Process process, string path)
    {
        // Keep the process identity while checking its image and waiting on the process.
        // Module enumeration can race with process teardown.
        SafeProcessHandle handle = process.SafeHandle;
        if (handle.IsInvalid || process.HasExited)
            return false;

        const int insufficientBuffer = 122;
        const int maxPathSize = 32768;
        for (int capacity = 512; capacity <= maxPathSize; capacity *= 2)
        {
            var image = new StringBuilder(capacity);
            int length = capacity;
            if (QueryFullProcessImageName(handle, 0, image, ref length))
                return length > 0 && SamePath(image.ToString(), path);
            if (Marshal.GetLastWin32Error() != insufficientBuffer)
                return false;
        }
        return false;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags,
        StringBuilder executable, ref int size);

    private static Process FindProcess(string value, string path)
    {
        int id;
        if (!int.TryParse(value, out id) || id <= 0)
            throw new InvalidDataException("Некорректный запрос запуска обновления.");
        Process process = Process.GetProcessById(id);
        try
        {
            if (!IsProcessExecutable(process, path))
                throw new InvalidDataException("Запрос обновления из другой установки.");
            return process;
        }
        catch
        {
            process.Dispose();
            throw;
        }
    }

    private static Process Start(string path, string arguments)
    {
        return Process.Start(new ProcessStartInfo(path, arguments)
        {
            WorkingDirectory = Path.GetDirectoryName(path),
            UseShellExecute = false
        });
    }

    internal sealed class Guard : IDisposable
    {
        private readonly Mutex mutex;
        private bool disposed;
        internal readonly bool Acquired;

        internal Guard(string name)
        {
            mutex = new Mutex(false, name);
            try { Acquired = mutex.WaitOne(0); }
            catch (AbandonedMutexException) { Acquired = true; }
        }

        public void Dispose()
        {
            if (disposed)
                return;
            disposed = true;
            if (Acquired)
                mutex.ReleaseMutex();
            mutex.Dispose();
        }
    }

    internal static bool IsOperationError(Exception error)
    {
        return error is IOException || error is InvalidDataException || error is UnauthorizedAccessException ||
            error is Win32Exception || error is ArgumentException || error is InvalidOperationException ||
            error is WaitHandleCannotBeOpenedException || error is NotSupportedException;
    }
}
