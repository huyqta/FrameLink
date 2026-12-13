using FrameLink.Core.Security;
using Windows.Security.Credentials;

namespace FrameLink.App.Services;

/// <summary>
/// Lưu token TV/SmartThings trong Windows Credential Locker (mục 8): Windows mã hoá theo tài khoản người dùng.
/// SQLite chỉ giữ khoá tham chiếu (token_ref).
/// </summary>
public sealed class PasswordVaultSecretStore : ISecretStore
{
    private const string Resource = "FrameLink";
    private readonly PasswordVault _vault = new();

    public string? Get(string key)
    {
        try
        {
            var c = _vault.Retrieve(Resource, key);
            c.RetrievePassword();
            return c.Password;
        }
        catch (Exception) { return null; } // không tồn tại → COMException ELEMENT_NOT_FOUND
    }

    public void Set(string key, string value)
    {
        Remove(key);
        _vault.Add(new PasswordCredential(Resource, key, value));
    }

    public void Remove(string key)
    {
        try { _vault.Remove(_vault.Retrieve(Resource, key)); } catch (Exception) { }
    }
}
