using System.Security.Cryptography;
using System.Text;

namespace SSHTunnel.Services;

/// <summary>Encrypts secrets with Windows DPAPI so only the current Windows user can decrypt them.</summary>
public static class CredentialProtector
{
    private static readonly byte[] Entropy = "SSHTunnel.v1"u8.ToArray();

    public static string Protect(string plain)
    {
        var bytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), Entropy, DataProtectionScope.CurrentUser);
        return Convert.ToBase64String(bytes);
    }

    public static string Unprotect(string protectedBase64)
    {
        try
        {
            var bytes = ProtectedData.Unprotect(Convert.FromBase64String(protectedBase64), Entropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(bytes);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            return string.Empty;
        }
    }
}
