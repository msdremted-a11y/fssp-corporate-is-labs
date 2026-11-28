using Fssp.Labs.Etl;
using Microsoft.Extensions.Options;

namespace Fssp.Labs.Services;

/// <summary>
/// Фоновая служба лабораторной №2: с настраиваемым интервалом перечисляет
/// CSV-файлы верхнего уровня каталога incoming и передаёт новые из них в
/// ETL-пайплайн. Относительные пути каталогов разрешаются от корня репозитория
/// (двумя уровнями выше ContentRootPath = src/Fssp.Labs). Новизна определяется
/// по SHA-256 содержимого (проверка по ImportBatches.FileHash выполняется
/// внутри EtlPipeline): одинаковое содержимое под разными именами — тот же
/// файл, разное содержимое под одним именем — новый файл. Каталог queued
/// зарезервирован под RabbitMQ (лаб. №3).
/// </summary>
public sealed class FileWatcherService(
    IServiceScopeFactory scopeFactory,
    IHostEnvironment environment,
    IOptions<TransportFileOptions> options,
    ILogger<FileWatcherService> logger) : BackgroundService
{
    private readonly TransportFileOptions _options = options.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var incoming = ResolvePath(_options.IncomingDirectory);
        var processed = ResolvePath(_options.ProcessedDirectory);
        var failed = ResolvePath(_options.FailedDirectory);
        Directory.CreateDirectory(incoming);
        Directory.CreateDirectory(ResolvePath(_options.QueuedDirectory));
        Directory.CreateDirectory(processed);
        Directory.CreateDirectory(failed);

        var interval = TimeSpan.FromSeconds(Math.Max(1, _options.PollIntervalSeconds));
        logger.LogInformation(
            "Наблюдение за транспортными файлами запущено: {Incoming}, интервал опроса {Seconds} с.",
            incoming, (int)interval.TotalSeconds);

        using var timer = new PeriodicTimer(interval);
        do
        {
            await ProcessIncomingAsync(incoming, processed, failed, stoppingToken);
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private string ResolvePath(string path)
    {
        if (Path.IsPathRooted(path))
            return Path.GetFullPath(path);

        // Относительные пути (data/...) разрешаются от корня репозитория —
        // двумя уровнями выше ContentRootPath (src/Fssp.Labs).
        var repoRoot = Path.GetFullPath(Path.Combine(environment.ContentRootPath, "..", ".."));
        return Path.GetFullPath(Path.Combine(repoRoot, path));
    }

    private async Task ProcessIncomingAsync(
        string incoming, string processed, string failed, CancellationToken cancellationToken)
    {
        foreach (var path in Directory.EnumerateFiles(incoming, "*.csv", SearchOption.TopDirectoryOnly))
        {
            try
            {
                await ProcessFileAsync(path, processed, failed, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Файл {File} не обработан из-за ошибки, перемещаю в failed.", path);
                TryMove(path, failed);
            }
        }
    }

    private async Task ProcessFileAsync(
        string path, string processed, string failed, CancellationToken cancellationToken)
    {
        EtlResult result;
        await using (var stream = TryOpenExclusive(path))
        {
            if (stream is null)
            {
                logger.LogDebug(
                    "Файл {File} занят другим процессом (возможно, ещё копируется) — повтор в следующем цикле.",
                    path);
                return;
            }

            // DbContext scoped, поэтому доступ к БД — через отдельный scope на файл.
            using var scope = scopeFactory.CreateScope();
            var pipeline = scope.ServiceProvider.GetRequiredService<IEtlPipeline>();
            result = await pipeline.ProcessAsync(stream, Path.GetFileName(path), cancellationToken);
        }

        if (result.IsDuplicate)
            logger.LogInformation(
                "Файл {File}: дубликат по SHA-256 (пакет {BatchId}, статус {Status}), производства не создаются.",
                path, result.BatchId, result.Status);
        else
            logger.LogInformation(
                "Файл {File}: пакет {BatchId}, статус {Status}, строк {Total}, загружено {Loaded}, отклонено {Errors}.",
                path, result.BatchId, result.Status, result.TotalRows, result.LoadedRows, result.ErrorRows);

        MoveToUnique(path, result.Status == "Failed" ? failed : processed);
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

    private void TryMove(string path, string directory)
    {
        try
        {
            MoveToUnique(path, directory);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Не удалось переместить файл {File} в каталог {Directory}.", path, directory);
        }
    }

    private static void MoveToUnique(string path, string directory)
    {
        var name = Path.GetFileName(path);
        var target = Path.Combine(directory, name);
        if (File.Exists(target))
        {
            var stamped = string.Concat(
                Path.GetFileNameWithoutExtension(name),
                "-", DateTime.Now.ToString("yyyyMMddHHmmss"),
                Path.GetExtension(name));
            target = Path.Combine(directory, stamped);
        }
        File.Move(path, target);
    }
}
