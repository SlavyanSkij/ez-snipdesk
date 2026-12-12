using System;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;

internal static class UpdateNetworkTests
{
    internal static void Run()
    {
        var reset = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 300);
        CheckDeferred(() =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.Forbidden);
            response.Headers.Add("X-RateLimit-Remaining", "0");
            response.Headers.Add("X-RateLimit-Reset", reset.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));
            return response;
        }, true, reset, TimeSpan.Zero);
        CheckDeferred(() => new HttpResponseMessage((HttpStatusCode)429)
        {
            Headers = { RetryAfter = new RetryConditionHeaderValue(reset) }
        }, true, reset, TimeSpan.Zero);
        CheckDeferred(() => new HttpResponseMessage((HttpStatusCode)429)
        {
            Headers = { RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromMinutes(2)) }
        }, true, null, TimeSpan.FromMinutes(2));
        CheckDeferred(() => new HttpResponseMessage(HttpStatusCode.Forbidden),
            false, null, TimeSpan.FromMinutes(1));
        CheckFailure(() => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        CheckFailure(() => { throw new HttpRequestException("Connection unavailable.", new IOException()); });
        CheckCancelledTransfer();
        Console.WriteLine("PASS GitHub 403/429 limits, retry window, HTTP 503, transport failure, active transfer cancellation");
    }

    private static void CheckDeferred(Func<HttpResponseMessage> respond, bool rateLimited,
        DateTimeOffset? expectedRetry, TimeSpan delay)
    {
        var handler = new Handler(respond);
        var window = new GitHubUpdatePackages.RetryWindow();
        using (var client = new HttpClient(handler))
        {
            var before = DateTimeOffset.UtcNow;
            var first = Expect<GitHubCheckDeferredException>(() => Check(client, window));
            var after = DateTimeOffset.UtcNow;
            Assert(first.RateLimited == rateLimited, "GitHub response was classified incorrectly.");
            Assert(expectedRetry.HasValue ? first.RetryAt == expectedRetry.Value :
                first.RetryAt >= before + delay && first.RetryAt <= after + delay,
                "GitHub retry window has the wrong duration.");
            var again = Expect<GitHubCheckDeferredException>(() => Check(client, window));
            Assert(handler.Requests == 1 && again.RetryAt == first.RetryAt, "Request was retried too early.");
            window.Check(first.RetryAt);
        }
    }

    private static void CheckFailure(Func<HttpResponseMessage> respond)
    {
        var handler = new Handler(respond);
        var window = new GitHubUpdatePackages.RetryWindow();
        using (var client = new HttpClient(handler))
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                var error = Expect<HttpRequestException>(() => Check(client, window));
                Assert(!(error is GitHubCheckDeferredException), "Network error was mistaken for a rate limit.");
            }
            Assert(handler.Requests == 2, "Network error blocked a manual retry.");
        }
    }

    private static void Check(HttpClient client, GitHubUpdatePackages.RetryWindow window)
    {
        GitHubUpdatePackages.CheckAsync(client, window, CancellationToken.None).GetAwaiter().GetResult();
    }

    private static void CheckCancelledTransfer()
    {
        using (var cancellation = new CancellationTokenSource())
        using (var source = new InterruptedStream(cancellation))
        using (var destination = new MemoryStream())
        {
            var error = Expect<OperationCanceledException>(() => GitHubUpdatePackages.TransferAsync(
                source, destination, 2, null, cancellation.Token).GetAwaiter().GetResult());
            Assert(destination.Length == 1 && error.CancellationToken == cancellation.Token,
                "A cancelled read must stop the active transfer.");
        }
    }

    private static T Expect<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T error) { return error; }
        throw new Exception("Expected " + typeof(T).Name + ".");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new Exception(message);
    }

    private sealed class Handler : HttpMessageHandler
    {
        private readonly Func<HttpResponseMessage> respond;
        internal int Requests { get; private set; }

        internal Handler(Func<HttpResponseMessage> respond)
        {
            this.respond = respond;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation)
        {
            Requests++;
            return Task.FromResult(respond());
        }
    }

    private sealed class InterruptedStream : MemoryStream
    {
        private readonly CancellationTokenSource cancellation;

        internal InterruptedStream(CancellationTokenSource cancellation)
            : base(new byte[] { 1 })
        {
            this.cancellation = cancellation;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token)
        {
            if (Position < Length)
                return base.ReadAsync(buffer, offset, count, token);
            cancellation.Cancel();
            throw new ObjectDisposedException("HTTP stream");
        }
    }
}
