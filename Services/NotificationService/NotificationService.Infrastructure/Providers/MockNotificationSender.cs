using NotificationService.Application;

namespace NotificationService.Infrastructure.Providers;

public sealed class MockNotificationSender : INotificationSender
{
    public Task<string> SendAsync(EmailMessage message, CancellationToken cancellationToken)
        => Task.FromResult($"mock_email_{Guid.NewGuid():N}");
}
