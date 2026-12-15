#if INSTALLER_PROBE
using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Threading;

#if NEXT
[assembly: AssemblyVersion("2.0.0.0")]
#else
[assembly: AssemblyVersion("1.0.0.0")]
#endif

namespace Crate;

// Two disposable apps named Crate exercise the real installer across process boundaries.
// Neither uses the normal app profile, opens a window or contacts GitHub.
internal static class Host
{
    public static string Profile => AppDomain.CurrentDomain.BaseDirectory;

    static int Main(string[] args)
    {
        if (args.FirstOrDefault() == "--apply-update")
            return UpdateInstaller.Apply(args, text => File.WriteAllText(Path.Combine(Profile, "..", "failure.txt"), text));
        try
        {
            if (args.FirstOrDefault() == "begin")
            {
                using var data = new MemoryStream();
                using (var archive = new ZipArchive(data, ZipArchiveMode.Create, true))
                using (var entry = archive.CreateEntry("Crate.exe").Open())
                using (var source = File.OpenRead(Path.Combine(Profile, "next", "Crate.exe")))
                    source.CopyTo(entry);
                UpdateInstaller.Begin(new ReleaseInfo { Version = new Version(2, 0, 0) }, data.ToArray(), true);
                return 0;
            }
            UpdateInstaller.ExpectConfirmation(args);
            if (!UpdateInstaller.AwaitingStartup || args[0] != "--demo") return 1;
#if NEXT
            if (File.Exists(Path.Combine(Profile, "simulate-failure"))) return 2;
#endif
            UpdateInstaller.ConfirmStartup();
            for (int i = 0; i < 100 && Directory.GetDirectories(Profile, ".crate-update-*").Length > 0; ++i)
                Thread.Sleep(100);
            File.WriteAllText(Path.Combine(Profile, "reopened.txt"), UpdateService.Current.ToString());
            return 0;
        }
        catch (Exception e)
        {
            File.WriteAllText(Path.Combine(Profile, "exception.txt"), e.ToString());
            return 1;
        }
    }
}
#endif
