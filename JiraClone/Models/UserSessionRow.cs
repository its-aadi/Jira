namespace JiraClone.Models;

public sealed class UserSessionRow
{
    public required Guid Id { get; init; }
    public required int UserId { get; init; }
    public required string RefreshTokenHash { get; init; }
    public required DateTime LastActivityUtc { get; init; }
    public DateTime? RevokedUtc { get; init; }
}
