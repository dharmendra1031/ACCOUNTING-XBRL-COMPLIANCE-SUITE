SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID('dbo.ChartAccounts','U') IS NULL
BEGIN
    CREATE TABLE dbo.ChartAccounts (
        Id bigint IDENTITY PRIMARY KEY,
        TenantId bigint NOT NULL, CompanyId bigint NOT NULL, ParentId bigint NULL,
        Code nvarchar(40) COLLATE Latin1_General_100_CI_AS NOT NULL,
        NameEn nvarchar(160) NOT NULL, NameAr nvarchar(160) NOT NULL,
        AccountType varchar(10) NOT NULL CHECK(AccountType IN ('Asset','Liability','Equity','Revenue','Expense')),
        NormalSide varchar(6) NOT NULL CHECK(NormalSide IN ('Debit','Credit')),
        Postable bit NOT NULL, Active bit NOT NULL, ControlAccount bit NOT NULL, CashBank bit NOT NULL,
        Currency char(3) NOT NULL DEFAULT 'KWD' CHECK(Currency='KWD'),
        Revision bigint NOT NULL DEFAULT 1,
        UNIQUE(TenantId,CompanyId,Id), UNIQUE(TenantId,CompanyId,Code),
        FOREIGN KEY(TenantId,CompanyId) REFERENCES dbo.DirectoryRecords(TenantId,Id),
        FOREIGN KEY(TenantId,CompanyId,ParentId) REFERENCES dbo.ChartAccounts(TenantId,CompanyId,Id),
        CHECK(LEN(Code)>0 AND LEN(NameEn)>0),
        CHECK(ParentId IS NULL OR ParentId<>Id),
        CHECK(Postable=1 OR (ControlAccount=0 AND CashBank=0))
    );
    CREATE INDEX IX_ChartParent ON dbo.ChartAccounts(TenantId,CompanyId,ParentId);
END;
IF OBJECT_ID('dbo.ChartAccountAudit','U') IS NULL
CREATE TABLE dbo.ChartAccountAudit (
    Id bigint IDENTITY PRIMARY KEY,
    TenantId bigint NOT NULL, CompanyId bigint NOT NULL, AccountId bigint NOT NULL,
    Actor nvarchar(200) NOT NULL, ChangedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
    BeforeJson nvarchar(max) NULL, AfterJson nvarchar(max) NOT NULL,
    FOREIGN KEY(TenantId,CompanyId,AccountId) REFERENCES dbo.ChartAccounts(TenantId,CompanyId,Id),
    CHECK(LEN(Actor)>0 AND ISJSON(AfterJson)=1 AND (BeforeJson IS NULL OR ISJSON(BeforeJson)=1))
);
COMMIT;
