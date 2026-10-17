namespace HealthTrack.ViewModels;

/// <summary>
/// The single client/server password rule (REQ-FUNC-1.1): at least 8 characters with upper case, lower case, digit and
/// symbol. It mirrors the Identity options in Program.cs so client-side validation matches. Reuse it on any password field.
/// </summary>
public static class PasswordRules
{
    public const string Pattern = @"^(?=.*[a-z])(?=.*[A-Z])(?=.*\d)(?=.*[^A-Za-z0-9]).{8,}$";

    public const string ErrorMessage = "Password must be at least 8 characters with an upper case letter, a lower case letter, a digit and a symbol.";
}
