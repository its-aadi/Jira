namespace WorkOps.Services;

public interface IEmailSender
{
    bool IsEnabled { get; }

    Task SendAsync(string toEmail, string subject, string htmlBody, CancellationToken cancellationToken = default);
}
