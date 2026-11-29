using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace Reviteer.Standards.Features.PdfImporter;

/// <summary>Protects locally cached session tokens for the current Windows user.</summary>
[SupportedOSPlatform("windows")]
public static class OcrSessionTokenProtection
{
    public static byte[] Protect(string token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        var bytes = Encoding.UTF8.GetBytes(token);
        try { return ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public static string Unprotect(byte[] protectedToken)
    {
        ArgumentNullException.ThrowIfNull(protectedToken);
        var bytes = ProtectedData.Unprotect(protectedToken, null, DataProtectionScope.CurrentUser);
        try { return Encoding.UTF8.GetString(bytes); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
}
