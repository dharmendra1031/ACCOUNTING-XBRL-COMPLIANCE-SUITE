SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF COL_LENGTH('dbo.JournalDrafts','WorkflowState') IS NULL
BEGIN
    ALTER TABLE dbo.JournalDrafts ADD WorkflowState varchar(20) NOT NULL CONSTRAINT DF_JournalWorkflowState DEFAULT 'Draft',
        SubmittedBy nvarchar(200) NULL, ApprovedBy nvarchar(200) NULL, WorkflowHash binary(32) NULL,
        ApprovedVersion bigint NULL, ExerciseNumber bigint NULL;
    EXEC(N'ALTER TABLE dbo.JournalDrafts ADD CONSTRAINT CK_JournalWorkflowState CHECK(WorkflowState IN (''Draft'',''PendingApproval'',''ChangesRequested'',''Approved'',''Posted''))');
END;
IF OBJECT_ID('dbo.ExerciseVoucherSeries','U') IS NULL
CREATE TABLE dbo.ExerciseVoucherSeries (
    TenantId bigint NOT NULL,CompanyId bigint NOT NULL,FiscalYearId bigint NOT NULL,LastNumber bigint NOT NULL CHECK(LastNumber>0),
    PRIMARY KEY(TenantId,CompanyId,FiscalYearId),
    FOREIGN KEY(TenantId,CompanyId,FiscalYearId) REFERENCES dbo.FiscalYears(TenantId,CompanyId,Id)
);
IF OBJECT_ID('dbo.ExercisePostedJournals','U') IS NULL
CREATE TABLE dbo.ExercisePostedJournals (
    TenantId bigint NOT NULL,CompanyId bigint NOT NULL,JournalId bigint NOT NULL,FiscalYearId bigint NOT NULL,
    PeriodId bigint NOT NULL, PostingDate date NOT NULL, VoucherNumber bigint NOT NULL, Total decimal(22,3) NOT NULL,
    PayloadHash binary(32) NOT NULL, PolicyVersion varchar(40) NOT NULL, PostedBy nvarchar(200) NOT NULL,
    ApprovedBy nvarchar(200) NOT NULL, PostedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
    PRIMARY KEY(TenantId,CompanyId,JournalId),
    UNIQUE(TenantId,CompanyId,FiscalYearId,VoucherNumber),
    FOREIGN KEY(TenantId,CompanyId,JournalId) REFERENCES dbo.JournalDrafts(TenantId,CompanyId,Id),
    FOREIGN KEY(TenantId,CompanyId,FiscalYearId) REFERENCES dbo.FiscalYears(TenantId,CompanyId,Id),
    FOREIGN KEY(TenantId,CompanyId,PeriodId) REFERENCES dbo.FiscalPeriods(TenantId,CompanyId,Id),
    CHECK(VoucherNumber>0 AND Total>0)
);
IF OBJECT_ID('dbo.ExercisePostedLines','U') IS NULL
CREATE TABLE dbo.ExercisePostedLines (
    TenantId bigint NOT NULL,CompanyId bigint NOT NULL,JournalId bigint NOT NULL,LineIndex int NOT NULL CHECK(LineIndex BETWEEN 1 AND 500),
    AccountId bigint NOT NULL,Debit decimal(19,3) NOT NULL,Credit decimal(19,3) NOT NULL,Memo nvarchar(500) NOT NULL,
    PRIMARY KEY(TenantId,CompanyId,JournalId,LineIndex),
    FOREIGN KEY(TenantId,CompanyId,JournalId) REFERENCES dbo.ExercisePostedJournals(TenantId,CompanyId,JournalId),
    FOREIGN KEY(TenantId,CompanyId,AccountId) REFERENCES dbo.ChartAccounts(TenantId,CompanyId,Id),
    CHECK((Debit>0 AND Credit=0) OR (Credit>0 AND Debit=0))
);
IF OBJECT_ID('dbo.ExerciseJournalDecisions','U') IS NULL
CREATE TABLE dbo.ExerciseJournalDecisions (
    Id bigint IDENTITY PRIMARY KEY,TenantId bigint NOT NULL,CompanyId bigint NOT NULL,JournalId bigint NOT NULL,
    Action varchar(8) NOT NULL,Actor nvarchar(200) NOT NULL,Reason nvarchar(500) NOT NULL,
    FromVersion bigint NOT NULL,ToVersion bigint NOT NULL,PayloadHash binary(32) NULL,
    PolicyVersion varchar(40) NOT NULL,ChangedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
    FOREIGN KEY(TenantId,CompanyId,JournalId) REFERENCES dbo.JournalDrafts(TenantId,CompanyId,Id),
    CHECK(Action IN ('submit','approve','reject','post') AND LEN(Actor)>0 AND LEN(Reason)>0 AND ToVersion=FromVersion+1)
);
-- DDL triggers work even if a test caller has broad database permissions.
EXEC(N'CREATE OR ALTER TRIGGER dbo.TR_ExercisePostedJournal_Immutable ON dbo.ExercisePostedJournals AFTER UPDATE, DELETE AS BEGIN SET NOCOUNT ON; THROW 51001, ''Posted exercise journals are immutable.'', 1; END');
EXEC(N'CREATE OR ALTER TRIGGER dbo.TR_ExercisePostedLines_Immutable ON dbo.ExercisePostedLines AFTER UPDATE, DELETE AS BEGIN SET NOCOUNT ON; THROW 51002, ''Posted exercise lines are immutable.'', 1; END');
EXEC(N'CREATE OR ALTER TRIGGER dbo.TR_ExerciseDecision_Immutable ON dbo.ExerciseJournalDecisions AFTER UPDATE, DELETE AS BEGIN SET NOCOUNT ON; THROW 51003, ''Exercise decisions are immutable.'', 1; END');
EXEC(N'CREATE OR ALTER TRIGGER dbo.TR_ExercisePostedLines_InsertGuard ON dbo.ExercisePostedLines AFTER INSERT AS BEGIN SET NOCOUNT ON; IF EXISTS(SELECT 1 FROM inserted i JOIN dbo.JournalDrafts d ON d.TenantId=i.TenantId AND d.CompanyId=i.CompanyId AND d.Id=i.JournalId WHERE d.WorkflowState<>''Approved'') THROW 51004, ''Cannot append lines to a committed journal.'', 1; END');
EXEC(N'CREATE OR ALTER TRIGGER dbo.TR_JournalDraft_PostedGuard ON dbo.JournalDrafts AFTER UPDATE, DELETE AS BEGIN SET NOCOUNT ON; IF EXISTS(SELECT 1 FROM deleted WHERE WorkflowState=''Posted'') THROW 51005, ''Posted draft is immutable.'', 1; END');
COMMIT;
