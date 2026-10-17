using Microsoft.Extensions.Options;

namespace HealthTrack.Services;

/// <summary>Settings bound from the "Encryption" configuration section (Encryption:Key, set with dotnet user-secrets).</summary>
public class EncryptionOptions
{
    public const string SectionName = "Encryption";
    public const int KeySizeBytes = 32;

    /// <summary>Base64 of exactly 32 random bytes (AES-256 key).</summary>
    public string? Key { get; set; }

    /// <summary>Decodes and checks the key. Returns an error that says what is wrong and how to fix it; never includes the key value.</summary>
    public static string? TryGetKey(string? value, out byte[] key)
    {
        const string fix = "Generate 32 random bytes as Base64 and store them with: dotnet user-secrets set \"Encryption:Key\" \"<base64-32-bytes>\" --project HealthTrack.csproj";
        key = [];
        if (string.IsNullOrWhiteSpace(value))
        {
            return $"The configuration value 'Encryption:Key' is missing. {fix}";
        }

        Span<byte> buffer = new byte[value.Length];
        if (!Convert.TryFromBase64String(value, buffer, out var written))
        {
            return $"The configuration value 'Encryption:Key' is not valid Base64. {fix}";
        }

        if (written != KeySizeBytes)
        {
            return $"The configuration value 'Encryption:Key' must decode to exactly {KeySizeBytes} bytes (AES-256) but decodes to {written}. {fix}";
        }

        key = buffer[..written].ToArray();
        return null;
    }
}

/// <summary>Fails application start-up (ValidateOnStart) when Encryption:Key is missing or invalid.</summary>
public class EncryptionOptionsValidator : IValidateOptions<EncryptionOptions>
{
    public ValidateOptionsResult Validate(string? name, EncryptionOptions options)
    {
        var error = EncryptionOptions.TryGetKey(options.Key, out _);
        return error is null ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(error);
    }
}
