using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FrameLink.Core.Security;

/// <summary>
/// Nơi lưu token TV / SmartThings. SQLite chỉ giữ "khoá tham chiếu" (token_ref), không giữ token.
/// App WinUI dùng Windows Credential Locker (PasswordVault); CLI dùng DpapiFileSecretStore.
/// </summary>
public interface ISecretStore
{
    string? Get(string key);
    void Set(string key, string value);
    void Remove(string key);
}

/// <summary>
/// Lưu bí mật trong một file, mã hoá bằng DPAPI theo tài khoản Windows hiện tại.
/// Trên Linux/macOS (chỉ dùng cho phát triển/test) file được chmod 600 và không mã hoá.
/// </summary>
public sealed class DpapiFileSecretStore : ISecretStore
{
    private readonly string _path;
    private readonly object _gate = new();
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("FrameLink.v1");

    public DpapiFileSecretStore(string path) => _path = path;

    private Dictionary<string, string> Load()
    {
        if (!File.Exists(_path)) return new();
        var raw = File.ReadAllBytes(_path);
        if (OperatingSystem.IsWindows()) raw = ProtectedData.Unprotect(raw, Entropy, DataProtectionScope.CurrentUser);
        return JsonSerializer.Deserialize<Dictionary<string, string>>(raw) ?? new();
    }

    private void Save(Dictionary<string, string> d)
    {
        var raw = JsonSerializer.SerializeToUtf8Bytes(d);
        if (OperatingSystem.IsWindows()) raw = ProtectedData.Protect(raw, Entropy, DataProtectionScope.CurrentUser);
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllBytes(_path, raw);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(_path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    public string? Get(string key) { lock (_gate) return Load().GetValueOrDefault(key); }
    public void Set(string key, string value) { lock (_gate) { var d = Load(); d[key] = value; Save(d); } }
    public void Remove(string key) { lock (_gate) { var d = Load(); if (d.Remove(key)) Save(d); } }
}

public sealed class InMemorySecretStore : ISecretStore
{
    private readonly Dictionary<string, string> _d = new();
    public string? Get(string key) { lock (_d) return _d.GetValueOrDefault(key); }
    public void Set(string key, string value) { lock (_d) _d[key] = value; }
    public void Remove(string key) { lock (_d) _d.Remove(key); }
}
