using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Tsugi.Core;

namespace Tsugi.Data;

/// <summary>Your sign-in for one site. Keys and passwords are stored encrypted (see <see cref="Secrets"/>), never in plain text.</summary>
public sealed class Account
{
    public Site Site { get; set; }
    /// <summary>Danbooru: login name. Gelbooru: user name (for the web sign-in). Zerochan: user name (sent with every request).</summary>
    public string User { get; set; } = "";
    /// <summary>Gelbooru's numeric user ID (Account → Options).</summary>
    public string UserId { get; set; } = "";
    /// <summary>Encrypted: Danbooru or Gelbooru API key.</summary>
    public string KeyProtected { get; set; } = "";
    /// <summary>Encrypted: the site's own sign-in cookie values (Gelbooru pass_hash, Zerochan z_id/z_hash), for favouriting.</summary>
    public string CookieProtected { get; set; } = "";
    public DateTime? LastChecked { get; set; }
    public string LastResult { get; set; } = "";

    public string Key { get => Secrets.Unprotect(KeyProtected); set => KeyProtected = Secrets.Protect(value); }
    public string Cookie { get => Secrets.Unprotect(CookieProtected); set => CookieProtected = Secrets.Protect(value); }
    public bool SignedIn => User.Length > 0 && (Site == Site.Zerochan || KeyProtected.Length > 0);
}

/// <summary>Encrypts with Windows' own protection for this user (DPAPI), so the file is useless on another PC or account.</summary>
public static class Secrets
{
    private static readonly byte[] Salt = Encoding.UTF8.GetBytes("Tsugi.accounts.v1");

    public static string Protect(string plain)
    {
        if (string.IsNullOrEmpty(plain)) return "";
        byte[] data = Encoding.UTF8.GetBytes(plain);
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            return "dpapi:" + Convert.ToBase64String(ProtectedData.Protect(data, Salt, DataProtectionScope.CurrentUser));
        return "plain:" + Convert.ToBase64String(data);      // tests on Linux only
    }

    public static string Unprotect(string stored)
    {
        if (string.IsNullOrEmpty(stored)) return "";
        try
        {
            if (stored.StartsWith("dpapi:") && RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(stored[6..]), Salt, DataProtectionScope.CurrentUser));
            if (stored.StartsWith("plain:")) return Encoding.UTF8.GetString(Convert.FromBase64String(stored[6..]));
        }
        catch (Exception e) { AppLog.Warn("A saved sign-in couldn't be read (it may be from another PC or Windows account): " + e.Message); }
        return "";
    }
}

/// <summary>accounts.json in the data folder.</summary>
public sealed class AccountStore
{
    private readonly string _path;
    private readonly Dictionary<Site, Account> _all = new();
    public event Action? Changed;

    public AccountStore(string path)
    {
        _path = path;
        try
        {
            if (File.Exists(path))
                foreach (var a in JsonSerializer.Deserialize<List<Account>>(File.ReadAllText(path)) ?? new()) _all[a.Site] = a;
        }
        catch (Exception e) { AppLog.Warn("Saved sign-ins couldn't be read: " + e.Message); }
        foreach (var s in Sites.All) if (!_all.ContainsKey(s)) _all[s] = new Account { Site = s };
    }

    public Account this[Site s] => _all[s];

    public void Save()
    {
        try { AppPaths.WriteAtomic(_path, JsonSerializer.Serialize(_all.Values.OrderBy(a => a.Site).ToList(), new JsonSerializerOptions { WriteIndented = true })); }
        catch (Exception e) { AppLog.Error("Sign-ins couldn't be saved: " + e.Message); }
        Changed?.Invoke();
    }
}
