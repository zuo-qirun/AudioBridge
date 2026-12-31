using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace AudioBridge;

public sealed class Identity : IDisposable
{
    readonly string folder;
    readonly object gate = new();
    string? code, token;
    long expires;
    int attempts;
    public X509Certificate2 Certificate { get; }
    public string Fingerprint => Certificate.GetCertHashString(HashAlgorithmName.SHA256);
    public string? PairingCode
    {
        get { lock (gate) return Environment.TickCount64 < expires ? code : null; }
    }
    public bool Paired { get { lock (gate) return token != null; } }

    public Identity(string directory)
    {
        folder = directory;
        Directory.CreateDirectory(folder);
        byte[]? pfx = Read("identity");
        if (pfx == null)
        {
            using var key = RSA.Create(2048);
            var request = new CertificateRequest("CN=AudioBridge", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var cert = request.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddYears(10));
            pfx = cert.Export(X509ContentType.Pfx);
            Save("identity", pfx);
        }
        Certificate = X509CertificateLoader.LoadPkcs12(pfx, null, X509KeyStorageFlags.DefaultKeySet);
        if (Read("phone") is { } bytes) token = Convert.ToHexString(bytes);
    }
    byte[]? Read(string name)
    {
        var path = Path.Combine(folder, name);
        return File.Exists(path) ? ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser) : null;
    }
    void Save(string name, byte[] value)
    {
        var path = Path.Combine(folder, name);
        File.WriteAllBytes(path + ".tmp", ProtectedData.Protect(value, null, DataProtectionScope.CurrentUser));
        File.Move(path + ".tmp", path, true);
    }
    public void EnablePairing()
    {
        lock (gate)
        {
            code = RandomNumberGenerator.GetInt32(100000000).ToString("D8");
            expires = Environment.TickCount64 + 120000;
            attempts = 0;
        }
    }
    public void CancelPairing() { lock (gate) code = null; }
    public void Forget()
    {
        lock (gate)
        {
            File.Delete(Path.Combine(folder, "phone"));
            code = token = null;
        }
    }
    public string? Login(string credential)
    {
        lock (gate)
        {
            if (credential.Length == 64 && token != null &&
                CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(token), Encoding.ASCII.GetBytes(credential)))
                return token;
            if (credential.Length != 8 || PairingCode == null) return null;
            if (++attempts >= 5) expires = 0;
            if (code != credential) return null;
            var secret = RandomNumberGenerator.GetBytes(32);
            Save("phone", secret);
            code = null;
            return token = Convert.ToHexString(secret);
        }
    }
    public void Dispose() => Certificate.Dispose();
}

