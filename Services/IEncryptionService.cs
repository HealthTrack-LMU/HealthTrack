namespace HealthTrack.Services;

/// <summary>Encrypts and decrypts text values stored at rest (REQ-NF-SEC-3.3).</summary>
public interface IEncryptionService
{
    /// <summary>Encrypts text to a Base64 string. null and "" pass through unchanged.</summary>
    string? Encrypt(string? plaintext);

    /// <summary>Decrypts a value made by <see cref="Encrypt"/>. null and "" pass through; tampered input throws <see cref="EncryptionException"/>.</summary>
    string? Decrypt(string? ciphertext);
}
