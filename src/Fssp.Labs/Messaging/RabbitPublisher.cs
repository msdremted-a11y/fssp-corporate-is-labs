using System.Text.Json;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;

namespace Fssp.Labs.Messaging;

public interface IRabbitPublisher
{
    Task PublishAsync(ImportMessage message, CancellationToken cancellationToken);
}

/// <summary>
/// Издатель лабораторной №3: сериализует ImportMessage в JSON и публикует его
/// в обмен fssp.imports persistent-сообщением (DeliveryMode=Persistent), чтобы
/// сообщение переживало перезапуск брокера вместе с durable-очередью.
/// Подключение и канал создаются лениво при первой публикации; топология
/// объявляется идемпотентно.
/// </summary>
public sealed class RabbitPublisher(
    IOptions<RabbitMqOptions> options,
    ILogger<RabbitPublisher> logger) : IRabbitPublisher, IAsyncDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly RabbitMqOptions _options = options.Value;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IConnection? _connection;
    private IChannel? _channel;

    public async Task PublishAsync(ImportMessage message, CancellationToken cancellationToken)
    {
        var channel = await GetChannelAsync(cancellationToken);
        var body = JsonSerializer.SerializeToUtf8Bytes(message, JsonOptions);
        var properties = new BasicProperties
        {
            Persistent = true,
            ContentType = "application/json",
        };

        await channel.BasicPublishAsync(
            _options.Exchange, _options.RoutingKey,
            mandatory: true, properties, body, cancellationToken);

        logger.LogInformation(
            "Опубликовано в {Exchange} (ключ {RoutingKey}): файл {FileName}, SHA-256 {FileHash}.",
            _options.Exchange, _options.RoutingKey, message.FileName, message.FileHash);
    }

    private async Task<IChannel> GetChannelAsync(CancellationToken cancellationToken)
    {
        if (_channel is { IsOpen: true })
            return _channel;

        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_channel is { IsOpen: true })
                return _channel;

            var factory = new ConnectionFactory
            {
                HostName = _options.HostName,
                Port = _options.Port,
                UserName = _options.UserName,
                Password = _options.Password,
            };
            _connection = await factory.CreateConnectionAsync(cancellationToken);
            _channel = await _connection.CreateChannelAsync(cancellationToken: cancellationToken);
            await RabbitTopology.DeclareAsync(_channel, _options, cancellationToken);
            return _channel;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_channel is not null)
            await _channel.DisposeAsync();
        if (_connection is not null)
            await _connection.DisposeAsync();
        _gate.Dispose();
    }
}
