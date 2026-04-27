namespace JiraClone.Options;

public sealed class JwtOptions
{
    public const string SectionName = "Jwt";

    /// <summary>Symmetric signing key; must be 32+ bytes for HS256. Prefer environment variable in production.</summary>
    public string SigningKey { get; set; } = string.Empty;

    public string Issuer { get; set; } = "JiraClone";
    public string Audience { get; set; } = "JiraClone";

    /// <summary>Access JWT lifetime (minutes).</summary>
    public int AccessTokenMinutes { get; set; } = 15;

    /// <summary>If no request or session ping updates activity for this long, the session is ended.</summary>
    public int InactivityTimeoutMinutes { get; set; } = 15;

    /// <summary>Refresh token cookie &amp; server-side cap when &quot;Remember me&quot; is not used (days).</summary>
    public int RefreshTokenSessionDays { get; set; } = 7;

    /// <summary>Refresh token cookie &amp; server-side cap when &quot;Remember me&quot; is used (days).</summary>
    public int RefreshTokenRememberMeDays { get; set; } = 30;
}
