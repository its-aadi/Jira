namespace WorkOps.Options;

public sealed class WebPushOptions
{
    public const string SectionName = "WebPush";

    /// <summary>When false, browser push is skipped (in-app + SignalR still work).</summary>
    public bool Enabled { get; set; }

    public string Subject { get; set; } = "mailto:admin@workops.local";
    public string PublicKey { get; set; } = string.Empty;
    public string PrivateKey { get; set; } = string.Empty;

    public bool IsConfigured =>
        Enabled &&
        !string.IsNullOrWhiteSpace(Subject) &&
        !string.IsNullOrWhiteSpace(PublicKey) &&
        !string.IsNullOrWhiteSpace(PrivateKey);
}
