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

public sealed class EtlPipeline(FsspDbContext db) : IEtlPipeline
{
    public async Task<EtlResult> ProcessAsync(Stream csvStream, string? fileName, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        await csvStream.CopyToAsync(buffer, cancellationToken);
        var bytes = buffer.ToArray();
        var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

        var existing = await db.ImportBatches.AsNoTracking()
            .FirstOrDefaultAsync(b => b.FileHash == hash, cancellationToken);
        if (existing is not null)
            return new EtlResult(existing.Id, existing.Status, existing.TotalRows,
                existing.LoadedRows, existing.ErrorRows, IsDuplicate: true, []);

        var batch = new ImportBatch
        {
            Id = Guid.NewGuid(),
            FileName = string.IsNullOrWhiteSpace(fileName) ? "import.csv" : fileName,
            FileHash = hash,
            StartedAt = DateTimeOffset.Now,
            Status = "Processing",
        };
        db.ImportBatches.Add(batch);
        await db.SaveChangesAsync(cancellationToken);

        var read = await CsvProceedingReader.ReadAsync(new MemoryStream(bytes), cancellationToken);
        if (read.FatalError is not null)
        {
            batch.Status = "Failed";
            batch.FinishedAt = DateTimeOffset.Now;
            db.ImportRowErrors.Add(new ImportRowError
            {
                BatchId = batch.Id, RowNumber = 0, FieldName = null, ErrorMessage = read.FatalError,
            });
            await db.SaveChangesAsync(cancellationToken);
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

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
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
        }
        catch (Exception ex)
        {
            await transaction.RollbackAsync(cancellationToken);
            db.ChangeTracker.Clear();
            var failed = await db.ImportBatches.FirstAsync(b => b.Id == batch.Id, cancellationToken);
            failed.Status = "Failed";
            failed.FinishedAt = DateTimeOffset.Now;
            failed.TotalRows = read.Records.Count;
            await db.SaveChangesAsync(cancellationToken);
            return new EtlResult(batch.Id, "Failed", read.Records.Count, 0, 1, false,
                [new RowError(0, null, $"Внутренняя ошибка загрузки: {ex.Message}")]);
        }

        return new EtlResult(batch.Id, batch.Status, batch.TotalRows,
            batch.LoadedRows, batch.ErrorRows, false, errors);
    }
}
