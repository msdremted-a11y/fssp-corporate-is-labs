SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
GO
IF OBJECT_ID(N'dbo.ImportBatches', N'U') IS NULL
CREATE TABLE dbo.ImportBatches (
    Id uniqueidentifier NOT NULL PRIMARY KEY,
    FileName nvarchar(260) NOT NULL,
    FileHash char(64) NULL,
    DetectedAt datetimeoffset NULL,
    StartedAt datetimeoffset NOT NULL,
    FinishedAt datetimeoffset NULL,
    Status nvarchar(30) NOT NULL,
    TotalRows int NOT NULL DEFAULT 0,
    LoadedRows int NOT NULL DEFAULT 0,
    ErrorRows int NOT NULL DEFAULT 0
);
GO
IF OBJECT_ID(N'dbo.ImportRowErrors', N'U') IS NULL
CREATE TABLE dbo.ImportRowErrors (
    Id bigint IDENTITY(1,1) NOT NULL PRIMARY KEY,
    BatchId uniqueidentifier NOT NULL
        CONSTRAINT FK_ImportRowErrors_ImportBatches
        REFERENCES dbo.ImportBatches(Id),
    RowNumber int NOT NULL,
    FieldName nvarchar(100) NULL,
    ErrorMessage nvarchar(1000) NOT NULL
);
GO
IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'UX_ImportBatches_FileHash'
      AND object_id = OBJECT_ID(N'dbo.ImportBatches')
)
CREATE UNIQUE INDEX UX_ImportBatches_FileHash
ON dbo.ImportBatches(FileHash)
WHERE FileHash IS NOT NULL;
GO
-- JSON-список ID загруженных производств, чтобы GET /api/imports/{id}
-- мог вернуть загруженные производства без изменения существующих таблиц.
IF COL_LENGTH(N'dbo.ImportBatches', N'LoadedProceedingIds') IS NULL
ALTER TABLE dbo.ImportBatches ADD LoadedProceedingIds nvarchar(max) NULL;
GO
