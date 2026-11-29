using System.Security.Cryptography;
using Fssp.Labs.Messaging;
using Microsoft.Extensions.Options;

namespace Fssp.Labs.Services;

/// <summary>
/// Фоновая служба лабораторной №3: с настраиваемым интервалом перечисляет
/// CSV-файлы верхнего уровня каталога incoming и вместо прямого вызова
/// ETL-пайплайна публикует в RabbitMQ (обмен fssp.imports, ключ csv)
/// persistent JSON-сообщение ImportMessage, после чего перемещает файл из
/// incoming в queued. Обработку файла выполняет RabbitConsumerService.
/// Если публикация не удалась (брокер недоступен), файл остаётся в incoming
/// и будет отправлен повторно одним из следующих циклов; повторная загрузка
/// того же содержимого отсекается ETL-пайплайном по SHA-256.
/// </summary>
public sealed class FileWatcherService(
    IHostEnvironment environment,
    IOptions<TransportFileOptions> options,
    IRabbitPublisher publisher,
    ILogger<FileWatcherService> logger) : BackgroundService
{
    private readonly TransportFileOptions _options = options.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var incoming = Resolve(_options.IncomingDirectory);
        var queued = Resolve(_options.QueuedDirectory);
        Directory.CreateDirectory(incoming);
        Directory.CreateDirectory(queued);
        Directory.CreateDirectory(Resolve(_options.ProcessedDirectory));
        Directory.CreateDirectory(Resolve(_options.FailedDirectory));

        var interval = TimeSpan.FromSeconds(Math.Max(1, _options.PollIntervalSeconds));
        logger.LogInformation(
            "Наблюдение за транспортными файлами запущено: {Incoming}, интервал опроса {Seconds} с. " +
            "Файлы публикуются в RabbitMQ и перемещаются в {Queued}.",
            incoming, (int)interval.TotalSeconds, queued);

        using var timer = new PeriodicTimer(interval);
        do
        {
            await ProcessIncomingAsync(incoming, queued, stoppingToken);
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private string Resolve(string path) => TransportPaths.Resolve(environment, path);

    private async Task ProcessIncomingAsync(
        string incoming, string queued, CancellationToken cancellationToken)
    {
        logger.LogDebug("Проверка каталога {Incoming} началась.", incoming);

        string[] files;
        try
        {
            files = Directory.GetFiles(incoming, "*.csv", SearchOption.TopDirectoryOnly);
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "Ошибка доступа к каталогу {Incoming}: проверка пропущена до следующего цикла.", incoming);
            return;
        }

        var published = 0;
        foreach (var path in files)
        {
            try
            {
                if (await PublishFileAsync(path, queued, cancellationToken))
                    published++;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogError(ex,
                    "Файл {File} не опубликован из-за ошибки, повтор в следующем цикле.", path);
            }
        }

        if (files.Length == 0)
            logger.LogDebug(
                "Проверка каталога {Incoming} завершена: новых файлов не найдено.", incoming);
        else
            logger.LogInformation(
                "Проверка каталога {Incoming} завершена: найдено файлов {Found}, опубликовано {Published}.",
                incoming, files.Length, published);
    }

    private async Task<bool> PublishFileAsync(string path, string queued, CancellationToken cancellationToken)
    {
        byte[] bytes;
        await using (var stream = TryOpenExclusive(path))
        {
            if (stream is null)
            {
                logger.LogDebug(
                    "Файл {File} занят другим процессом (возможно, ещё копируется) — повтор в следующем цикле.",
                    path);
                return false;
            }

            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer, cancellationToken);
            bytes = buffer.ToArray();
        }

        var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var fileName = Path.GetFileName(path);
        var target = TransportPaths.UniqueTarget(queued, fileName);

        var message = new ImportMessage
        {
            FileName = fileName,
            DetectedAt = DateTimeOffset.Now,
            FilePath = target,
            FileHash = hash,
        };

        await publisher.PublishAsync(message, cancellationToken);
        File.Move(path, target);
        logger.LogInformation("Файл {File} перемещён в очередь обработки: {Target}.", path, target);
        return true;
    }

    private static FileStream? TryOpenExclusive(string path)
    {
        try
        {
            // FileShare.None: файл, который ещё копируется, открыть не удастся —
            // он будет подобран одним из следующих циклов опроса.
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }
}
