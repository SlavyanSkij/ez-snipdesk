using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

internal static class BuiltInUpdateTests
{
    private static void Main(string[] args)
    {
        CheckMetadata();
        UpdateNetworkTests.Run();
        string installedVersion = args[0];
        string updateVersion = args[1];
        string refusesToStart = args[2];
        string stallsOnStartup = args[3];
        string root = args[4];

        Scenario(root, "upgrade", installedVersion, (target, settings) =>
        {
            Invoke(target, settings, "--test-install", updateVersion);
            WaitForState(target, updateVersion);
            Assert(UpdatePackage.HashOf(Path.Combine(target + ".update", "previous.exe")) ==
                UpdatePackage.HashOf(installedVersion), "Previous executable was not preserved.");
        });
        Scenario(root, "locked", installedVersion, (target, settings) =>
        {
            using (File.Open(target, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Invoke(target, settings, "--test-install", updateVersion);
                WaitForState(target, installedVersion);
            }
        });
        Scenario(root, "rollback", installedVersion, (target, settings) =>
        {
            Invoke(target, settings, "--test-install", refusesToStart);
            WaitForState(target, installedVersion);
        });
        Scenario(root, "startup-timeout", installedVersion, (target, settings) =>
        {
            Invoke(target, settings, "--test-install", stallsOnStartup);
            WaitForState(target, installedVersion);
        });
        Scenario(root, "interrupted", installedVersion, (target, settings) =>
        {
            Invoke(target, settings, "--test-prepare", updateVersion);
            File.Replace(Path.Combine(target + ".update", "package.exe"), target, null);
            Invoke(target, settings, null, null);
            WaitForState(target, installedVersion);
        });
        Scenario(root, "missing-target", installedVersion, (target, settings) =>
        {
            Invoke(target, settings, "--test-prepare", updateVersion);
            File.Delete(target);
            Invoke(Path.Combine(target + ".update", "worker.exe"), settings, null, null);
            WaitForState(target, installedVersion);
        });
        string invalid = Path.Combine(root, "invalid.exe");
        File.Copy(updateVersion, invalid);
        File.AppendAllText(invalid, "modified");
        var version = UpdatePackage.ReadExecutableVersion(updateVersion);
        var package = new UpdatePackage(new UpdateRelease(version, version.ToString(), null), null,
            new FileInfo(updateVersion).Length + 8, UpdatePackage.HashOf(updateVersion));
        ExpectInvalid(() => package.Verify(invalid), "Altered SHA-256 accepted.");
        package = new UpdatePackage(new UpdateRelease(new Version(9, 0), "9.0", null), null,
            new FileInfo(updateVersion).Length, UpdatePackage.HashOf(updateVersion));
        ExpectInvalid(() => package.Verify(updateVersion), "Wrong executable version accepted.");
        if (args.Length == 6 && args[5] == "--verify-github")
            VerifyGitHub(root);
        Console.WriteLine("Built-in update checks passed.");
    }

    private static void VerifyGitHub(string root)
    {
        UpdateOffer offer = GitHubUpdatePackages.CheckAsync(CancellationToken.None).GetAwaiter().GetResult();
        Assert(offer.Package != null, "GitHub release does not have an installable package.");
        string file = Path.Combine(root, "github-release.exe");
        using (var output = File.Create(file))
            GitHubUpdatePackages.DownloadAsync(offer.Package, output, null, CancellationToken.None)
                .GetAwaiter().GetResult();
        offer.Package.Verify(file);
        Console.WriteLine("PASS GitHub HTTPS download, digest and executable version for v" + offer.Release.Name);
    }

    private static void CheckMetadata()
    {
        string hash = new string('A', 64);
        string legacy = Asset("EZ.SnipDesk.exe", "https", hash);
        string preferred = Asset("EZ.SnipDesk.v0.11.exe", "https", hash);
        Assert(Parse(legacy).Package != null, "Legacy package name was rejected.");
        Assert(Parse(legacy + "," + preferred).Package.Download.AbsolutePath.EndsWith("v0.11.exe"),
            "Versioned package was not preferred.");
        Assert(Parse(legacy + "," + legacy).Package == null, "Ambiguous assets were accepted.");
        Assert(Parse(Asset("EZ.SnipDesk.exe", "http", hash)).Package == null, "HTTP asset was accepted.");
        Assert(Parse(Asset("EZ.SnipDesk.exe", "https", "invalid")).Package == null, "Invalid digest accepted.");
        Assert(!GitHubUpdatePackages.IsHttps(new Uri("https://release-assets.githubusercontent.com.example.org/a"),
            "release-assets.githubusercontent.com"), "Invalid redirect host accepted.");

        using (var input = new MemoryStream(new byte[8]))
        using (var output = new MemoryStream())
            ExpectInvalid(() => GitHubUpdatePackages.TransferAsync(input, output, 7, null, CancellationToken.None)
                .GetAwaiter().GetResult(), "Overlong response accepted.");
        using (var input = new MemoryStream(new byte[8]))
        using (var output = new MemoryStream())
        {
            try
            {
                GitHubUpdatePackages.TransferAsync(input, output, 8, null, new CancellationToken(true))
                    .GetAwaiter().GetResult();
                throw new Exception("Cancellation ignored.");
            }
            catch (OperationCanceledException) { }
        }
        Console.WriteLine("PASS metadata, transfer bounds, cancellation");
    }

    private static string Asset(string name, string scheme, string hash)
    {
        return "{\"name\":\"" + name + "\",\"state\":\"uploaded\",\"size\":100,\"digest\":\"sha256:" + hash +
            "\",\"browser_download_url\":\"" + scheme +
            "://github.com/SlavyanSkij/ez-snipdesk/releases/download/v0.11/" + name + "\"}";
    }

    private static UpdateOffer Parse(string assets)
    {
        using (var json = new MemoryStream(Encoding.UTF8.GetBytes(
            "{\"tag_name\":\"v0.11\",\"draft\":false,\"prerelease\":false,\"assets\":[" + assets + "]}")))
            return GitHubUpdatePackages.Parse(json);
    }

    private static void Scenario(string root, string name, string old, Action<string, string> test)
    {
        string directory = Directory.CreateDirectory(Path.Combine(root, name)).FullName;
        string settings = Directory.CreateDirectory(Path.Combine(directory, "settings", "ScreenClip")).FullName;
        File.WriteAllText(Path.Combine(settings, "updates.disabled"), "disabled");
        File.WriteAllText(Path.Combine(settings, "display.txt"), "test monitor");
        File.WriteAllText(Path.Combine(settings, "hotkeys.txt"), "131961\r\n131962\r\n");
        File.WriteAllText(Path.Combine(settings, "hotkeys-v2.txt"), "196728\r\n196729\r\n196730\r\n");
        File.WriteAllText(Path.Combine(settings, "region-editor.enabled"), "enabled");
        File.WriteAllText(Path.Combine(settings, "updates-notified.txt"), "1.0.0.0");
        Prefs.Load(settings);
        Prefs.Current.TextTransparency = 37;
        Prefs.Current.Theme = "Тёмная";
        Prefs.Save();
        var original = new System.Collections.Generic.Dictionary<string,string>();
        foreach (var path in Directory.GetFiles(settings)) original.Add(path,UpdatePackage.HashOf(path));
        string target = Path.Combine(directory, Path.GetFileName(old));
        File.Copy(old, target);
        try
        {
            test(target, Path.GetDirectoryName(settings));
            Assert(File.ReadAllText(Path.Combine(settings, "updates.disabled")) == "disabled", "Updates setting changed.");
            Assert(File.ReadAllText(Path.Combine(settings, "display.txt")) == "test monitor", "Monitor setting changed.");
            Assert(File.ReadAllText(Path.Combine(settings, "hotkeys.txt")) == "131961\r\n131962\r\n", "Hotkeys changed.");
            foreach (var file in original) Assert(UpdatePackage.HashOf(file.Key) == file.Value, "Changed " + file.Key);
            Console.WriteLine("PASS " + name);
        }
        finally
        {
            StopProcesses(target);
            StopProcesses(Path.Combine(target + ".update", "worker.exe"));
        }
    }

    private static void Invoke(string target, string settings, string mode, string input)
    {
        var info = new ProcessStartInfo(target, mode == null ? "" : mode + " \"" + input + "\"")
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(target)
        };
        info.EnvironmentVariables["LOCALAPPDATA"] = settings;
        using (var process = Process.Start(info))
        {
            if (!process.WaitForExit(30000))
            {
                process.Kill();
                throw new Exception("Initial process did not hand off: " + target);
            }
            Assert(process.ExitCode == 0, "Initial process returned " + process.ExitCode + ".");
        }
    }

    private static void WaitForState(string target, string expected)
    {
        string hash = UpdatePackage.HashOf(expected);
        string journal = Path.Combine(target + ".update", "pending");
        var elapsed = Stopwatch.StartNew();
        while (elapsed.Elapsed < TimeSpan.FromSeconds(35))
        {
            if (!File.Exists(journal) && File.Exists(target) && UpdatePackage.HashOf(target) == hash &&
                Running(target, false))
                return;
            Thread.Sleep(100);
        }
        throw new Exception("Expected tray process and committed state were not reached: " + target);
    }

    private static void StopProcesses(string path)
    {
        Running(path, true);
    }

    private static bool Running(string path, bool stop)
    {
        bool found = false;
        foreach (Process process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(path)))
        {
            using (process)
            {
                try
                {
                    if (!UpdateInstallation.IsProcessExecutable(process, path))
                        continue;
                    found = true;
                    if (stop && !process.HasExited)
                    {
                        process.Kill();
                        process.WaitForExit(5000);
                    }
                }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
            }
        }
        return found;
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new Exception(message);
    }

    private static void ExpectInvalid(Action action, string message)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new Exception(message);
    }
}
