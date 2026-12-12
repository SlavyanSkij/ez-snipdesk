using System;
using System.IO;
using System.Reflection;

internal static class UpdateFixture
{
    [STAThread]
    private static void Main(string[] arguments)
    {
        if (arguments.Length == 2 &&
            (arguments[0] == "--test-install" || arguments[0] == "--test-prepare"))
        {
            using (var guard = new UpdateInstallation.Guard(UpdateInstallation.AppMutex))
            {
                if (!guard.Acquired)
                    throw new InvalidOperationException("The test tray mutex was already held.");

                string input = arguments[1];
                var version = UpdatePackage.ReadExecutableVersion(input);
                var package = new UpdatePackage(new UpdateRelease(version, version.ToString(), null),
                    null, new FileInfo(input).Length, UpdatePackage.HashOf(input));
                var installation = UpdateInstallation.ForExecutable(typeof(UpdateFixture).Assembly.Location);
                if (arguments[0] == "--test-install")
                    installation.InstallAsync(package, input).GetAwaiter().GetResult();
                else
                    typeof(UpdateInstallation).GetMethod("Prepare", BindingFlags.Instance | BindingFlags.NonPublic)
                        .Invoke(installation, new object[] { package, input });
            }
            return;
        }

#if REJECT_START
        if (arguments.Length > 0 && arguments[0] == "--update-start")
            return;
#elif STALL_START
        if (arguments.Length > 0 && arguments[0] == "--update-start")
            System.Threading.Thread.Sleep(System.Threading.Timeout.Infinite);
#endif
        typeof(Program).GetMethod("Main", BindingFlags.Static | BindingFlags.NonPublic)
            .Invoke(null, new object[] { arguments });
    }
}
