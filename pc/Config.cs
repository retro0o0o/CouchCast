using System.Security.Cryptography;
using System.Text.Json;

namespace CouchCast;

public sealed class Tv
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "TV";
    public string Ip { get; set; } = "";
    /// <summary>Shared secret from pairing, encrypted for this Windows user (DPAPI).</summary>
    public string SecretProtected { get; set; } = "";
    public byte[] GetSecret() => ProtectedData.Unprotect(Convert.FromBase64String(SecretProtected), null, DataProtectionScope.CurrentUser);
    public void SetSecret(byte[] s) => SecretProtected = Convert.ToBase64String(ProtectedData.Protect(s, null, DataProtectionScope.CurrentUser));
}

public sealed class Config
{
    public string PcId { get; set; } = "";
    public List<Tv> Tvs { get; set; } = new();
    public bool MuteLaptop { get; set; } = true;
    public string LastFolder { get; set; } = "";
    /// <summary>Where each movie was stopped, in seconds.</summary>
    public Dictionary<string, double> Resume { get; set; } = new();

    public static string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CouchCast");
    static string FilePath => Path.Combine(Dir, "config.json");
    static readonly object gate = new();

    public static Config Load()
    {
        var c = Read(FilePath) ?? Read(FilePath + ".bak") ?? new Config();
        if (c.PcId == "") { c.PcId = Convert.ToHexString(RandomNumberGenerator.GetBytes(8)); c.Save(); }
        return c;
    }

    static Config? Read(string p)
    {
        try { return JsonSerializer.Deserialize<Config>(File.ReadAllText(p)); } catch { return null; }
    }

    public void Save()
    {
        lock (gate)
        {
            Directory.CreateDirectory(Dir);
            while (Resume.Count > 100) Resume.Remove(Resume.Keys.First());
            File.WriteAllText(FilePath + ".tmp", JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(FilePath + ".tmp", FilePath, true);
            File.Copy(FilePath, FilePath + ".bak", true);
        }
    }
}