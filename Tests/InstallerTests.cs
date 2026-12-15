using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;

namespace Crate;

internal static class InstallerTests
{
    static byte[] Package(params string[] entries)
    {
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, true))
            foreach (string path in entries)
            {
                using var stream = archive.CreateEntry(path).Open();
                stream.WriteByte(42);
            }
        return buffer.ToArray();
    }

    static void Reject(Action action)
    {
        try { action(); }
        catch (Exception error) when (error is InvalidDataException or IOException or UserError) { return; }
        throw new Exception("Expected an invalid update to be rejected.");
    }

    public static void Run()
    {
        if (UpdateInstaller.ReadExecutable(Package("README.md", "Crate.exe")).Single() != 42)
            throw new Exception("Missing EXE.");
        Reject(() => UpdateInstaller.ReadExecutable(Package("../Crate.exe")));
        Reject(() => UpdateInstaller.ReadExecutable(Package("Crate.exe", "crate.exe")));
        Reject(() => UpdateInstaller.ReadExecutable(Package("Crate.exe", "Crate.exe")));
        Reject(() => UpdateInstaller.ReadExecutable(new byte[] { 1, 2, 3 }));
        Reject(() => UpdateInstaller.Begin(new ReleaseInfo { Version = UpdateService.Current }, null, false));

        // Check both forms of failure after replacement without launching any binary.
        var dir = Path.Combine(Path.GetTempPath(), "Crate-test-" + Guid.NewGuid().ToString("N"));
        var folder = Directory.CreateDirectory(Path.Combine(dir, "stage")).FullName;
        string target = Path.Combine(dir, "Crate.exe"), next = Path.Combine(folder, "Crate.exe");
        try
        {
            File.WriteAllText(target, "previous");
            File.WriteAllText(next, "new");
            using var sha = SHA256.Create();
            string hash = BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(next))).Replace("-", "");
            Reject(() => UpdateInstaller.Replace(target, folder, hash, () => false));
            if (File.ReadAllText(target) != "previous") throw new Exception("Expected rollback on failed startup.");
            File.WriteAllText(next, "unexpected");
            Reject(() => UpdateInstaller.Replace(target, folder, hash, () => throw new Exception("Tampered file launched.")));
            if (File.ReadAllText(target) != "previous") throw new Exception("Expected rollback after a changed file.");
            File.WriteAllText(next, "new");
            UpdateInstaller.Replace(target, folder, hash, () => File.ReadAllText(target) == "new");
            if (File.ReadAllText(target) != "new" || Directory.GetFiles(folder).Any())
                throw new Exception("Update did not finalize.");
        }
        finally
        {
            File.Delete(target);
            File.Delete(next);
            File.Delete(Path.Combine(folder, "Previous.exe"));
            Directory.Delete(folder);
            Directory.Delete(dir);
        }
    }
}
