namespace WorkOps.Options;

public sealed class GitHubOptions
{
    public const string SectionName = "GitHub";

    /// <summary>When false, OAuth and webhook processing are disabled.</summary>
    public bool Enabled { get; set; }

    public string ClientId { get; set; } = string.Empty;
    public string ClientSecret { get; set; } = string.Empty;
    public string CallbackPath { get; set; } = "/api/integrations/github/callback";

    public bool IsConfigured =>
        Enabled &&
        !string.IsNullOrWhiteSpace(ClientId) &&
        !string.IsNullOrWhiteSpace(ClientSecret);
}
