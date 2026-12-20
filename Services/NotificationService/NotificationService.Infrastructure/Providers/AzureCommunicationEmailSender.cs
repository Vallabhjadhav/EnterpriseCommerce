using Azure;
using Azure.Communication.Email;
using Microsoft.Extensions.Configuration;
using NotificationService.Application;
using AppEmailMessage = NotificationService.Application.EmailMessage;
using AzureEmailMessage = Azure.Communication.Email.EmailMessage;

namespace NotificationService.Infrastructure.Providers;

public sealed class AzureCommunicationEmailSender(
    IConfiguration configuration) : INotificationSender
{
    public async Task<string> SendAsync(
        AppEmailMessage message,
        CancellationToken cancellationToken)
    {
        var connectionString =
            configuration["AzureCommunicationServices:ConnectionString"] ?? "";
        var senderAddress =
            configuration["AzureCommunicationServices:SenderAddress"] ?? "";
        if (string.IsNullOrWhiteSpace(connectionString) ||
            string.IsNullOrWhiteSpace(senderAddress))
            throw new InvalidOperationException(
                "Azure Communication Services email configuration is missing.");

        var client = new EmailClient(connectionString);
        var content = new EmailContent(message.Subject)
        {
            Html = message.HtmlBody
        };
        var recipients = new EmailRecipients(
            new[] { new EmailAddress(message.To) });
        var email = new AzureEmailMessage(senderAddress, recipients, content);
        var operation = await client.SendAsync(
            WaitUntil.Completed,
            email,
            cancellationToken);
        return operation.Id;
    }
}
