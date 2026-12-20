using System.Text;
using RabbitMQ.Client;

namespace EnterpriseCommerce.Messaging;

public sealed class RabbitMqPublisher
{
    private readonly IConnection _connection;

    public RabbitMqPublisher(IConnection connection)
    {
        _connection = connection;
    }

    public async Task PublishAsync(
        string routingKey,
        string json,
        CancellationToken cancellationToken)
    {
        await using var channel = await _connection.CreateChannelAsync(
            cancellationToken: cancellationToken);

        await channel.ExchangeDeclareAsync(
            "enterprisecommerce.events",
            ExchangeType.Topic,
            durable: true,
            autoDelete: false,
            cancellationToken: cancellationToken);

        var properties = new BasicProperties
        {
            Persistent = true,
            ContentType = "application/json"
        };

        await channel.BasicPublishAsync(
            "enterprisecommerce.events",
            routingKey,
            mandatory: true,
            basicProperties: properties,
            body: Encoding.UTF8.GetBytes(json),
            cancellationToken: cancellationToken);
    }
}
