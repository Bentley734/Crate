using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace Crate;

internal sealed class Preferences
{
    public string Client { get; set; } = Guid.NewGuid().ToString();
    public bool AutoUpdates { get; set; } = true;
    public string Server { get; set; } = "";
    public string Section { get; set; } = "";
    public string Destination { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyMusic) is string music && music.Length > 0
            ? music : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Music"), "Crate");

    static string Settings => Path.Combine(Host.Profile, "preferences.json");
    static string Account => Path.Combine(Host.Profile, "plex.bin");

    internal static Preferences Read()
    {
        if (File.Exists(Settings))
        {
            try
            {
                var p = new JavaScriptSerializer().Deserialize<Preferences>(File.ReadAllText(Settings));
                if (p != null && Guid.TryParse(p.Client, out _) && Path.IsPathRooted(p.Destination)) return p;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException) { }
        }
        return new Preferences();
    }

    internal void Save() => Atomic(Settings, Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(this)));

    internal static string LoadAccount()
    {
        if (!File.Exists(Account)) return null;
        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(Account), null, DataProtectionScope.CurrentUser));
        }
        catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException) { return null; }
    }

    internal static void SaveAccount(string token)
    {
        if (token == null) File.Delete(Account);
        else Atomic(Account, ProtectedData.Protect(Encoding.UTF8.GetBytes(token), null, DataProtectionScope.CurrentUser));
    }

    static void Atomic(string path, byte[] bytes)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, bytes);
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
