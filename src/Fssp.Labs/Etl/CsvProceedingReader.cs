using System.Globalization;
using CsvHelper;

namespace Fssp.Labs.Etl;

public sealed record CsvProceedingRecord(
    int RowNumber,
    string? CaseNumber,
    string? InitiationDate,
    string? CompletionDate,
    string? Subject,
    string? Status,
    string? PersonnelNumber,
    string? DebtorInn,
    string? ClaimantInn,
    string? CompletionReason);

public sealed record CsvReadResult(IReadOnlyList<CsvProceedingRecord> Records, string? FatalError)
{
    public static CsvReadResult Fatal(string message) => new([], message);
}

public static class CsvProceedingReader
{
    private const string HCaseNumber = "Номер дела";
    private const string HInitiationDate = "Дата возбуждения";
    private const string HCompletionDate = "Дата окончания";
    private const string HSubject = "Предмет исполнения";
    private const string HStatus = "Статус";
    private const string HPersonnelNumber = "Табельный номер";
    private const string HDebtorInn = "ИНН должника";
    private const string HClaimantInn = "ИНН взыскателя";
    private const string HCompletionReason = "Причина окончания";

    public static readonly string[] RequiredHeaders =
    [
        HCaseNumber, HInitiationDate, HCompletionDate, HSubject, HStatus,
        HPersonnelNumber, HDebtorInn, HClaimantInn, HCompletionReason,
    ];

    public static async Task<CsvReadResult> ReadAsync(Stream stream, CancellationToken cancellationToken)
    {
        var options = new CsvReaderOptions
        {
            Separator = ';',
            FormatProvider = new CultureInfo("ru-RU"),
            TrackLineNumbers = true,
        };

        var records = new List<CsvProceedingRecord>();
        try
        {
            using var csv = CsvReader.Create(stream, options);

            var columns = new Dictionary<string, int>();
            var missing = new List<string>();
            foreach (var header in RequiredHeaders)
            {
                try
                {
                    columns[header] = csv.GetFieldIndex(header);
                }
                catch (KeyNotFoundException)
                {
                    missing.Add(header);
                }
            }
            if (missing.Count > 0)
                return CsvReadResult.Fatal(
                    "Неизвестный формат CSV: отсутствуют колонки: " + string.Join(", ", missing) + ".");

            while (csv.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                records.Add(new CsvProceedingRecord(
                    (int)csv.LineNumber,
                    csv.GetString(columns[HCaseNumber]),
                    csv.GetString(columns[HInitiationDate]),
                    csv.GetString(columns[HCompletionDate]),
                    csv.GetString(columns[HSubject]),
                    csv.GetString(columns[HStatus]),
                    csv.GetString(columns[HPersonnelNumber]),
                    csv.GetString(columns[HDebtorInn]),
                    csv.GetString(columns[HClaimantInn]),
                    csv.GetString(columns[HCompletionReason])));
            }
        }
        catch (CsvFormatException ex)
        {
            return CsvReadResult.Fatal($"Неизвестный формат CSV: {ex.Message}");
        }

        return await Task.FromResult(new CsvReadResult(records, null));
    }
}
