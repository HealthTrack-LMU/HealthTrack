namespace HealthTrack.ViewModels;

// One entry of the provider dropdown (kept free of MVC types so the service does not depend on them).
public record ProviderOption(string Id, string DisplayName);
