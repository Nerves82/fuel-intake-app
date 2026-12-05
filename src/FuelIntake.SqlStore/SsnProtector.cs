using System.Security.Cryptography;
using System.Text;

namespace FuelIntake.SqlStore;

/// <summary>
/// Encrypts SSNs before they reach the database, so a copy of the database (or a stray query) never shows them.
/// The database keeps the ciphertext plus the last four digits for masked display.
/// </summary>
public interface ISsnProtector
{
    byte[] Protect(string ssn);
    string Unprotect(byte[] cipher);
}

/// <summary>
/// AES-256-GCM with a 32-byte key. Layout: version byte (1) | 12-byte nonce | 16-byte tag | ciphertext.
/// EXPERIMENT ONLY: the key comes from the experiment settings file. For PROD the key belongs in Azure Key Vault
/// (Always Encrypted, or held by the API), never on a laptop.
/// </summary>
public sealed class AesGcmSsnProtector : ISsnProtector
{
    private const byte Version = 1;
    private const int NonceSize = 12, TagSize = 16;
    private readonly byte[] key;

    public AesGcmSsnProtector(byte[] key)
    {
        if (key.Length != 32) throw new ArgumentException("The SSN key must be 32 bytes (base64 of 32 random bytes).", nameof(key));
        this.key = key.ToArray();
    }

    /// <summary>A new random key, base64, for a DEV settings file.</summary>
    public static string NewKey() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    public byte[] Protect(string ssn)
    {
        var plain = Encoding.UTF8.GetBytes(ssn);
        var output = new byte[1 + NonceSize + TagSize + plain.Length];
        output[0] = Version;
        var nonce = output.AsSpan(1, NonceSize);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(key, TagSize);
        aes.Encrypt(nonce, plain, output.AsSpan(1 + NonceSize + TagSize), output.AsSpan(1 + NonceSize, TagSize));
        return output;
    }

    public string Unprotect(byte[] cipher)
    {
        if (cipher.Length < 1 + NonceSize + TagSize || cipher[0] != Version)
            throw new CryptographicException("This SSN was saved in a format this app can't read.");
        var plain = new byte[cipher.Length - 1 - NonceSize - TagSize];
        using var aes = new AesGcm(key, TagSize);
        aes.Decrypt(cipher.AsSpan(1, NonceSize), cipher.AsSpan(1 + NonceSize + TagSize), cipher.AsSpan(1 + NonceSize, TagSize), plain);
        return Encoding.UTF8.GetString(plain);
    }
}

/// <summary>
/// DEV only (made-up SSNs): a test SSN saved with another computer's or an older test key reads as blank instead of
/// stopping the client from opening.
/// </summary>
public sealed class DevSsnProtector(ISsnProtector inner) : ISsnProtector
{
    public byte[] Protect(string ssn) => inner.Protect(ssn);

    public string Unprotect(byte[] cipher)
    {
        try { return inner.Unprotect(cipher); }
        catch (CryptographicException) { return ""; }
    }
}
