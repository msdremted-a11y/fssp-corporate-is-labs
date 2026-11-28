namespace Fssp.Labs.Data;

public sealed class EnforcementProceeding
{
    public int Id { get; set; }
    public DateOnly InitiationDate { get; set; }
    public DateOnly? CompletionDate { get; set; }
    public string Subject { get; set; } = "";
    public string? CompletionReason { get; set; }
    public string Status { get; set; } = "";
    public int DocumentId { get; set; }
    public int EmployeeId { get; set; }
    public int DebtorId { get; set; }
    public int ClaimantId { get; set; }
}

public sealed class EnforcementDocument
{
    public int Id { get; set; }
    public string DocumentType { get; set; } = "";
    public string CaseNumber { get; set; } = "";
    public DateOnly IssueDate { get; set; }
    public string IssuedBy { get; set; } = "";
}

public sealed class Employee
{
    public int Id { get; set; }
    public string LastName { get; set; } = "";
    public string FirstName { get; set; } = "";
    public string? MiddleName { get; set; }
    public string Position { get; set; } = "";
    public string PersonnelNumber { get; set; } = "";
    public DateOnly HireDate { get; set; }
    public bool OnLeave { get; set; }
}

public sealed class CaseParticipant
{
    public int Id { get; set; }
    public string PersonType { get; set; } = "";
    public string Inn { get; set; } = "";
    public string? PhoneNumber { get; set; }
    public string? Address { get; set; }
    public int? LegalEntityId { get; set; }
    public int? IndividualId { get; set; }
}

public sealed class ImportBatch
{
    public Guid Id { get; set; }
    public string FileName { get; set; } = "";
    public string? FileHash { get; set; }
    public DateTimeOffset? DetectedAt { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public string Status { get; set; } = "";
    public int TotalRows { get; set; }
    public int LoadedRows { get; set; }
    public int ErrorRows { get; set; }
    public List<int> LoadedProceedingIds { get; set; } = [];
    public List<ImportRowError> RowErrors { get; set; } = [];
}

public sealed class ImportRowError
{
    public long Id { get; set; }
    public Guid BatchId { get; set; }
    public int RowNumber { get; set; }
    public string? FieldName { get; set; }
    public string ErrorMessage { get; set; } = "";
}
