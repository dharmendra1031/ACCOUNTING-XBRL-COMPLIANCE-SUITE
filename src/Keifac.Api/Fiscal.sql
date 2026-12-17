SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID('dbo.FiscalYears','U') IS NULL
CREATE TABLE dbo.FiscalYears (
    Id bigint IDENTITY PRIMARY KEY,
    TenantId bigint NOT NULL,
    CompanyId bigint NOT NULL,
    Code nvarchar(40) COLLATE Latin1_General_100_CI_AS NOT NULL,
    StartDate date NOT NULL, EndDate date NOT NULL,
    Revision bigint NOT NULL DEFAULT 1,
    UNIQUE(TenantId,CompanyId,Id),
    UNIQUE(TenantId,CompanyId,Code),
    FOREIGN KEY(TenantId,CompanyId) REFERENCES dbo.DirectoryRecords(TenantId,Id),
    CHECK(LEN(Code)>0 AND StartDate<=EndDate)
);
IF OBJECT_ID('dbo.FiscalPeriods','U') IS NULL
CREATE TABLE dbo.FiscalPeriods (
    Id bigint IDENTITY PRIMARY KEY,
    TenantId bigint NOT NULL,
    CompanyId bigint NOT NULL,
    FiscalYearId bigint NOT NULL,
    Code nvarchar(40) COLLATE Latin1_General_100_CI_AS NOT NULL,
    StartDate date NOT NULL, EndDate date NOT NULL,
    State varchar(10) NOT NULL DEFAULT 'Open',
    Revision bigint NOT NULL DEFAULT 1,
    UNIQUE(TenantId,CompanyId,Id),
    UNIQUE(TenantId,CompanyId,FiscalYearId,Code),
    FOREIGN KEY(TenantId,CompanyId,FiscalYearId) REFERENCES dbo.FiscalYears(TenantId,CompanyId,Id),
    CHECK(LEN(Code)>0 AND StartDate<=EndDate AND State IN ('Open','Closing','Closed','Reopening'))
);
IF OBJECT_ID('dbo.FiscalPeriodRequests','U') IS NULL
BEGIN
    CREATE TABLE dbo.FiscalPeriodRequests (
        Id bigint IDENTITY PRIMARY KEY,
        TenantId bigint NOT NULL, CompanyId bigint NOT NULL, PeriodId bigint NOT NULL,
        Action varchar(6) NOT NULL CHECK(Action IN ('Lock','Reopen')),
        Reason nvarchar(500) NOT NULL, Actor nvarchar(200) NOT NULL,
        RequestedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
        WithdrawnAt datetime2 NULL, WithdrawReason nvarchar(500) NULL,
        RequestedVersion bigint NOT NULL,
        FOREIGN KEY(TenantId,CompanyId,PeriodId) REFERENCES dbo.FiscalPeriods(TenantId,CompanyId,Id),
        CHECK(LEN(Reason)>0 AND LEN(Actor)>0),
        CHECK((WithdrawnAt IS NULL AND WithdrawReason IS NULL) OR (WithdrawnAt IS NOT NULL AND LEN(WithdrawReason)>0))
    );
    CREATE UNIQUE INDEX UX_FiscalRequestPending ON dbo.FiscalPeriodRequests(TenantId,CompanyId,PeriodId) WHERE WithdrawnAt IS NULL;
END;
COMMIT;
