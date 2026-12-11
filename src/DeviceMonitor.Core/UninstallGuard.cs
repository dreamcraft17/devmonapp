using System.Security.Cryptography;
using System.Text;

namespace DeviceMonitor.Core;

/// <summary>
/// Pemeriksa kata sandi uninstall. Yang disimpan hanya hash PBKDF2-SHA256 (bukan kata sandinya).
/// Catatan: ini penghalang untuk staff biasa, bukan perlindungan mutlak terhadap admin lokal.
/// </summary>
public static class UninstallGuard
{
    private const int Iterations = 200000;
    private static readonly byte[] Salt = Convert.FromBase64String("A/oxtoo6zU5Cw6F+xX2WzA==");
    private static readonly byte[] Hash = Convert.FromBase64String("DfN9NSbefNrZNcKX8K8SeKlsPdMlgQ3E46hdGkTE+RE=");

    public static bool Verify(string? password)
    {
        if (string.IsNullOrEmpty(password)) return false;
        var h = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), Salt, Iterations, HashAlgorithmName.SHA256, Hash.Length);
        return CryptographicOperations.FixedTimeEquals(h, Hash);
    }
}
