SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID('dbo.JournalDrafts','U') IS NULL
CREATE TABLE dbo.JournalDrafts (
    Id bigint IDENTITY PRIMARY KEY,
    TenantId bigint NOT NULL, CompanyId bigint NOT NULL, PeriodId bigint NOT NULL, BranchId bigint NULL,
    PostingDate date NOT NULL,
    VoucherType varchar(16) NOT NULL CHECK(VoucherType IN ('Journal','Opening','Adjustment','Accrual','Prepayment','Depreciation')),
    Memo nvarchar(500) NOT NULL,
    Total decimal(22,3) NOT NULL CHECK(Total>0),
    RequestId uniqueidentifier NOT NULL, RequestHash binary(32) NOT NULL,
    Revision bigint NOT NULL DEFAULT 1,
    UNIQUE(TenantId,CompanyId,Id), UNIQUE(TenantId,CompanyId,RequestId),
    FOREIGN KEY(TenantId,CompanyId) REFERENCES dbo.DirectoryRecords(TenantId,Id),
    FOREIGN KEY(TenantId,CompanyId,PeriodId) REFERENCES dbo.FiscalPeriods(TenantId,CompanyId,Id),
    FOREIGN KEY(TenantId,BranchId) REFERENCES dbo.DirectoryRecords(TenantId,Id)
);
IF OBJECT_ID('dbo.JournalDraftLines','U') IS NULL
CREATE TABLE dbo.JournalDraftLines (
    TenantId bigint NOT NULL, CompanyId bigint NOT NULL, JournalId bigint NOT NULL,
    LineIndex int NOT NULL CHECK(LineIndex BETWEEN 1 AND 500),
    AccountId bigint NOT NULL, Debit decimal(19,3) NOT NULL, Credit decimal(19,3) NOT NULL,
    Memo nvarchar(500) NOT NULL,
    PRIMARY KEY(TenantId,CompanyId,JournalId,LineIndex),
    FOREIGN KEY(TenantId,CompanyId,JournalId) REFERENCES dbo.JournalDrafts(TenantId,CompanyId,Id),
    FOREIGN KEY(TenantId,CompanyId,AccountId) REFERENCES dbo.ChartAccounts(TenantId,CompanyId,Id),
    CHECK((Debit>0 AND Credit=0) OR (Credit>0 AND Debit=0))
);
IF OBJECT_ID('dbo.JournalDraftAudit','U') IS NULL
CREATE TABLE dbo.JournalDraftAudit (
    Id bigint IDENTITY PRIMARY KEY,
    TenantId bigint NOT NULL, CompanyId bigint NOT NULL, JournalId bigint NOT NULL,
    Actor nvarchar(200) NOT NULL, ChangedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
    BeforeJson nvarchar(max) NULL, AfterJson nvarchar(max) NOT NULL,
    FOREIGN KEY(TenantId,CompanyId,JournalId) REFERENCES dbo.JournalDrafts(TenantId,CompanyId,Id),
    CHECK(LEN(Actor)>0 AND ISJSON(AfterJson)=1 AND (BeforeJson IS NULL OR ISJSON(BeforeJson)=1))
);
COMMIT;
