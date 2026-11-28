using Fssp.Labs.Data;
using Microsoft.EntityFrameworkCore;

namespace Fssp.Labs.Etl;

public sealed record TransformResult(
    IReadOnlyList<EnforcementProceeding> Proceedings,
    IReadOnlyList<RowError> Errors);

public static class ProceedingTransformer
{
    public static async Task<TransformResult> TransformAsync(
        FsspDbContext db,
        IReadOnlyList<ValidatedProceeding> rows,
        CancellationToken cancellationToken)
    {
        var caseNumbers = rows.Select(r => r.CaseNumber).Distinct().ToList();
        var personnelNumbers = rows.Select(r => r.PersonnelNumber).Distinct().ToList();
        var inns = rows.SelectMany(r => new[] { r.DebtorInn, r.ClaimantInn }).Distinct().ToList();

        var documents = await db.Documents.AsNoTracking()
            .Where(d => caseNumbers.Contains(d.CaseNumber))
            .ToListAsync(cancellationToken);
        var employees = await db.Employees.AsNoTracking()
            .Where(e => personnelNumbers.Contains(e.PersonnelNumber))
            .ToListAsync(cancellationToken);
        var participants = await db.Participants.AsNoTracking()
            .Where(p => inns.Contains(p.Inn))
            .ToListAsync(cancellationToken);

        var proceedings = new List<EnforcementProceeding>();
        var errors = new List<RowError>();

        foreach (var r in rows)
        {
            var document = FindSingle(
                documents.Where(d => d.CaseNumber == r.CaseNumber).ToList(),
                errors, r.RowNumber, "Номер дела",
                $"Исполнительный документ с номером дела «{r.CaseNumber}»");
            var employee = FindSingle(
                employees.Where(e => e.PersonnelNumber == r.PersonnelNumber).ToList(),
                errors, r.RowNumber, "Табельный номер",
                $"Сотрудник с табельным номером «{r.PersonnelNumber}»");
            var debtor = FindSingle(
                participants.Where(p => p.Inn == r.DebtorInn).ToList(),
                errors, r.RowNumber, "ИНН должника",
                $"Фигурант дела с ИНН «{r.DebtorInn}»");
            var claimant = FindSingle(
                participants.Where(p => p.Inn == r.ClaimantInn).ToList(),
                errors, r.RowNumber, "ИНН взыскателя",
                $"Фигурант дела с ИНН «{r.ClaimantInn}»");

            if (document is null || employee is null || debtor is null || claimant is null)
                continue;

            proceedings.Add(new EnforcementProceeding
            {
                InitiationDate = r.InitiationDate,
                CompletionDate = r.CompletionDate,
                Subject = r.Subject,
                CompletionReason = r.CompletionReason,
                Status = r.Status,
                DocumentId = document.Id,
                EmployeeId = employee.Id,
                DebtorId = debtor.Id,
                ClaimantId = claimant.Id,
            });
        }

        return new TransformResult(proceedings, errors);
    }

    private static T? FindSingle<T>(
        List<T> matches, List<RowError> errors, int rowNumber, string fieldName, string description)
        where T : class
    {
        switch (matches.Count)
        {
            case 1:
                return matches[0];
            case 0:
                errors.Add(new RowError(rowNumber, fieldName, $"{description} не найден в справочнике."));
                return null;
            default:
                errors.Add(new RowError(rowNumber, fieldName,
                    $"{description} неоднозначен: найдено {matches.Count} записей справочника."));
                return null;
        }
    }
}
