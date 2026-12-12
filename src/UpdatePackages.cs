using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

internal sealed class UpdatePackage
{
    internal const long MaxSize = 32 * 1024 * 1024;
    internal readonly UpdateRelease Release;
    internal readonly Uri Download;
    internal readonly long Size;
    internal readonly string Hash;

    internal UpdatePackage(UpdateRelease release, Uri download, long size, string hash)
    {
        Release = release;
        Download = download;
        Size = size;
        Hash = hash;
    }

    internal static string HashOf(string path)
    {
        using (var file = File.OpenRead(path))
        using (var sha = SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "");
    }

    internal static bool IsHash(string value)
    {
        return value != null && Regex.IsMatch(value, @"\A[0-9a-fA-F]{64}\z");
    }

    internal static Version ReadExecutableVersion(string path)
    {
        try
        {
            AssemblyName assembly = AssemblyName.GetAssemblyName(path);
            if ((assembly.Name == Brand.Name || assembly.Name == "EZ.SnipDesk") &&
                FileVersionInfo.GetVersionInfo(path).ProductName == Brand.Name)
                return assembly.Version;
        }
        catch (BadImageFormatException) { }
        catch (FileLoadException) { }
        throw new InvalidDataException("Файл не является подходящей сборкой EZ SnipDesk.");
    }

    internal void Verify(string path)
    {
        if (new FileInfo(path).Length != Size ||
            !string.Equals(HashOf(path), Hash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Размер или SHA-256 файла не совпадает с данными релиза.");
        if (ReadExecutableVersion(path) != Release.Version)
            throw new InvalidDataException("Версия скачанного EXE не совпадает с тегом релиза.");
    }
}

internal sealed class UpdateOffer
{
    internal readonly UpdateRelease Release;
    internal readonly UpdatePackage Package;

    internal UpdateOffer(UpdateRelease release, UpdatePackage package)
    {
        Release = release;
        Package = package;
    }
}

internal sealed class GitHubCheckDeferredException : HttpRequestException
{
    internal readonly DateTimeOffset RetryAt;
    internal readonly bool RateLimited;

    internal GitHubCheckDeferredException(DateTimeOffset retryAt, bool rateLimited)
        : base("GitHub deferred the update check.")
    {
        RetryAt = retryAt;
        RateLimited = rateLimited;
    }
}

internal static class GitHubUpdatePackages
{
    private const string Project = "/SlavyanSkij/ez-snipdesk/releases/";
    private const int MaxMetadata = 1024 * 1024;
    private static readonly Uri Latest = new Uri("https://api.github.com/repos" + Project + "latest");
    private static readonly HttpClient Client = MakeClient();
    private static readonly RetryWindow ApiRetryWindow = new RetryWindow();

    internal sealed class RetryWindow
    {
        private readonly object sync = new object();
        private GitHubCheckDeferredException deferred;

        internal void Check(DateTimeOffset now)
        {
            lock (sync)
            {
                if (deferred != null && deferred.RetryAt > now)
                    throw new GitHubCheckDeferredException(deferred.RetryAt, deferred.RateLimited);
            }
        }

        internal void Defer(HttpResponseMessage response, DateTimeOffset now)
        {
            // Secondary rate limits can return 403 without limit headers. Pause ordinary 403 responses too.
            bool tooManyRequests = (int)response.StatusCode == 429;
            if (!tooManyRequests && response.StatusCode != HttpStatusCode.Forbidden)
                return;

            var retryAfter = response.Headers.RetryAfter;
            var retryAt = retryAfter == null ? null : retryAfter.Date ?? (now + retryAfter.Delta);
            bool exhausted = FirstHeader(response, "X-RateLimit-Remaining") == "0";
            long reset;
            if (exhausted && long.TryParse(FirstHeader(response, "X-RateLimit-Reset"),
                NumberStyles.None, CultureInfo.InvariantCulture, out reset) &&
                reset <= DateTimeOffset.MaxValue.ToUnixTimeSeconds())
            {
                var rateLimitReset = DateTimeOffset.FromUnixTimeSeconds(reset);
                if (!retryAt.HasValue || rateLimitReset > retryAt.Value)
                    retryAt = rateLimitReset;
            }

            bool rateLimited = tooManyRequests || retryAfter != null || exhausted;
            if (!retryAt.HasValue || retryAt.Value <= now)
                retryAt = now.AddMinutes(1);
            var error = new GitHubCheckDeferredException(retryAt.Value, rateLimited);
            lock (sync)
            {
                if (deferred == null || error.RetryAt >= deferred.RetryAt)
                    deferred = error;
            }
            throw error;
        }

        private static string FirstHeader(HttpResponseMessage response, string name)
        {
            System.Collections.Generic.IEnumerable<string> values;
            return response.Headers.TryGetValues(name, out values) ? values.FirstOrDefault() : null;
        }
    }

    [DataContract]
    private sealed class ReleaseData
    {
        [DataMember(Name = "tag_name", IsRequired = true)] public string Tag { get; set; }
        [DataMember(Name = "draft", IsRequired = true)] public bool Draft { get; set; }
        [DataMember(Name = "prerelease", IsRequired = true)] public bool Prerelease { get; set; }
        [DataMember(Name = "assets")] public AssetData[] Assets { get; set; }
    }

    [DataContract]
    private sealed class AssetData
    {
        [DataMember(Name = "name")] public string Name { get; set; }
        [DataMember(Name = "state")] public string State { get; set; }
        [DataMember(Name = "size")] public long Size { get; set; }
        [DataMember(Name = "digest")] public string Digest { get; set; }
        [DataMember(Name = "browser_download_url")] public string Url { get; set; }
    }

    internal static Task<UpdateOffer> CheckAsync(CancellationToken cancellation)
    {
        return CheckAsync(Client, ApiRetryWindow, cancellation);
    }

    internal static async Task<UpdateOffer> CheckAsync(HttpClient client, RetryWindow retryWindow,
        CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        retryWindow.Check(DateTimeOffset.UtcNow);
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
        using (var request = new HttpRequestMessage(HttpMethod.Get, Latest))
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            using (var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead,
                timeout.Token).ConfigureAwait(false))
            {
                retryWindow.Defer(response, DateTimeOffset.UtcNow);
                response.EnsureSuccessStatusCode();
                using (var content = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                using (var destination = new MemoryStream())
                using (timeout.Token.Register(content.Dispose))
                {
                    await TransferAsync(content, destination, MaxMetadata, null, timeout.Token).ConfigureAwait(false);
                    destination.Position = 0;
                    return Parse(destination);
                }
            }
        }
    }

    internal static UpdateOffer Parse(Stream json)
    {
        var data = (ReleaseData)new DataContractJsonSerializer(typeof(ReleaseData)).ReadObject(json);
        var release = data == null || data.Draft || data.Prerelease || string.IsNullOrEmpty(data.Tag)
            ? null : GitHubReleases.FromLocation(new Uri("https://github.com" + Project + "tag/" +
                Uri.EscapeDataString(data.Tag)));
        if (release == null)
            throw new InvalidDataException("GitHub вернул неподдерживаемый тег релиза.");

        string preferred = "EZ.SnipDesk.v" + release.Name + ".exe";
        string name = Array.Exists(data.Assets ?? new AssetData[0], a => a != null && a.Name == preferred)
            ? preferred : "EZ.SnipDesk.exe";
        UpdatePackage package = null;
        foreach (var asset in data.Assets ?? new AssetData[0])
        {
            if (asset == null || asset.Name != name)
                continue;
            Uri uri;
            string hash = asset.Digest != null && asset.Digest.StartsWith("sha256:", StringComparison.Ordinal)
                ? asset.Digest.Substring(7) : null;
            if (package != null || asset.State != "uploaded" || asset.Size <= 0 ||
                asset.Size > UpdatePackage.MaxSize || !UpdatePackage.IsHash(hash) ||
                !Uri.TryCreate(asset.Url, UriKind.Absolute, out uri) || !IsHttps(uri, "github.com") ||
                uri.AbsolutePath != Project + "download/" + data.Tag + "/" + name || uri.Query.Length != 0)
                return new UpdateOffer(release, null);
            package = new UpdatePackage(release, uri, asset.Size, hash);
        }
        return new UpdateOffer(release, package);
    }

    internal static async Task DownloadAsync(UpdatePackage package, Stream destination, IProgress<int> progress,
        CancellationToken cancellation)
    {
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
        {
            timeout.CancelAfter(TimeSpan.FromMinutes(5));
            Uri uri = package.Download;
            for (int hop = 0; hop < 4; hop++)
            {
                using (var response = await Client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead,
                    timeout.Token).ConfigureAwait(false))
                {
                    int status = (int)response.StatusCode;
                    if (status == 301 || status == 302 || status == 303 || status == 307 || status == 308)
                    {
                        uri = response.Headers.Location;
                        if (!IsHttps(uri, "release-assets.githubusercontent.com") &&
                            !IsHttps(uri, "objects.githubusercontent.com"))
                            throw new InvalidDataException("GitHub перенаправил загрузку на неподдерживаемый адрес.");
                        continue;
                    }
                    response.EnsureSuccessStatusCode();
                    long? length = response.Content.Headers.ContentLength;
                    if (status != 200 || (length.HasValue && length.Value != package.Size))
                        throw new InvalidDataException("Сервер вернул неполный файл или неверный размер.");
                    using (var content = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    using (timeout.Token.Register(response.Dispose))
                    {
                        long received = await TransferAsync(content, destination, package.Size, progress,
                            timeout.Token).ConfigureAwait(false);
                        if (received != package.Size)
                            throw new InvalidDataException("Загрузка прервалась до получения полного файла.");
                    }
                    return;
                }
            }
        }
        throw new InvalidDataException("Слишком много перенаправлений при скачивании EXE.");
    }

    internal static bool IsHttps(Uri uri, string host)
    {
        return uri != null && uri.IsAbsoluteUri && uri.Scheme == "https" && uri.IsDefaultPort &&
            uri.UserInfo.Length == 0 && uri.Fragment.Length == 0 &&
            uri.Host.Equals(host, StringComparison.OrdinalIgnoreCase);
    }

    internal static async Task<long> TransferAsync(Stream source, Stream destination, long limit,
        IProgress<int> progress, CancellationToken cancellation)
    {
        var buffer = new byte[65536];
        long received = 0;
        int previous = 0;
        int count;
        try
        {
            while ((count = await source.ReadAsync(buffer, 0, buffer.Length, cancellation).ConfigureAwait(false)) != 0)
            {
                cancellation.ThrowIfCancellationRequested();
                received += count;
                if (received > limit)
                    throw new InvalidDataException("Размер ответа превышает допустимый предел.");
                await destination.WriteAsync(buffer, 0, count, cancellation).ConfigureAwait(false);
                int percent = (int)(received * 100 / limit);
                if (progress != null && percent != previous)
                    progress.Report(percent);
                previous = percent;
            }
        }
        catch (ObjectDisposedException)
        {
            // Closing the HTTP stream unblocks a pending read when its token is cancelled.
            cancellation.ThrowIfCancellationRequested();
            throw;
        }
        cancellation.ThrowIfCancellationRequested();
        return received;
    }

    private static HttpClient MakeClient()
    {
        var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
        client.DefaultRequestHeaders.UserAgent.ParseAdd("EZ-SnipDesk/" +
            typeof(GitHubUpdatePackages).Assembly.GetName().Version.ToString(2));
        return client;
    }
}
