namespace HealthTrack.Services;

/// <summary>Shared decrypt-without-throwing helper for services that show stored text (the Trainer pages, feedback).</summary>
public static class EncryptionExtensions
{
    /// <summary>
    /// Decrypts a stored value. Returns false (and null text) when it cannot be decrypted, instead of throwing, so one bad
    /// value never stops a page. A null or empty value is "readable" and gives itself back.
    /// </summary>
    public static bool TryDecrypt(this IEncryptionService encryption, string? ciphertext, out string? plaintext)
    {
        try
        {
            plaintext = encryption.Decrypt(ciphertext);
            return true;
        }
        catch (EncryptionException)
        {
            plaintext = null;
            return false;
        }
    }
}
