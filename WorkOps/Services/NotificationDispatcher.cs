using System.Net;
using System.Text.Json;
using WorkOps.Hubs;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;
using WebPush;
using WorkOps.Options;

namespace WorkOps.Services;

public sealed class NotificationDispatcher : INotificationDispatcher
{
    private readonly IWorkOpsRepository _repository;
    private readonly IHubContext<NotificationsHub> _hubContext;
    private readonly IEmailSender _emailSender;
    private readonly EmailOptions _emailOptions;
    private readonly VapidDetails? _vapidDetails;
    private readonly WebPushClient _webPushClient = new();
    private readonly ILogger<NotificationDispatcher> _logger;

    public NotificationDispatcher(
        IWorkOpsRepository repository,
        IHubContext<NotificationsHub> hubContext,
        IEmailSender emailSender,
        IOptions<EmailOptions> emailOptions,
        IOptions<WebPushOptions> webPushOptions,
        ILogger<NotificationDispatcher> logger)
    {
        _repository = repository;
        _hubContext = hubContext;
        _emailSender = emailSender;
        _emailOptions = emailOptions.Value;
        _logger = logger;
        var opts = webPushOptions.Value;
        if (opts.IsConfigured)
        {
            _vapidDetails = new VapidDetails(opts.Subject, opts.PublicKey, opts.PrivateKey);
        }
    }

    public async Task DispatchAsync(NotificationPayload payload, CancellationToken cancellationToken = default)
    {
        var notificationId = payload.NotificationId;
        var createdUtc = payload.CreatedUtc ?? DateTime.UtcNow;

        if (notificationId is null or <= 0)
        {
            notificationId = await _repository.InsertNotificationAsync(
                payload.UserId,
                payload.Type,
                payload.Title,
                payload.Body,
                payload.Url,
                payload.IssueKey,
                payload.ProjectKey);
            createdUtc = DateTime.UtcNow;
        }

        var hubPayload = new
        {
            id = notificationId,
            title = payload.Title,
            body = payload.Body,
            url = payload.Url,
            issueKey = payload.IssueKey,
            projectKey = payload.ProjectKey,
            createdUtc
        };

        await _hubContext.Clients
            .User(payload.UserId.ToString())
            .SendAsync("notificationReceived", hubPayload, cancellationToken);

        await SendWebPushAsync(payload.UserId, hubPayload, cancellationToken);

        if (_emailOptions.IsConfigured &&
            await _repository.GetUserEmailNotificationsEnabledAsync(payload.UserId))
        {
            var email = await _repository.GetUserEmailByIdAsync(payload.UserId);
            if (!string.IsNullOrWhiteSpace(email))
            {
                var html = $"""
                    <p>{System.Net.WebUtility.HtmlEncode(payload.Body)}</p>
                    <p><a href="{System.Net.WebUtility.HtmlEncode(payload.Url)}">Open in WorkOps</a></p>
                    """;
                await _emailSender.SendAsync(email, payload.Title, html, cancellationToken);
            }
        }
    }

    private async Task SendWebPushAsync(int userId, object hubPayload, CancellationToken cancellationToken)
    {
        if (_vapidDetails is null)
        {
            return;
        }

        var subscriptions = await _repository.GetPushSubscriptionsAsync(userId);
        if (subscriptions.Count == 0)
        {
            return;
        }

        var jsonPayload = JsonSerializer.Serialize(hubPayload);
        foreach (var subscription in subscriptions)
        {
            try
            {
                var pushSubscription = new PushSubscription(subscription.Endpoint, subscription.P256dh, subscription.Auth);
                await _webPushClient.SendNotificationAsync(pushSubscription, jsonPayload, _vapidDetails, cancellationToken);
            }
            catch (WebPushException ex) when (ex.StatusCode == HttpStatusCode.Gone || ex.StatusCode == HttpStatusCode.NotFound)
            {
                await _repository.RemovePushSubscriptionAsync(userId, subscription.Endpoint);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Web push failed for user {UserId}", userId);
            }
        }
    }
}
