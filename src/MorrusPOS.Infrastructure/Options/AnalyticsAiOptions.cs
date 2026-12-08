namespace MorrusPOS.Infrastructure.Options;

public class AnalyticsAiOptions
{
    public const string SectionName = "AnalyticsAi";
    public bool Enabled { get; set; }
    public string BaseUrl { get; set; } = "";
    public string Model { get; set; } = "";
    public string ApiKey { get; set; } = "";
    public int TimeoutSeconds { get; set; } = 45;
    public int MaxOutputTokens { get; set; } = 2000;

    public bool IsValid() => !Enabled || (
        Uri.TryCreate(BaseUrl, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
        && string.IsNullOrEmpty(uri.UserInfo) && string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment)
        && !string.IsNullOrWhiteSpace(Model) && Model.Length <= 200 && !Model.Any(char.IsControl)
        && !string.IsNullOrWhiteSpace(ApiKey) && !ApiKey.Any(c => char.IsWhiteSpace(c) || char.IsControl(c))
        && TimeoutSeconds is >= 1 and <= 120 && MaxOutputTokens is >= 256 and <= 4000);
}
