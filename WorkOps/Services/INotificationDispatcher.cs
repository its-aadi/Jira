namespace WorkOps.Services;

public sealed record NotificationPayload(
    int UserId,
    string Type,
    string Title,
    string Body,
    string Url,
    string? IssueKey = null,
    string? ProjectKey = null,
    int? NotificationId = null,
    DateTime? CreatedUtc = null);

public interface INotificationDispatcher
{
    Task DispatchAsync(NotificationPayload payload, CancellationToken cancellationToken = default);
}
