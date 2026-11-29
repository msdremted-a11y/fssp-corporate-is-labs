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
///
/// Недоступность брокера не останавливает хост: подключение, объявление
/// топологии и цикл потребления выполняются в цикле переподключения
/// с паузой 5 с между попытками (RabbitMQ.Client 7.x не имеет встроенного
/// автоматического восстановления соединения).
/// </summary>
public sealed class RabbitConsumerService(
    IServiceScopeFactory scopeFactory,
    IHostEnvironment environment,
    IOptions<RabbitMqOptions> rabbitOptions,
    IOptions<TransportFileOptions> transportOptions,
    ILogger<RabbitConsumerService> logger) : BackgroundService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly TimeSpan ReconnectDelay = TimeSpan.FromSeconds(5);

    private readonly RabbitMqOptions _options = rabbitOptions.Value;
    private readonly TransportFileOptions _transport = transportOptions.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var attempt = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ConsumeAsync(stoppingToken);
                attempt = 0;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                attempt++;
                logger.LogWarning(ex,
                    "Потребитель RabbitMQ отключён (попытка {Attempt}): брокер {Host}:{Port} недоступен " +
                    "или соединение разорвано. Повтор через {Seconds} с, хост продолжает работу.",
                    attempt, _options.HostName, _options.Port, (int)ReconnectDelay.TotalSeconds);
                try
                {
                    await Task.Delay(ReconnectDelay, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
            }
        }
    }

    private async Task ConsumeAsync(CancellationToken stoppingToken)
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

        // В RabbitMQ.Client 7.x нет автоматического восстановления: разрыв
        // соединения или канала отслеживаем сами и уходим на переподключение.
        var disconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        connection.ConnectionShutdownAsync += (_, _) =>
        {
            disconnected.TrySetResult();
            return Task.CompletedTask;
        };
        channel.ChannelShutdownAsync += (_, _) =>
        {
            disconnected.TrySetResult();
            return Task.CompletedTask;
        };

        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += (_, eventArgs) => HandleMessageAsync(channel, eventArgs);

        await channel.BasicConsumeAsync(_options.Queue, autoAck: false, consumer, stoppingToken);
        logger.LogInformation(
            "Потребитель запущен: очередь {Queue}, auto-ack отключён, очередь ошибок {ErrorQueue}.",
            _options.Queue, _options.ErrorQueue);

        var stopRequested = Task.Delay(Timeout.Infinite, stoppingToken);
        var finished = await Task.WhenAny(disconnected.Task, stopRequested);
        if (finished == stopRequested)
            return; // Штатная остановка хоста.

        throw new IOException("Соединение или канал RabbitMQ закрыты брокером.");
    }

    private async Task HandleMessageAsync(IChannel channel, BasicDeliverEventArgs eventArgs)
    {
        ImportMessage? message = null;
        try
        {
            message = JsonSerializer.Deserialize<ImportMessage>(eventArgs.Body.Span, JsonOptions)
                ?? throw new InvalidOperationException("Не удалось разобрать JSON-сообщение импорта.");

            logger.LogDebug(
                "Получено сообщение (тег доставки {DeliveryTag}): файл {FileName}, SHA-256 {FileHash}.",
                eventArgs.DeliveryTag, message.FileName, message.FileHash);

            // DbContext scoped, поэтому доступ к БД — через отдельный scope на сообщение.
            using var scope = scopeFactory.CreateScope();
            var pipeline = scope.ServiceProvider.GetRequiredService<IEtlPipeline>();

            EtlResult result;
            await using (var stream = await OpenWithRetryAsync(message.FilePath))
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

    // Издатель сначала публикует сообщение и только потом перемещает файл из
    // incoming в queued: в узком окне между этими действиями файла по адресу
    // message.FilePath может ещё не быть. Короткий повтор закрывает эту гонку.
    private async Task<FileStream> OpenWithRetryAsync(string path)
    {
        const int maxAttempts = 3;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            }
            catch (IOException) when (attempt < maxAttempts)
            {
                logger.LogWarning(
                    "Файл {File} пока недоступен (попытка {Attempt}/{Max}), повтор через 400 мс.",
                    path, attempt, maxAttempts);
                await Task.Delay(400);
            }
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
            logger.LogDebug("Сообщение {DeliveryTag} подтверждено (ack).", deliveryTag);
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
            logger.LogDebug(
                "Сообщение {DeliveryTag} отклонено (nack, requeue: false) — брокер перенесёт его в очередь ошибок.",
                deliveryTag);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Не удалось отклонить сообщение {DeliveryTag}.", deliveryTag);
        }
    }
}
