using System.Globalization;

namespace Fssp.Labs.Etl;

public sealed record RowError(int RowNumber, string? FieldName, string Message);

public sealed record ValidatedProceeding(
    int RowNumber,
    string CaseNumber,
    DateOnly InitiationDate,
    DateOnly? CompletionDate,
    string Subject,
    string Status,
    string PersonnelNumber,
    string DebtorInn,
    string ClaimantInn,
    string? CompletionReason);

public sealed record ValidationResult(
    IReadOnlyList<ValidatedProceeding> Valid,
    IReadOnlyList<RowError> Errors);

public static class ProceedingValidator
{
    public static readonly string[] AllowedStatuses = ["Активно", "Приостановлено", "Окончено"];

    private static readonly Dictionary<string, string> StatusNormalization = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Активно"] = "Активно",
        ["Приостановлено"] = "Приостановлено",
        ["Окончено"] = "Окончено",
        ["в работе"] = "Активно",
        ["завершено"] = "Окончено",
    };

    private const string DateFormat = "dd.MM.yyyy";

    public static ValidationResult Validate(IReadOnlyList<CsvProceedingRecord> records)
    {
        var valid = new List<ValidatedProceeding>();
        var errors = new List<RowError>();
        var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var r in records)
        {
            var rowErrors = new List<RowError>();
            var caseNumber = r.CaseNumber?.Trim();
            var subject = r.Subject?.Trim();
            var status = r.Status?.Trim();
            var personnelNumber = r.PersonnelNumber?.Trim();
            var debtorInn = r.DebtorInn?.Trim();
            var claimantInn = r.ClaimantInn?.Trim();
            var completionReason = string.IsNullOrWhiteSpace(r.CompletionReason) ? null : r.CompletionReason.Trim();

            if (string.IsNullOrWhiteSpace(caseNumber))
                rowErrors.Add(new RowError(r.RowNumber, "Номер дела", "Поле «Номер дела» обязательно."));
            if (string.IsNullOrWhiteSpace(subject))
                rowErrors.Add(new RowError(r.RowNumber, "Предмет исполнения", "Поле «Предмет исполнения» обязательно."));
            if (string.IsNullOrWhiteSpace(status))
                rowErrors.Add(new RowError(r.RowNumber, "Статус", "Поле «Статус» обязательно."));
            else if (StatusNormalization.TryGetValue(status, out var canonicalStatus))
                status = canonicalStatus;
            else
                rowErrors.Add(new RowError(r.RowNumber, "Статус",
                    $"Недопустимый статус «{status}». Допустимые: {string.Join(", ", AllowedStatuses)}."));
            if (string.IsNullOrWhiteSpace(personnelNumber))
                rowErrors.Add(new RowError(r.RowNumber, "Табельный номер", "Поле «Табельный номер» обязательно."));
            if (string.IsNullOrWhiteSpace(debtorInn))
                rowErrors.Add(new RowError(r.RowNumber, "ИНН должника", "Поле «ИНН должника» обязательно."));
            if (string.IsNullOrWhiteSpace(claimantInn))
                rowErrors.Add(new RowError(r.RowNumber, "ИНН взыскателя", "Поле «ИНН взыскателя» обязательно."));
            if (!string.IsNullOrWhiteSpace(debtorInn) && !string.IsNullOrWhiteSpace(claimantInn)
                && string.Equals(debtorInn, claimantInn, StringComparison.OrdinalIgnoreCase))
                rowErrors.Add(new RowError(r.RowNumber, "ИНН взыскателя",
                    "Должник и взыскатель должны быть разными лицами."));

            DateOnly? initiationDate = null;
            if (string.IsNullOrWhiteSpace(r.InitiationDate))
                rowErrors.Add(new RowError(r.RowNumber, "Дата возбуждения", "Поле «Дата возбуждения» обязательно."));
            else if (!TryParseDate(r.InitiationDate.Trim(), out var d))
                rowErrors.Add(new RowError(r.RowNumber, "Дата возбуждения",
                    $"Некорректная дата «{r.InitiationDate.Trim()}». Ожидается формат дд.ММ.гггг."));
            else
                initiationDate = d;

            DateOnly? completionDate = null;
            if (!string.IsNullOrWhiteSpace(r.CompletionDate))
            {
                if (!TryParseDate(r.CompletionDate.Trim(), out var cd))
                    rowErrors.Add(new RowError(r.RowNumber, "Дата окончания",
                        $"Некорректная дата «{r.CompletionDate.Trim()}». Ожидается формат дд.ММ.гггг."));
                else
                    completionDate = cd;
            }

            if (caseNumber is not null && initiationDate is not null)
            {
                var key = caseNumber + "|" + initiationDate.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                if (!seenKeys.Add(key))
                    rowErrors.Add(new RowError(r.RowNumber, "Номер дела",
                        $"Дубликат бизнес-ключа (номер дела «{caseNumber}» + дата возбуждения {initiationDate:dd.MM.yyyy}) внутри файла."));
            }

            if (rowErrors.Count > 0)
            {
                errors.AddRange(rowErrors);
                continue;
            }

            valid.Add(new ValidatedProceeding(
                r.RowNumber, caseNumber!, initiationDate!.Value, completionDate,
                subject!, status!, personnelNumber!, debtorInn!, claimantInn!, completionReason));
        }

        return new ValidationResult(valid, errors);
    }

    private static bool TryParseDate(string value, out DateOnly date) =>
        DateOnly.TryParseExact(value, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
}
