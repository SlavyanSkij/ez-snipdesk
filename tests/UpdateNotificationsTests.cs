using System;
using System.IO;
using System.Threading.Tasks;

internal static class UpdateNotificationsTests
{
    private static readonly Version Installed = new Version("0.10.0.0");
    private static readonly UpdateRelease Release = new UpdateRelease(new Version("0.11.0.0"), "0.11",
        new Uri("https://github.com/SlavyanSkij/ez-snipdesk/releases/tag/v0.11"));

    [STAThread]
    private static void Main(string[] args)
    {
        var prefix = "https://github.com/SlavyanSkij/ez-snipdesk/releases/tag/v";
        var old = GitHubReleases.FromLocation(new Uri(prefix+"1.0")).Version;
        var current = GitHubReleases.FromLocation(new Uri(prefix+"1.1")).Version;
        Assert(current > old && current == new Version(1,1,0,0), "1.0 to 1.1 update");
        Assert(GitHubReleases.FromLocation(new Uri(prefix+"1.1.0")).Version == current, "Same version");
        Assert(GitHubReleases.FromLocation(new Uri(prefix+"1.10")).Version >
            GitHubReleases.FromLocation(new Uri(prefix+"1.9")).Version, "Numeric comparison");
        Assert(GitHubReleases.FromLocation(new Uri(prefix+"1.1-beta")) == null, "Reject prerelease");
        string directory = args[0];
        string marker = Path.Combine(directory, "updates-notified.txt");
        int offered = 0;
        Action<UpdateRelease> offer = release => offered++;

        using (var app = Create(directory, offer))
        {
            Check(app);
            Assert(offered == 1, "The new release should be offered.");
            using (var stream = File.Open(marker, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                Assert(stream.Length == 0, "An offer must not record a version before confirmation.");
        }

        using (var locked = File.Open(marker, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            using (var app = Create(directory, offer))
                Check(app);
            using (var app = Create(directory, offer))
                Check(app);
            Assert(offered == 1, "An inaccessible marker must defer the offer across restarts.");
        }

        File.WriteAllText(marker, "0.10.0.0");
        using (var app = Create(directory, offer))
        {
            Check(app);
            Assert(offered == 2, "An unconfirmed offer should be eligible again after restart.");
            app.CancelUnshownNotification();
            app.ConfirmNotificationShown();
            Assert(File.ReadAllText(marker) == "0.10.0.0", "Other tray messages must not record the offer.");
            using (var locked = File.Open(marker, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Check(app);
            Assert(offered == 2, "The pending offer must wait while the marker is locked.");
            Check(app);
            Assert(offered == 3, "The pending offer should resume after the lock is released.");
            app.ConfirmNotificationShown();
            Assert(File.ReadAllText(marker) == "0.11.0.0", "Confirmation must record the shown version.");
            Check(app);
            Assert(offered == 3, "A confirmed offer must not be repeated in the same session.");
        }

        using (var app = Create(directory, offer))
        {
            Check(app);
            Assert(offered == 3, "A confirmed offer must not be repeated after restart.");
            Assert(app.SetEnabled(false), "Disabling checks should save the preference.");
        }
        using (var app = new UpdateNotifications(directory, Installed,
            token => { throw new InvalidOperationException("Disabled checks must not fetch releases."); },
            () => true, offer))
            Check(app);

        Assert(GitHubReleases.FromLocation(Release.Page) != null, "A valid release link must be accepted.");
        Assert(GitHubReleases.FromLocation(new Uri("https://example.com/v0.11")) == null,
            "A release link with an unexpected host must be rejected.");
        Console.WriteLine("Update notification regression checks passed.");
    }

    private static UpdateNotifications Create(string directory, Action<UpdateRelease> offer)
    {
        return new UpdateNotifications(directory, Installed, token => Task.FromResult(Release), () => true, offer);
    }

    private static void Check(UpdateNotifications app)
    {
        app.CheckAsync().GetAwaiter().GetResult();
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
