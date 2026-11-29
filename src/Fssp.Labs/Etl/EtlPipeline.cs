using System.Security.Cryptography;
using Fssp.Labs.Data;
using Microsoft.EntityFrameworkCore;

namespace Fssp.Labs.Etl;

public sealed record EtlResult(
    Guid BatchId,
    string Status,
    int TotalRows,
    int LoadedRows,
    int ErrorRows,
    bool IsDuplicate,
    IReadOnlyList<RowError> Errors);

public interface IEtlPipeline
{
    Task<EtlResult> ProcessAsync(Stream csvStream, string? fileName, CancellationToken cancellationToken);
}

public sealed class EtlPipeline(FsspDbContext db, ILogger<EtlPipeline> logger) : IEtlPipeline
{
    public async Task<EtlResult> ProcessAsync(Stream csvStream, string? fileName, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        await csvStream.CopyToAsync(buffer, cancellationToken);
        var bytes = buffer.ToArray();
        var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

        var existing = await db.ImportBatches
            .FirstOrDefaultAsync(b => b.FileHash == hash, cancellationToken);
        if (existing is not null && existing.Status is "Completed" or "CompletedWithErrors")
        {
            logger.LogInformation(
                "Файл {FileName} уже обработан (пакет {BatchId}, статус {Status}): " +
                "дубликат по SHA-256, повторная загрузка пропущена.",
                existing.FileName, existing.Id, existing.Status);
            return new EtlResult(existing.Id, existing.Status, existing.TotalRows,
                existing.LoadedRows, existing.ErrorRows, IsDuplicate: true, []);
        }

        ImportBatch batch;
        if (existing is not null)
        {
            // Повторная попытка для пакета в статусе Failed/Processing:
            // переиспользуем строку (уникальный индекс по хешу сохраняется),
            // очищаем прошлые ошибки и счётчики.
            db.ImportRowErrors.RemoveRange(
                await db.ImportRowErrors.Where(e => e.BatchId == existing.Id).ToListAsync(cancellationToken));
            existing.FileName = string.IsNullOrWhiteSpace(fileName) ? existing.FileName : fileName;
            existing.StartedAt = DateTimeOffset.Now;
            existing.FinishedAt = null;
            existing.Status = "Processing";
            existing.TotalRows = 0;
            existing.LoadedRows = 0;
            existing.ErrorRows = 0;
            existing.LoadedProceedingIds = [];
            batch = existing;
        }
        else
        {
            batch = new ImportBatch
            {
                Id = Guid.NewGuid(),
                FileName = string.IsNullOrWhiteSpace(fileName) ? "import.csv" : fileName,
                FileHash = hash,
                StartedAt = DateTimeOffset.Now,
                Status = "Processing",
            };
            db.ImportBatches.Add(batch);
        }
        await db.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "Начата обработка: пакет {BatchId}, файл {FileName}, размер {Bytes} байт.",
            batch.Id, batch.FileName, bytes.Length);
        try
        {
            return await ProcessBatchAsync(batch, bytes, cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "Пакет {BatchId} ({FileName}): необработанная ошибка обработки, пакет помечается статусом Failed.",
                batch.Id, batch.FileName);
            await TryMarkFailedAsync(batch.Id);
            throw;
        }
    }

    private async Task<EtlResult> ProcessBatchAsync(
        ImportBatch batch, byte[] bytes, CancellationToken cancellationToken)
    {
        var read = await CsvProceedingReader.ReadAsync(new MemoryStream(bytes), cancellationToken);
        if (read.FatalError is not null)
        {
            logger.LogError(
                "Пакет {BatchId} ({FileName}): критическая ошибка чтения CSV — {FatalError}.",
                batch.Id, batch.FileName, read.FatalError);
            batch.Status = "Failed";
            batch.FinishedAt = DateTimeOffset.Now;
            batch.ErrorRows = 1;
            db.ImportRowErrors.Add(new ImportRowError
            {
                BatchId = batch.Id, RowNumber = 0, FieldName = null, ErrorMessage = read.FatalError,
            });
            await db.SaveChangesAsync(cancellationToken);
            logger.LogInformation(
                "Обработка завершена: пакет {BatchId}, файл {FileName}, статус {Status}, " +
                "длительность {DurationMs} мс, строк {TotalRows}, загружено {LoadedRows}, отклонено {ErrorRows}.",
                batch.Id, batch.FileName, batch.Status,
                (long)(batch.FinishedAt.Value - batch.StartedAt).TotalMilliseconds, 0, 0, 1);
            return new EtlResult(batch.Id, batch.Status, 0, 0, 1, false,
                [new RowError(0, null, read.FatalError)]);
        }

        var validation = ProceedingValidator.Validate(read.Records);
        var errors = validation.Errors.ToList();
        var proceedings = new List<EnforcementProceeding>();
        if (validation.Valid.Count > 0)
        {
            var transform = await ProceedingTransformer.TransformAsync(db, validation.Valid, cancellationToken);
            errors.AddRange(transform.Errors);
            proceedings.AddRange(transform.Proceedings);
        }

        foreach (var error in errors)
        {
            logger.LogWarning(
                "Пакет {BatchId} ({FileName}): строка {RowNumber}, поле {FieldName}: {ErrorMessage}.",
                batch.Id, batch.FileName, error.RowNumber, error.FieldName ?? "—", error.Message);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        db.Proceedings.AddRange(proceedings);
        db.ImportRowErrors.AddRange(errors.Select(e => new ImportRowError
        {
            BatchId = batch.Id,
            RowNumber = e.RowNumber,
            FieldName = e.FieldName,
            ErrorMessage = e.Message,
        }));

        batch.TotalRows = read.Records.Count;
        batch.LoadedRows = proceedings.Count;
        batch.ErrorRows = errors.Count;
        batch.FinishedAt = DateTimeOffset.Now;
        batch.Status = errors.Count > 0 ? "CompletedWithErrors" : "Completed";

        await db.SaveChangesAsync(cancellationToken);
        batch.LoadedProceedingIds = proceedings.Select(p => p.Id).ToList();
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        var duration = batch.FinishedAt!.Value - batch.StartedAt;
        logger.LogInformation(
            "Обработка завершена: пакет {BatchId}, файл {FileName}, статус {Status}, " +
            "длительность {DurationMs} мс, строк {TotalRows}, загружено {LoadedRows}, отклонено {ErrorRows}.",
            batch.Id, batch.FileName, batch.Status, (long)duration.TotalMilliseconds,
            batch.TotalRows, batch.LoadedRows, batch.ErrorRows);

        return new EtlResult(batch.Id, batch.Status, batch.TotalRows,
            batch.LoadedRows, batch.ErrorRows, false, errors);
    }

    private async Task TryMarkFailedAsync(Guid batchId)
    {
        try
        {
            db.ChangeTracker.Clear();
            var failed = await db.ImportBatches.FirstAsync(b => b.Id == batchId, CancellationToken.None);
            failed.Status = "Failed";
            failed.FinishedAt = DateTimeOffset.Now;
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch
        {
            // Компенсация best-effort: исходное исключение важнее.
        }
    }
}
