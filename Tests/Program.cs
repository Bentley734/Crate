using System;
using System.Threading;
using System.Threading.Tasks;

namespace Crate;

internal static class TestProgram
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--smoke-test") return Host.Main(args);
        if (args.Length == 1 && args[0] == "--check-link") return CheckLink().GetAwaiter().GetResult();
        if (args.Length == 1 && args[0] == "--check-release")
        {
            ReleaseTests.Live().GetAwaiter().GetResult();
            return 0;
        }
        Run().GetAwaiter().GetResult();
        return 0;
    }

    // Optional connectivity check. No PIN is printed or approved and no account is used.
    static async Task<int> CheckLink()
    {
        using var plex = new PlexClient(Guid.NewGuid().ToString());
        using var cancel = new CancellationTokenSource();
        try { await plex.LinkAsync(_ => cancel.Cancel(), cancel.Token); }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            Console.WriteLine("Plex issued a link code. Sign-in canceled without approval.");
            return 0;
        }
        catch (UserError ex) { Console.Error.WriteLine(ex.Message); }
        return 1;
    }

    static async Task Run()
    {
        await PlexTests.Run();
        Console.WriteLine("Plex client passed");
        await CatalogTests.Run();
        Console.WriteLine("Library and folder views passed");
        await DownloadTests.Run();
        Console.WriteLine("Download queue passed");
        await SampleTests.Run();
        Console.WriteLine("Sample library passed");
        await ReleaseTests.Run();
        Console.WriteLine("GitHub release client passed");
        await UpdateTests.Run();
        Console.WriteLine("Update checks and controls passed");
        InstallerTests.Run();
        Console.WriteLine("Update packages and rollback passed");
    }
}
