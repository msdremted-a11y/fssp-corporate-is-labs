using System.Text.Json;
using Fssp.Labs.Etl;
using Fssp.Labs.Services;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace Fssp.Labs.Messaging;

/// <summary>
/// Потребитель лабораторной №3: читает очередь fssp.imports с отключённым
/// auto-ack и подтверждает сообщения только после фактической обработки файла
/// ETL-пайплайном. Успех (Completed, CompletedWithErrors или дубликат по
/// SHA-256) — файл в processed и BasicAckAsync; строки с ошибками валидации
/// считаются успешно обработанным файлом. Статус Failed или неожиданное
/// исключение — файл в failed и BasicNackAsync(requeue: false), после чего
/// брокер переносит сообщение в очередь ошибок fssp.imports.errors.
/// </summary>
public sealed class RabbitConsumerService(
    IServiceScopeFactory scopeFactory,
    IHostEnvironment environment,
    IOptions<RabbitMqOptions> rabbitOptions,
    IOptions<TransportFileOptions> transportOptions,
    ILogger<RabbitConsumerService> logger) : BackgroundService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly RabbitMqOptions _options = rabbitOptions.Value;
    private readonly TransportFileOptions _transport = transportOptions.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var factory = new ConnectionFactory
        {
            HostName = _options.HostName,
            Port = _options.Port,
            UserName = _options.UserName,
            Password = _options.Password,
        };

        await using var connection = await factory.CreateConnectionAsync(stoppingToken);
        await using var channel = await connection.CreateChannelAsync(cancellationToken: stoppingToken);
        await RabbitTopology.DeclareAsync(channel, _options, stoppingToken);
        await channel.BasicQosAsync(prefetchSize: 0, prefetchCount: 1, global: false, stoppingToken);

        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += (_, eventArgs) => HandleMessageAsync(channel, eventArgs);

        await channel.BasicConsumeAsync(_options.Queue, autoAck: false, consumer, stoppingToken);
        logger.LogInformation(
            "Потребитель запущен: очередь {Queue}, auto-ack отключён, очередь ошибок {ErrorQueue}.",
            _options.Queue, _options.ErrorQueue);

        await Task.Delay(Timeout.Infinite, stoppingToken);
    }

    private async Task HandleMessageAsync(IChannel channel, BasicDeliverEventArgs eventArgs)
    {
        ImportMessage? message = null;
        try
        {
            message = JsonSerializer.Deserialize<ImportMessage>(eventArgs.Body.Span, JsonOptions)
                ?? throw new InvalidOperationException("Не удалось разобрать JSON-сообщение импорта.");

            // DbContext scoped, поэтому доступ к БД — через отдельный scope на сообщение.
            using var scope = scopeFactory.CreateScope();
            var pipeline = scope.ServiceProvider.GetRequiredService<IEtlPipeline>();

            EtlResult result;
            await using (var stream = new FileStream(
                             message.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                result = await pipeline.ProcessAsync(stream, message.FileName, CancellationToken.None);
            }

            if (!result.IsDuplicate && result.Status == "Failed")
            {
                logger.LogError(
                    "Файл {File}: пакет {BatchId} завершился статусом Failed, файл в failed, сообщение — в {ErrorQueue}.",
                    message.FileName, result.BatchId, _options.ErrorQueue);
                TryMove(message.FilePath, Resolve(_transport.FailedDirectory));
                await NackSilentlyAsync(channel, eventArgs.DeliveryTag);
                return;
            }

            if (result.IsDuplicate)
                logger.LogInformation(
                    "Файл {File}: дубликат по SHA-256 (пакет {BatchId}, статус {Status}), производства не создаются.",
                    message.FileName, result.BatchId, result.Status);
            else
                logger.LogInformation(
                    "Файл {File}: пакет {BatchId}, статус {Status}, строк {Total}, загружено {Loaded}, отклонено {Errors}.",
                    message.FileName, result.BatchId, result.Status,
                    result.TotalRows, result.LoadedRows, result.ErrorRows);

            TryMove(message.FilePath, Resolve(_transport.ProcessedDirectory));
            await AckSilentlyAsync(channel, eventArgs.DeliveryTag);
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "Сообщение не обработано из-за ошибки, файл в failed, сообщение — в {ErrorQueue}.",
                _options.ErrorQueue);
            if (message is not null)
                TryMove(message.FilePath, Resolve(_transport.FailedDirectory));
            await NackSilentlyAsync(channel, eventArgs.DeliveryTag);
        }
    }

    private string Resolve(string path) => TransportPaths.Resolve(environment, path);

    private void TryMove(string path, string directory)
    {
        try
        {
            if (File.Exists(path))
                TransportPaths.MoveToUnique(path, directory);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Не удалось переместить файл {File} в каталог {Directory}.", path, directory);
        }
    }

    // Подтверждения отправляются без токена отмены: при остановке приложения
    // ack/nack всё равно должны дойти до брокера.
    private async Task AckSilentlyAsync(IChannel channel, ulong deliveryTag)
    {
        try
        {
            await channel.BasicAckAsync(deliveryTag, multiple: false);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Не удалось подтвердить сообщение {DeliveryTag}.", deliveryTag);
        }
    }

    private async Task NackSilentlyAsync(IChannel channel, ulong deliveryTag)
    {
        try
        {
            await channel.BasicNackAsync(deliveryTag, multiple: false, requeue: false);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Не удалось отклонить сообщение {DeliveryTag}.", deliveryTag);
        }
    }
}
