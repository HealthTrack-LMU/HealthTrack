using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace HealthTrack.Services;

/// <summary>Thrown when a value cannot be decrypted (wrong key, tampered or malformed data).</summary>
public class EncryptionException : Exception
{
    public EncryptionException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>
/// AES-256-GCM encryption for data at rest (REQ-NF-SEC-3.3). Stored layout, the single source of truth:
/// Base64( nonce[12 bytes] | tag[16 bytes] | ciphertext[n bytes] ). Plaintext is UTF-8; a new random nonce is
/// used for every value. An AesGcm instance is created per call, so the service is thread-safe (Singleton).
/// </summary>
public class EncryptionService : IEncryptionService
{
    private const int NonceSize = 12;
    private const int TagSize = 16;

    private readonly byte[] _key;

    /// <summary>Reads Encryption:Key; throws InvalidOperationException with a fix hint when it is missing or invalid.</summary>
    public EncryptionService(IOptions<EncryptionOptions> options)
    {
        var error = EncryptionOptions.TryGetKey(options.Value.Key, out _key);
        if (error is not null)
        {
            throw new InvalidOperationException(error);
        }
    }

    /// <inheritdoc />
    public string? Encrypt(string? plaintext)
    {
        if (string.IsNullOrEmpty(plaintext))
        {
            return plaintext;
        }

        var data = Encoding.UTF8.GetBytes(plaintext);
        var payload = new byte[NonceSize + TagSize + data.Length];
        var nonce = payload.AsSpan(0, NonceSize);
        var tag = payload.AsSpan(NonceSize, TagSize);
        var cipher = payload.AsSpan(NonceSize + TagSize);

        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(_key, TagSize);
        aes.Encrypt(nonce, data, cipher, tag);
        return Convert.ToBase64String(payload);
    }

    /// <inheritdoc />
    public string? Decrypt(string? ciphertext)
    {
        if (string.IsNullOrEmpty(ciphertext))
        {
            return ciphertext;
        }

        byte[] payload;
        try
        {
            payload = Convert.FromBase64String(ciphertext);
        }
        catch (FormatException ex)
        {
            throw new EncryptionException("The stored value is not valid encrypted data (not Base64).", ex);
        }

        if (payload.Length < NonceSize + TagSize)
        {
            throw new EncryptionException("The stored value is not valid encrypted data (too short).");
        }

        var nonce = payload.AsSpan(0, NonceSize);
        var tag = payload.AsSpan(NonceSize, TagSize);
        var cipher = payload.AsSpan(NonceSize + TagSize);
        var plain = new byte[cipher.Length];
        try
        {
            using var aes = new AesGcm(_key, TagSize);
            aes.Decrypt(nonce, cipher, tag, plain);
        }
        catch (CryptographicException ex)
        {
            throw new EncryptionException("The stored value could not be decrypted: wrong key or the data was modified.", ex);
        }

        return Encoding.UTF8.GetString(plain);
    }
}
