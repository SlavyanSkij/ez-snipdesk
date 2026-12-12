using System;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class UpdateRelease
{
    public readonly Version Version;
    public readonly string Name;
    public readonly Uri Page;

    public UpdateRelease(Version version, string name, Uri page)
    {
        Version = version;
        Name = name;
        Page = page;
    }
}

internal static class GitHubReleases
{
    private const string ReleasePath = "/SlavyanSkij/ez-snipdesk/releases/";
    private static readonly Uri latest = new Uri("https://github.com" + ReleasePath + "latest");
    internal static Uri LatestPage { get { return latest; } }
    private static readonly HttpClient client = CreateClient();

    public static async Task<UpdateRelease> GetLatestAsync(CancellationToken cancellation)
    {
        try
        {
            using (var request = new HttpRequestMessage(HttpMethod.Get, latest))
            {
                request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
                using (HttpResponseMessage response = await client.SendAsync(
                    request, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false))
                {
                    int status = (int)response.StatusCode;
                    return status >= 300 && status < 400 ? FromLocation(response.Headers.Location) : null;
                }
            }
        }
        catch (HttpRequestException)
        {
            return null;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    internal static UpdateRelease FromLocation(Uri location)
    {
        if (location == null)
            return null;
        Uri page;
        string tagPath = ReleasePath + "tag/";
        if (!Uri.TryCreate(latest, location, out page) || page.Scheme != Uri.UriSchemeHttps ||
            !page.IsDefaultPort || !string.IsNullOrEmpty(page.UserInfo) ||
            !page.Host.Equals(latest.Host, StringComparison.OrdinalIgnoreCase) ||
            !page.AbsolutePath.StartsWith(tagPath, StringComparison.OrdinalIgnoreCase))
            return null;

        string tag = page.AbsolutePath.Substring(tagPath.Length);
        if (!Regex.IsMatch(tag, @"\Av?[0-9]+(?:\.[0-9]+){1,3}\z"))
            return null;

        string name = tag.TrimStart('v');
        Version version;
        if (!Version.TryParse(name, out version))
            return null;

        version = new Version(version.Major, version.Minor, Math.Max(0, version.Build),
            Math.Max(0, version.Revision));
        return new UpdateRelease(version, name, new Uri(latest, tagPath + tag));
    }

    private static HttpClient CreateClient()
    {
        var handler = new HttpClientHandler { AllowAutoRedirect = false };
        var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("EZ-SnipDesk/" +
            typeof(GitHubReleases).Assembly.GetName().Version.ToString(2));
        return http;
    }
}


internal sealed class UpdateNotifications : IDisposable
{
    private const int StartupDelay = 30 * 1000;
    private const int BusyDelay = 15 * 1000;
    private const int PollInterval = 24 * 60 * 60 * 1000;
    private readonly string preferencesPath;
    private readonly string lastNotifiedPath;
    private readonly Version installedVersion;
    private readonly Func<CancellationToken, Task<UpdateRelease>> fetch;
    private readonly Func<bool> canNotify;
    private readonly Action<UpdateRelease> notify;
    private readonly System.Windows.Forms.Timer timer;
    private Version lastNotified;
    private bool notificationNeedsSave;
    private UpdateRelease pending;
    private FileStream notificationFile;
    private CancellationTokenSource request;
    private bool checking;
    private bool disposed;

    public bool Enabled { get; private set; }

    public UpdateNotifications(string settingsDirectory, Version installedVersion,
        Func<CancellationToken, Task<UpdateRelease>> fetch, Func<bool> canNotify, Action<UpdateRelease> notify)
    {
        preferencesPath = Path.Combine(settingsDirectory, "updates.disabled");
        lastNotifiedPath = Path.Combine(settingsDirectory, "updates-notified.txt");
        this.installedVersion = installedVersion;
        this.fetch = fetch;
        this.canNotify = canNotify;
        this.notify = notify;
        Enabled = !File.Exists(preferencesPath);
        lastNotified = ReadLastNotified();
        timer = new System.Windows.Forms.Timer();
        timer.Tick += async delegate { await CheckAsync(); };
        Schedule(StartupDelay);
    }

    public bool SetEnabled(bool enabled)
    {
        if (Enabled != enabled)
        {
            Enabled = enabled;
            timer.Stop();
            if (enabled)
                Schedule(StartupDelay);
            else
            {
                pending = null;
                CancelUnshownNotification();
                if (request != null)
                    request.Cancel();
            }
        }

        return TrySave(delegate
        {
            if (enabled)
                File.Delete(preferencesPath);
            else
                WriteSetting(preferencesPath, "disabled");
        });
    }

    internal async Task CheckAsync()
    {
        if (disposed || !Enabled || checking)
            return;

        timer.Stop();
        checking = true;
        bool canceled = false;
        try
        {
            if (!SaveShownNotification())
                return;

            // Retry an offer that Windows neither showed nor closed on the previous check.
            CloseNotificationFile();
            if (pending == null)
            {
                using (var cancellation = new CancellationTokenSource())
                {
                    request = cancellation;
                    UpdateRelease release;
                    try
                    {
                        release = await fetch(cancellation.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        release = null;
                    }
                    finally
                    {
                        request = null;
                    }

                    canceled = cancellation.IsCancellationRequested;
                    if (canceled || disposed || !Enabled)
                        return;

                    if (release != null && release.Version > installedVersion &&
                        (lastNotified == null || release.Version > lastNotified))
                        pending = release;
                }
            }

            if (pending != null && canNotify())
            {
                if (TrySave(OpenNotificationFile))
                    notify(pending);
            }
        }
        finally
        {
            checking = false;
            Schedule(canceled ? StartupDelay : NextDelay());
        }
    }

    public void ConfirmNotificationShown()
    {
        if (notificationFile == null)
            return;

        lastNotified = pending.Version;
        pending = null;
        notificationNeedsSave = true;
        SaveShownNotification();
        Schedule(NextDelay());
    }

    public void CancelUnshownNotification()
    {
        if (notificationFile == null)
            return;

        CloseNotificationFile();
        Schedule(NextDelay());
    }

    private int NextDelay()
    {
        return notificationNeedsSave || (pending != null && notificationFile == null)
            ? BusyDelay : PollInterval;
    }

    private void OpenNotificationFile()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(lastNotifiedPath));
        // Keep the writable handle until Windows confirms the show. Opening it does
        // not change a previously saved version.
        notificationFile = new FileStream(lastNotifiedPath, FileMode.OpenOrCreate,
            FileAccess.Write, FileShare.Read, 1);
    }

    private bool SaveShownNotification()
    {
        if (!notificationNeedsSave)
            return true;

        try
        {
            notificationNeedsSave = !TrySave(delegate
            {
                if (notificationFile == null)
                    OpenNotificationFile();

                byte[] version = Encoding.ASCII.GetBytes(lastNotified.ToString(4));
                notificationFile.Write(version, 0, version.Length);
                notificationFile.SetLength(version.Length);
                notificationFile.Flush(true);
            });
        }
        finally
        {
            CloseNotificationFile();
        }
        return !notificationNeedsSave;
    }

    private void CloseNotificationFile()
    {
        if (notificationFile == null)
            return;

        notificationFile.Dispose();
        notificationFile = null;
    }

    private void Schedule(int delay)
    {
        if (Enabled && !disposed)
        {
            timer.Interval = delay;
            timer.Start();
        }
    }

    private Version ReadLastNotified()
    {
        Version version;
        try
        {
            if (File.Exists(lastNotifiedPath) && Version.TryParse(File.ReadAllText(lastNotifiedPath), out version))
                return version;
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
        return null;
    }

    private static void WriteSetting(string path, string value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path, value);
    }

    private static bool TrySave(Action save)
    {
        try
        {
            save();
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    public void Dispose()
    {
        disposed = true;
        timer.Dispose();
        SaveShownNotification();
        CloseNotificationFile();
        if (request != null)
            request.Cancel();
    }
}
