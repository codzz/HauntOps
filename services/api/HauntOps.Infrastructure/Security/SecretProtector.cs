using System.Security.Cryptography;
using System.Text;

namespace HauntOps.Infrastructure.Security;

/// <summary>
/// Encrypts integration credentials with AES-256-GCM using HAUNTOPS_ENCRYPTION_KEY (32 bytes, base64).
/// Format: "v1:" + base64(nonce[12] | ciphertext | tag[16]). The associated data binds each ciphertext to its
/// integration row, so a ciphertext copied to another row does not decrypt. The worker implements the same format.
/// </summary>
public sealed class SecretProtector
{
    public const string KeyVariable = "HAUNTOPS_ENCRYPTION_KEY";
    private const string Prefix = "v1:";
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private readonly byte[]? _key;

    private SecretProtector(byte[]? key, string? problem)
    {
        _key = key;
        Problem = problem;
    }

    /// <summary>Why secrets cannot be stored, or null when a valid key is configured.</summary>
    public string? Problem { get; }

    public bool IsConfigured => _key is not null;

    /// <summary>
    /// Reads the key. A missing or placeholder value disables credential storage (reported, not fatal);
    /// a value that is present but malformed is a configuration error and stops startup.
    /// </summary>
    public static SecretProtector FromConfiguration(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.StartsWith("CHANGE_ME", StringComparison.Ordinal))
            return new SecretProtector(null, $"{KeyVariable} is not set, so integration credentials cannot be stored. See .env.example.");
        byte[] key;
        try
        {
            key = Convert.FromBase64String(value.Trim());
        }
        catch (FormatException)
        {
            throw new InvalidOperationException($"{KeyVariable} must be 32 random bytes encoded as base64 (for example: openssl rand -base64 32).");
        }
        if (key.Length != 32)
            throw new InvalidOperationException($"{KeyVariable} must decode to exactly 32 bytes; it decodes to {key.Length}.");
        return new SecretProtector(key, null);
    }

    public string Protect(string plaintext, string associatedData)
    {
        var key = _key ?? throw new InvalidOperationException(Problem);
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var data = Encoding.UTF8.GetBytes(plaintext);
        var cipher = new byte[data.Length];
        var tag = new byte[TagSize];
        using (var aes = new AesGcm(key, TagSize))
            aes.Encrypt(nonce, data, cipher, tag, Encoding.UTF8.GetBytes(associatedData));
        return Prefix + Convert.ToBase64String([.. nonce, .. cipher, .. tag]);
    }

    public string Unprotect(string protectedValue, string associatedData)
    {
        var key = _key ?? throw new InvalidOperationException(Problem);
        if (!protectedValue.StartsWith(Prefix, StringComparison.Ordinal)) throw new CryptographicException("Unknown secret format.");
        var raw = Convert.FromBase64String(protectedValue[Prefix.Length..]);
        if (raw.Length < NonceSize + TagSize) throw new CryptographicException("Secret is truncated.");
        var nonce = raw.AsSpan(0, NonceSize);
        var tag = raw.AsSpan(raw.Length - TagSize);
        var cipher = raw.AsSpan(NonceSize, raw.Length - NonceSize - TagSize);
        var plain = new byte[cipher.Length];
        using (var aes = new AesGcm(key, TagSize))
            aes.Decrypt(nonce, cipher, tag, plain, Encoding.UTF8.GetBytes(associatedData));
        return Encoding.UTF8.GetString(plain);
    }

    /// <summary>The part of a secret shown back to users: its last four characters.</summary>
    public static string Hint(string secret) => secret.Length <= 8 ? "••••" : "••••" + secret[^4..];
}
