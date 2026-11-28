using RabbitMQ.Client;

namespace Fssp.Labs.Messaging;

/// <summary>
/// Топология лабораторной №3: durable direct exchange fssp.imports с durable
/// очередью fssp.imports (routing key csv). Отклонённые без requeue сообщения
/// через dead-letter exchange fssp.imports.dead попадают в durable очередь
/// ошибок fssp.imports.errors. Объявление идемпотентно и выполняется как
/// издателем, так и потребителем при подключении.
/// </summary>
public static class RabbitTopology
{
    public static async Task DeclareAsync(
        IChannel channel, RabbitMqOptions options, CancellationToken cancellationToken)
    {
        await channel.ExchangeDeclareAsync(
            options.DeadExchange, ExchangeType.Direct,
            durable: true, autoDelete: false, arguments: null,
            cancellationToken: cancellationToken);
        await channel.QueueDeclareAsync(
            options.ErrorQueue,
            durable: true, exclusive: false, autoDelete: false, arguments: null,
            cancellationToken: cancellationToken);
        await channel.QueueBindAsync(
            options.ErrorQueue, options.DeadExchange, options.RoutingKey,
            arguments: null, cancellationToken: cancellationToken);

        var queueArguments = new Dictionary<string, object?>
        {
            ["x-dead-letter-exchange"] = options.DeadExchange,
            ["x-dead-letter-routing-key"] = options.RoutingKey,
        };
        await channel.ExchangeDeclareAsync(
            options.Exchange, ExchangeType.Direct,
            durable: true, autoDelete: false, arguments: null,
            cancellationToken: cancellationToken);
        await channel.QueueDeclareAsync(
            options.Queue,
            durable: true, exclusive: false, autoDelete: false, arguments: queueArguments,
            cancellationToken: cancellationToken);
        await channel.QueueBindAsync(
            options.Queue, options.Exchange, options.RoutingKey,
            arguments: null, cancellationToken: cancellationToken);
    }
}
