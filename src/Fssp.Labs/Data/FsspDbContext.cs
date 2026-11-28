using Microsoft.EntityFrameworkCore;

namespace Fssp.Labs.Data;

public sealed class FsspDbContext(DbContextOptions<FsspDbContext> options) : DbContext(options)
{
    public DbSet<EnforcementProceeding> Proceedings => Set<EnforcementProceeding>();
    public DbSet<EnforcementDocument> Documents => Set<EnforcementDocument>();
    public DbSet<Employee> Employees => Set<Employee>();
    public DbSet<CaseParticipant> Participants => Set<CaseParticipant>();
    public DbSet<ImportBatch> ImportBatches => Set<ImportBatch>();
    public DbSet<ImportRowError> ImportRowErrors => Set<ImportRowError>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<EnforcementProceeding>(e =>
        {
            e.ToTable("Исполнительное_производство");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("ID").ValueGeneratedOnAdd();
            e.Property(x => x.InitiationDate).HasColumnName("Дата_Возбуждения");
            e.Property(x => x.CompletionDate).HasColumnName("Дата_Окончания");
            e.Property(x => x.Subject).HasColumnName("Предмет_исполнения").HasMaxLength(300);
            e.Property(x => x.CompletionReason).HasColumnName("Причина_окончания").HasMaxLength(300);
            e.Property(x => x.Status).HasColumnName("Статус").HasMaxLength(20);
            e.Property(x => x.DocumentId).HasColumnName("FK_Документ");
            e.Property(x => x.EmployeeId).HasColumnName("FK_Сотрудник");
            e.Property(x => x.DebtorId).HasColumnName("FK_Должник");
            e.Property(x => x.ClaimantId).HasColumnName("FK_Взыскатель");
        });

        modelBuilder.Entity<EnforcementDocument>(e =>
        {
            e.ToTable("Исполнительный_Документ");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("ID_Исполнительный_Документ");
            e.Property(x => x.DocumentType).HasColumnName("Вид_документа").HasMaxLength(20);
            e.Property(x => x.CaseNumber).HasColumnName("Номер_дела").HasMaxLength(20);
            e.Property(x => x.IssueDate).HasColumnName("Дата_выдачи");
            e.Property(x => x.IssuedBy).HasColumnName("Кем_Выдан").HasMaxLength(100);
        });

        modelBuilder.Entity<Employee>(e =>
        {
            e.ToTable("Сотрудник");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("ID_Сотрудник");
            e.Property(x => x.LastName).HasColumnName("Фамилия").HasMaxLength(50);
            e.Property(x => x.FirstName).HasColumnName("Имя").HasMaxLength(50);
            e.Property(x => x.MiddleName).HasColumnName("Отчество").HasMaxLength(50);
            e.Property(x => x.Position).HasColumnName("Должность").HasMaxLength(50);
            e.Property(x => x.PersonnelNumber).HasColumnName("Табельный_номер").HasMaxLength(8);
            e.Property(x => x.HireDate).HasColumnName("Дата_приема_на_работу");
            e.Property(x => x.OnLeave).HasColumnName("В_отпуске");
        });

        modelBuilder.Entity<CaseParticipant>(e =>
        {
            e.ToTable("ФигурантДела");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("ID_Фигуранта");
            e.Property(x => x.PersonType).HasColumnName("Тип_Лица").HasMaxLength(1);
            e.Property(x => x.Inn).HasColumnName("ИНН").HasMaxLength(12);
            e.Property(x => x.PhoneNumber).HasColumnName("Номер_телефона").HasMaxLength(11);
            e.Property(x => x.Address).HasColumnName("Адрес").HasMaxLength(100);
            e.Property(x => x.LegalEntityId).HasColumnName("ID_ЮрЛица");
            e.Property(x => x.IndividualId).HasColumnName("ID_ФизЛица");
        });

        modelBuilder.Entity<ImportBatch>(e =>
        {
            e.ToTable("ImportBatches");
            e.HasKey(x => x.Id);
            e.Property(x => x.FileName).HasMaxLength(260);
            e.Property(x => x.FileHash).HasColumnType("char(64)");
            e.Property(x => x.Status).HasMaxLength(30);
            e.PrimitiveCollection(x => x.LoadedProceedingIds).HasColumnName("LoadedProceedingIds");
            e.HasMany(x => x.RowErrors).WithOne().HasForeignKey(x => x.BatchId);
        });

        modelBuilder.Entity<ImportRowError>(e =>
        {
            e.ToTable("ImportRowErrors");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedOnAdd();
            e.Property(x => x.FieldName).HasMaxLength(100);
            e.Property(x => x.ErrorMessage).HasMaxLength(1000);
        });
    }
}
