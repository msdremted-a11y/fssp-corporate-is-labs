using System.Text;
using System.Text.Encodings.Web;
using System.Text.Unicode;
using Fssp.Labs.Data;
using Fssp.Labs.Etl;
using Microsoft.EntityFrameworkCore;

namespace Fssp.Labs.Api;

public static class ImportEndpoints
{
    public static void MapImportEndpoints(this WebApplication app)
    {
        app.MapPost("/api/imports", async (HttpRequest request, IEtlPipeline pipeline, CancellationToken ct) =>
        {
            if (!request.ContentType?.StartsWith("text/csv", StringComparison.OrdinalIgnoreCase) ?? true)
                return Results.BadRequest(new { error = "Ожидается Content-Type: text/csv." });

            var fileName = request.Headers["X-File-Name"].FirstOrDefault();
            var result = await pipeline.ProcessAsync(request.Body, fileName, ct);

            return Results.Ok(new
            {
                batchId = result.BatchId,
                status = result.Status,
                totalRows = result.TotalRows,
                loadedRows = result.LoadedRows,
                errorRows = result.ErrorRows,
                isDuplicate = result.IsDuplicate,
                errors = result.Errors.Select(e => new { e.RowNumber, e.FieldName, e.Message }),
            });
        });

        app.MapGet("/api/imports/{id:guid}", async (Guid id, FsspDbContext db, CancellationToken ct) =>
        {
            var batch = await db.ImportBatches.AsNoTracking()
                .FirstOrDefaultAsync(b => b.Id == id, ct);
            if (batch is null)
                return Results.NotFound(new { error = $"Пакет {id} не найден." });

            var errors = await db.ImportRowErrors.AsNoTracking()
                .Where(e => e.BatchId == id)
                .OrderBy(e => e.RowNumber)
                .ToListAsync(ct);
            var proceedings = await LoadProceedingsAsync(db, batch.LoadedProceedingIds, ct);

            return Results.Ok(new
            {
                batchId = batch.Id,
                fileName = batch.FileName,
                fileHash = batch.FileHash,
                startedAt = batch.StartedAt,
                finishedAt = batch.FinishedAt,
                status = batch.Status,
                totalRows = batch.TotalRows,
                loadedRows = batch.LoadedRows,
                errorRows = batch.ErrorRows,
                errors = errors.Select(e => new { e.RowNumber, e.FieldName, e.ErrorMessage }),
                proceedings,
            });
        });

        app.MapGet("/imports/{id:guid}", async (Guid id, FsspDbContext db, CancellationToken ct) =>
        {
            var batch = await db.ImportBatches.AsNoTracking()
                .FirstOrDefaultAsync(b => b.Id == id, ct);
            if (batch is null)
                return Results.NotFound("Пакет не найден.");

            var errors = await db.ImportRowErrors.AsNoTracking()
                .Where(e => e.BatchId == id)
                .OrderBy(e => e.RowNumber)
                .ToListAsync(ct);
            var proceedings = await LoadProceedingsAsync(db, batch.LoadedProceedingIds, ct);

            return Results.Content(RenderHtml(batch, errors, proceedings), "text/html", Encoding.UTF8);
        });
    }

    private sealed record ProceedingView(
        int Id, string CaseNumber, string InitiationDate, string? CompletionDate,
        string Subject, string Status, string Employee, string DebtorInn, string ClaimantInn);

    private static async Task<List<ProceedingView>> LoadProceedingsAsync(
        FsspDbContext db, List<int> ids, CancellationToken ct)
    {
        if (ids.Count == 0)
            return [];

        var rows = await (
            from p in db.Proceedings.AsNoTracking()
            where ids.Contains(p.Id)
            join d in db.Documents on p.DocumentId equals d.Id
            join e in db.Employees on p.EmployeeId equals e.Id
            join debtor in db.Participants on p.DebtorId equals debtor.Id
            join claimant in db.Participants on p.ClaimantId equals claimant.Id
            select new ProceedingView(
                p.Id,
                d.CaseNumber,
                p.InitiationDate.ToString("dd.MM.yyyy"),
                p.CompletionDate.HasValue ? p.CompletionDate.Value.ToString("dd.MM.yyyy") : null,
                p.Subject,
                p.Status,
                e.LastName + " " + e.FirstName + " (" + e.PersonnelNumber + ")",
                debtor.Inn,
                claimant.Inn))
            .ToListAsync(ct);
        return rows.OrderBy(r => r.Id).ToList();
    }

    private static string RenderHtml(
        ImportBatch batch, List<ImportRowError> errors, List<ProceedingView> proceedings)
    {
        var enc = HtmlEncoder.Create(UnicodeRanges.BasicLatin, UnicodeRanges.Cyrillic);
        string E(string? value) => enc.Encode(value ?? "");

        var sb = new StringBuilder();
        sb.Append("""
            <!DOCTYPE html>
            <html lang="ru">
            <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <title>Пакет импорта</title>
            <style>
            body { font-family: sans-serif; margin: 2rem; }
            table { border-collapse: collapse; margin-block: 1rem; }
            th, td { border: 1px solid #999; padding: 0.3rem 0.6rem; text-align: left; }
            th { background: #eee; }
            caption { font-weight: bold; text-align: left; margin-bottom: 0.3rem; }
            </style>
            </head>
            <body>
            """);
        sb.Append("<h1>Результат импорта</h1>");
        sb.Append("<table><caption>Сводка пакета</caption><tbody>");
        sb.Append($"<tr><th>Файл</th><td>{E(batch.FileName)}</td></tr>");
        sb.Append($"<tr><th>SHA-256</th><td>{E(batch.FileHash)}</td></tr>");
        sb.Append($"<tr><th>Начало</th><td>{batch.StartedAt:dd.MM.yyyy HH:mm:ss}</td></tr>");
        sb.Append($"<tr><th>Окончание</th><td>{(batch.FinishedAt.HasValue ? batch.FinishedAt.Value.ToString("dd.MM.yyyy HH:mm:ss") : "—")}</td></tr>");
        sb.Append($"<tr><th>Статус</th><td>{E(batch.Status)}</td></tr>");
        sb.Append($"<tr><th>Всего строк</th><td>{batch.TotalRows}</td></tr>");
        sb.Append($"<tr><th>Загружено</th><td>{batch.LoadedRows}</td></tr>");
        sb.Append($"<tr><th>Отклонено</th><td>{batch.ErrorRows}</td></tr>");
        sb.Append("</tbody></table>");

        sb.Append("""
            <table><caption>Загруженные исполнительные производства</caption>
            <thead><tr><th>ID</th><th>Номер дела</th><th>Дата возбуждения</th><th>Дата окончания</th><th>Предмет исполнения</th><th>Статус</th><th>Сотрудник</th><th>ИНН должника</th><th>ИНН взыскателя</th></tr></thead>
            <tbody>
            """);
        foreach (var p in proceedings)
        {
            sb.Append("<tr>");
            sb.Append($"<td>{p.Id}</td><td>{E(p.CaseNumber)}</td><td>{p.InitiationDate}</td>");
            sb.Append($"<td>{E(p.CompletionDate ?? "—")}</td><td>{E(p.Subject)}</td><td>{E(p.Status)}</td>");
            sb.Append($"<td>{E(p.Employee)}</td><td>{E(p.DebtorInn)}</td><td>{E(p.ClaimantInn)}</td>");
            sb.Append("</tr>");
        }
        sb.Append("</tbody></table>");

        sb.Append("""
            <table><caption>Отклонённые строки</caption>
            <thead><tr><th>Строка</th><th>Поле</th><th>Причина</th></tr></thead>
            <tbody>
            """);
        foreach (var e in errors)
            sb.Append($"<tr><td>{e.RowNumber}</td><td>{E(e.FieldName)}</td><td>{E(e.ErrorMessage)}</td></tr>");
        sb.Append("</tbody></table></body></html>");

        return sb.ToString();
    }
}
