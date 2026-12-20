namespace NotificationService.Application;

public record EmailMessage(string To, string Subject, string HtmlBody);

public interface INotificationSender
{
    Task<string> SendAsync(EmailMessage message, CancellationToken cancellationToken);
}
