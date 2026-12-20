using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using OtpNet;
using QRCoder;

namespace Idara.Api;

/// <summary>
/// Two-step sign-in (from QuranClass): 6-digit codes from an authenticator app, and recovery codes
/// that work once each, for a lost phone. Secrets are encrypted with a key made from Jwt:Key, so after
/// Jwt__Key changes people sign in with a recovery code and turn it off and on again.
/// </summary>
public class TwoFactor(byte[] jwtKey)
{
    const string App = "Idara-tul-Khalil";
    const int MostWrong = 5;
    static readonly TimeSpan Window = TimeSpan.FromMinutes(15);
    // Without 0/O and 1/I/L, which are easily misread on paper
    const string Alphabet = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";

    readonly byte[] key = SHA256.HashData([.. "two-factor:"u8, .. jwtKey]);
    readonly ConcurrentDictionary<int, (int Count, DateTime Since)> wrong = new();

    /// <summary>A new secret. Nothing changes at sign-in until TurnOn.</summary>
    public (string Secret, string Qr) Start(AdminAccount account)
    {
        var secret = Base32Encoding.ToString(KeyGeneration.GenerateRandomKey(20));
        account.TwoFactorSecret = Encrypt(secret);
        var uri = $"otpauth://totp/{Uri.EscapeDataString($"{App}:{account.Username}")}?secret={secret}&issuer={Uri.EscapeDataString(App)}&digits=6&period=30";
        using var data = QRCodeGenerator.GenerateQrCode(uri, QRCodeGenerator.ECCLevel.M);
        using var svg = new SvgQRCode(data);
        return (secret, svg.GetGraphic(5));
    }

    /// <summary>The recovery codes, which can be shown only now; null when the code is wrong.</summary>
    public List<string>? TurnOn(AdminAccount account, string code)
    {
        if (!IsAppCode(account, code)) return null;
        var codes = Enumerable.Range(0, 10).Select(_ => RandomNumberGenerator.GetString(Alphabet, 10).Insert(5, "-")).ToList();
        (account.TwoFactorOn, account.RecoveryCodes) = (true, string.Join('\n', codes.Select(Hash)));
        return codes;
    }

    public static void TurnOff(AdminAccount account) =>
        (account.TwoFactorOn, account.TwoFactorSecret, account.TwoFactorLastStep, account.RecoveryCodes) = (false, null, null, null);

    public static int CodesLeft(AdminAccount account) => account.RecoveryCodes?.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length ?? 0;

    public bool IsLocked(AdminAccount account) => wrong.TryGetValue(account.Id, out var w) && w.Count >= MostWrong && DateTime.UtcNow - w.Since < Window;

    /// <summary>A code from the app or a recovery code, which is then used up. Save the account afterwards.</summary>
    public bool Check(AdminAccount account, string code)
    {
        if (IsAppCode(account, code) || IsRecoveryCode(account, code))
        {
            wrong.TryRemove(account.Id, out _);
            return true;
        }
        var now = DateTime.UtcNow;
        wrong.AddOrUpdate(account.Id, (1, now), (_, w) => now - w.Since < Window ? (w.Count + 1, w.Since) : (1, now));
        return false;
    }

    bool IsAppCode(AdminAccount account, string code)
    {
        var digits = new string([.. code.Where(char.IsAsciiDigit)]);
        if (digits.Length != 6 || Decrypt(account.TwoFactorSecret) is not { } secret) return false;
        // One step either side, for a phone whose clock is a little off. Each code works only once.
        if (!new Totp(Base32Encoding.ToBytes(secret)).VerifyTotp(digits, out var step, new VerificationWindow(1, 1)) || step <= account.TwoFactorLastStep) return false;
        account.TwoFactorLastStep = step;
        return true;
    }

    static bool IsRecoveryCode(AdminAccount account, string code)
    {
        var codes = (account.RecoveryCodes ?? "").Split('\n').ToList();
        if (!codes.Remove(Hash(code))) return false;
        account.RecoveryCodes = string.Join('\n', codes);
        return true;
    }

    static string Hash(string code) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(new string([.. code.Where(char.IsLetterOrDigit)]).ToUpperInvariant())));

    string Encrypt(string text)
    {
        var (nonce, data, tag) = (RandomNumberGenerator.GetBytes(12), Encoding.UTF8.GetBytes(text), new byte[16]);
        var cipher = new byte[data.Length];
        using var aes = new AesGcm(key, tag.Length);
        aes.Encrypt(nonce, data, cipher, tag);
        return Convert.ToBase64String([.. nonce, .. tag, .. cipher]);
    }

    string? Decrypt(string? stored)
    {
        if (stored == null) return null;
        try
        {
            var bytes = Convert.FromBase64String(stored).AsSpan();
            var text = new byte[bytes.Length - 28];
            using var aes = new AesGcm(key, 16);
            aes.Decrypt(bytes[..12], bytes[28..], bytes[12..28], text);
            return Encoding.UTF8.GetString(text);
        }
        catch (CryptographicException) { return null; } // Jwt__Key was changed
    }
}
