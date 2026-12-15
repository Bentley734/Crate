using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Crate;

// A temporary copy of the running build handles the swap after the original exits.
// All paths are derived from the running app. No destination comes from a release or the UI.
internal static class UpdateInstaller
{
    const string Helper = "Installer.exe", Candidate = "Crate.exe", Backup = "Previous.exe";
    const int MaxExe = 128 * 1024 * 1024;
    static string confirmation;
    internal static bool AwaitingStartup => confirmation != null;

    static string Stage(string target, string id) =>
        Path.Combine(Path.GetDirectoryName(target), ".crate-update-" + id);
    static string Signal(string id, string name) => @"Local\Crate." + id + "." + name;
    static EventWaitHandle Event(string id, string name) =>
        new(false, EventResetMode.ManualReset, Signal(id, name));

    static string Hash(Stream stream)
    {
        using var sha = SHA256.Create();
        return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
    }

    static string HashFile(string path)
    {
        using var input = File.OpenRead(path);
        return Hash(input);
    }

    static void ValidateApp(string file, Version version)
    {
        if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException();
        var info = AssemblyName.GetAssemblyName(file);
        if (info.Name != "Crate" || info.Version != new Version(version.ToString(3) + ".0"))
            throw new UserError("The Windows app doesn’t match the release version. Check for updates again.");
    }

    // Read just the one expected root entry. No archive-provided path is extracted.
    internal static byte[] ReadExecutable(byte[] data)
    {
        using var zip = new ZipArchive(new MemoryStream(data, false), ZipArchiveMode.Read);
        var apps = zip.Entries.Where(e => e.FullName.Equals(Candidate, StringComparison.OrdinalIgnoreCase)).ToList();
        if (apps.Count != 1 || apps[0].FullName != Candidate || apps[0].Length < 1 || apps[0].Length > MaxExe)
            throw new UserError("The update package doesn’t contain a single Crate.exe.");
        using var stream = apps[0].Open();
        var bytes = new byte[apps[0].Length];
        for (int offset = 0; offset < bytes.Length;)
        {
            int read = stream.Read(bytes, offset, bytes.Length - offset);
            if (read == 0) throw new InvalidDataException();
            offset += read;
        }
        if (stream.ReadByte() != -1) throw new InvalidDataException();
        return bytes;
    }

    static Process Start(string exe, string args) =>
        Process.Start(new ProcessStartInfo(exe, args) {
            WorkingDirectory = Path.GetDirectoryName(exe), UseShellExecute = false
        }) ?? throw new IOException("Could not start Crate.");

    internal static void Begin(ReleaseInfo release, byte[] data, bool demo)
    {
        if (release.Version <= UpdateService.Current) throw new UserError("Crate is already up to date.");
        var bytes = ReadExecutable(data);
        string hash = Hash(new MemoryStream(bytes, false));
        using var parent = Process.GetCurrentProcess();
        var target = parent.MainModule.FileName;
        ValidateApp(target, UpdateService.Current);
        string id = Guid.NewGuid().ToString("N"), folder = Stage(target, id);
        var helper = Path.Combine(folder, Helper);
        var incoming = Path.Combine(folder, Candidate);
        try
        {
            if ((Directory.CreateDirectory(folder).Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Invalid staging folder.");
            using (var output = new FileStream(incoming, FileMode.CreateNew, FileAccess.Write))
                output.Write(bytes, 0, bytes.Length);
            ValidateApp(incoming, release.Version);
            File.Copy(target, helper);
            using var ready = Event(id, "ready");
            using var proceed = Event(id, "proceed");
            using var locked = File.OpenRead(helper);
            if (Hash(locked) != HashFile(target)) throw new InvalidDataException();
            using var worker = Start(helper, $"--apply-update {id} {parent.Id} {release.Version} {hash} " +
                (demo ? "demo" : "normal"));
            if (!ready.WaitOne(15000) || worker.HasExited)
                throw new UserError("The installer couldn’t start. Your current copy is unchanged.");
            proceed.Set();
        }
        catch
        {
            Clean(folder);
            throw;
        }
    }

    internal static int Apply(string[] args, Action<string> reportFailure)
    {
        if (args.Length != 6 || !Guid.TryParseExact(args[1], "N", out _) ||
            !int.TryParse(args[2], out int pid) || !Version.TryParse(args[3], out var version) ||
            version <= UpdateService.Current || version.Build < 0 || version.Revision != -1) return 1;
        string id = args[1], hash = args[4];
        string restart = (args[5] == "demo" ? "--demo " : "") + "--confirm-update " + id;
        string folder = null, target = null, original = null;
        bool exited = false;
        try
        {
            using var parent = Process.GetProcessById(pid);
            using var self = Process.GetCurrentProcess();
            target = parent.MainModule.FileName;
            folder = Stage(target, id);
            string incoming = Path.Combine(folder, Candidate);
            if (!self.MainModule.FileName.Equals(Path.Combine(folder, Helper), StringComparison.OrdinalIgnoreCase) ||
                (File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) return 1;
            ValidateApp(target, UpdateService.Current);
            ValidateApp(incoming, version);
            original = HashFile(target);
            if (HashFile(self.MainModule.FileName) != original || HashFile(incoming) != hash) return 1;
            using var ready = EventWaitHandle.OpenExisting(Signal(id, "ready"));
            using var proceed = EventWaitHandle.OpenExisting(Signal(id, "proceed"));
            ready.Set();
            if (!proceed.WaitOne(20000) || !parent.WaitForExit(60000)) return 1;
            exited = true;
            if (HashFile(target) != original || HashFile(incoming) != hash) throw new InvalidDataException();
            Replace(target, folder, hash, () => LaunchAndWait(target, restart, id));
            return 0;
        }
        catch
        {
            if (!exited) return 1;
            bool restored = false;
            try
            {
                if (HashFile(target) == original)
                {
                    string rollback = restart.Replace("--confirm-update", "--rollback --confirm-update");
                    restored = LaunchAndWait(target, rollback, id);
                }
            }
            catch { /* Keep any backup available for manual recovery. */ }
            if (!restored) reportFailure("Crate couldn’t restart. Check the app folder and the backup in " + folder + ".");
            return 1;
        }
    }

    internal static void Replace(string target, string folder, string hash, Func<bool> launch)
    {
        string incoming = Path.Combine(folder, Candidate), backup = Path.Combine(folder, Backup);
        if (File.Exists(backup)) throw new IOException("Unexpected backup file.");
        try
        {
            File.Replace(incoming, target, backup);
            if (HashFile(target) != hash || !launch()) throw new IOException("The updated app did not start.");
        }
        catch
        {
            if (File.Exists(backup))
            {
                if (File.Exists(target)) File.Replace(backup, target, null);
                else File.Move(backup, target);
            }
            throw;
        }
        try { File.Delete(backup); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    static bool LaunchAndWait(string target, string args, string id)
    {
        using var started = Event(id, "started");
        using var app = Start(target, args);
        for (int i = 0; i < 240; ++i)
        {
            if (started.WaitOne(250)) return true;
            if (app.HasExited) return false;
        }
        // Only the unconfirmed instance just launched by this helper is stopped.
        if (!app.HasExited) { app.Kill(); app.WaitForExit(5000); }
        return false;
    }

    internal static void ExpectConfirmation(string[] args)
    {
        if (args.Length >= 2 && args[args.Length-2] == "--confirm-update" &&
            Guid.TryParseExact(args.Last(), "N", out _))
            confirmation = args.Last();
    }

    // The WebView posts init only once the embedded app scripts have loaded.
    internal static void ConfirmStartup()
    {
        string id = confirmation;
        if (id == null) return;
        confirmation = null;
        try
        {
            using var started = EventWaitHandle.OpenExisting(Signal(id, "started"));
            started.Set();
        }
        catch (WaitHandleCannotBeOpenedException) { return; }
        string folder = Stage(Application.ExecutablePath, id);
        _ = Task.Run(async () => {
            for (int attempt = 0; attempt < 40; ++attempt)
            {
                await Task.Delay(250);
                if (Clean(folder)) break;
            }
        });
    }

    static bool Clean(string folder)
    {
        try
        {
            if (!Directory.Exists(folder)) return true;
            if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) return false;
            File.Delete(Path.Combine(folder, Helper));
            File.Delete(Path.Combine(folder, Candidate));
            Directory.Delete(folder);
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }
}
