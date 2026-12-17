SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID('dbo.DirectoryRecords','U') IS NULL
CREATE TABLE dbo.DirectoryRecords (
    Id bigint IDENTITY PRIMARY KEY,
    TenantId bigint NOT NULL,
    CompanyId bigint NULL,
    Code nvarchar(60) COLLATE Latin1_General_100_CI_AS NOT NULL,
    NameEn nvarchar(200) NOT NULL,
    NameAr nvarchar(200) NOT NULL,
    Address nvarchar(500) NOT NULL,
    Jurisdiction char(2) NOT NULL DEFAULT 'KW' CHECK (Jurisdiction='KW'),
    Currency char(3) NOT NULL DEFAULT 'KWD' CHECK (Currency='KWD'),
    Revision bigint NOT NULL DEFAULT 1,
    ChangedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
    UNIQUE (TenantId, Id),
    UNIQUE (TenantId, CompanyId, Code),
    FOREIGN KEY (TenantId, CompanyId) REFERENCES dbo.DirectoryRecords(TenantId, Id),
    CHECK (LEN(Code)>0 AND (LEN(NameEn)>0 OR LEN(NameAr)>0))
);
COMMIT;
