/* =====================================================================================================================
   Sync_Conflict_Migration.sql  (Hybrid offline fee collection: idempotency + refused-receipt store)

   WHAT IT DOES (idempotent; safe to run again - every step checks first):
     1. dbo.Income_MoneyReceipt  + 3 NULLABLE columns (old rows / V2 inserts simply leave them NULL):
          Offline_Ref          nvarchar(50)      local "OFF-yyyyMMdd-HHmmssfff" no. of a receipt taken offline
          Offline_CollectedAt  datetime          the real time the money was taken on the desktop
          Client_Op_Id         uniqueidentifier  idempotency key (one per receipt; a retry returns the same receipt)
     2. UX_Income_MoneyReceipt_Client_Op  UNIQUE (SchoolID, Client_Op_Id) WHERE Client_Op_Id IS NOT NULL
          (the name must contain "Client_Op": SyncApi recognises a duplicate-key error on it as "already saved")
     3. dbo.Hybrid_Sync_Conflict  - offline writes the server refused (already paid online, more than due, ...)
          + IX_Hybrid_Sync_Conflict_School_Status, UX_Hybrid_Sync_Conflict_Client_Op (filtered unique),
            IX_Hybrid_Sync_Conflict_School_Hash

   HOW TO RUN (SSMS, on the target database):
     1. Leave @Apply = 0 and execute: PREVIEW only, prints what is missing, changes nothing.
     2. Set   @Apply = 1 and execute: applies the missing steps in ONE transaction (all or nothing).
     3. Run again with @Apply = 0: every line must say "OK (exists)".
   ORDER: run this BEFORE deploying the new SyncApi (the API also works without it: no idempotency / no conflict store,
          and the Sync Conflicts page says the database is not ready).

   NO data is changed: only new nullable columns, a new table and indexes. V2 (ASP.NET) inserts receipts with an
   explicit column list (proc dbo.MoneyReceipt), so the new columns do not affect it.
   ===================================================================================================================== */
SET NOCOUNT ON;
SET XACT_ABORT ON;
-- the filtered indexes need these (same as SSMS defaults)
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET NUMERIC_ROUNDABORT OFF;

DECLARE @Apply bit = 0;   -- 0 = preview only, 1 = apply

DECLARE @steps TABLE (N int IDENTITY(1,1), Step nvarchar(200), Needed bit, Sql nvarchar(max));

INSERT @steps (Step, Needed, Sql) VALUES
(N'Income_MoneyReceipt.Offline_Ref nvarchar(50) NULL',
 CASE WHEN COL_LENGTH(N'dbo.Income_MoneyReceipt', N'Offline_Ref') IS NULL THEN 1 ELSE 0 END,
 N'ALTER TABLE dbo.Income_MoneyReceipt ADD Offline_Ref nvarchar(50) NULL;'),
(N'Income_MoneyReceipt.Offline_CollectedAt datetime NULL',
 CASE WHEN COL_LENGTH(N'dbo.Income_MoneyReceipt', N'Offline_CollectedAt') IS NULL THEN 1 ELSE 0 END,
 N'ALTER TABLE dbo.Income_MoneyReceipt ADD Offline_CollectedAt datetime NULL;'),
(N'Income_MoneyReceipt.Client_Op_Id uniqueidentifier NULL',
 CASE WHEN COL_LENGTH(N'dbo.Income_MoneyReceipt', N'Client_Op_Id') IS NULL THEN 1 ELSE 0 END,
 N'ALTER TABLE dbo.Income_MoneyReceipt ADD Client_Op_Id uniqueidentifier NULL;'),
(N'UX_Income_MoneyReceipt_Client_Op (SchoolID, Client_Op_Id) filtered unique',
 CASE WHEN NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.Income_MoneyReceipt')
                       AND name = N'UX_Income_MoneyReceipt_Client_Op') THEN 1 ELSE 0 END,
 N'CREATE UNIQUE NONCLUSTERED INDEX UX_Income_MoneyReceipt_Client_Op
       ON dbo.Income_MoneyReceipt (SchoolID, Client_Op_Id)
       INCLUDE (MoneyReceipt_SN)
       WHERE Client_Op_Id IS NOT NULL;'),
(N'Table dbo.Hybrid_Sync_Conflict',
 CASE WHEN OBJECT_ID(N'dbo.Hybrid_Sync_Conflict', N'U') IS NULL THEN 1 ELSE 0 END,
 N'CREATE TABLE dbo.Hybrid_Sync_Conflict
   (
       ConflictID          int IDENTITY(1,1) NOT NULL CONSTRAINT PK_Hybrid_Sync_Conflict PRIMARY KEY CLUSTERED,
       SchoolID            int              NOT NULL,
       RegistrationID      int              NOT NULL,   -- who collected (desktop user)
       EducationYearID     int              NULL,
       StudentID           int              NULL,
       StudentClassID      int              NULL,
       AccountID           int              NULL,
       Amount              decimal(18,2)    NOT NULL CONSTRAINT DF_Hybrid_Sync_Conflict_Amount DEFAULT (0),
       Kind                nvarchar(30)     NOT NULL CONSTRAINT DF_Hybrid_Sync_Conflict_Kind DEFAULT (N''collect''),
       Url                 nvarchar(200)    NULL,
       Request_Json        nvarchar(max)    NULL,       -- the refused request exactly as sent
       Request_Hash        varbinary(32)    NULL,       -- SHA-256, de-duplicates retries of requests without Client_Op_Id
       Reason_Code         nvarchar(50)     NULL,       -- alreadyPaid | overDue | payOrderMissing | invalid
       Reason_Detail       nvarchar(400)    NULL,
       Offline_Ref         nvarchar(50)     NULL,       -- OFF-... no. shown on the desktop
       Client_Op_Id        uniqueidentifier NULL,
       Collected_At        datetime         NULL,       -- real time the money was taken (desktop clock)
       Created_At          datetime         NOT NULL CONSTRAINT DF_Hybrid_Sync_Conflict_Created DEFAULT (GETDATE()),
       Last_Seen_At        datetime         NULL,
       Attempts            int              NOT NULL CONSTRAINT DF_Hybrid_Sync_Conflict_Attempts DEFAULT (1),
       Status              nvarchar(20)     NOT NULL CONSTRAINT DF_Hybrid_Sync_Conflict_Status DEFAULT (N''Open''),
                                                        -- Open | Advance | Refunded | Discarded
       Resolved_By         int              NULL,       -- RegistrationID
       Resolved_At         datetime         NULL,
       Resolution_Note     nvarchar(500)    NULL,
       Resolved_ReceiptID  int              NULL        -- Income_MoneyReceipt made by "advance"
   );'),
(N'IX_Hybrid_Sync_Conflict_School_Status',
 CASE WHEN NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.Hybrid_Sync_Conflict')
                       AND name = N'IX_Hybrid_Sync_Conflict_School_Status') THEN 1 ELSE 0 END,
 N'CREATE NONCLUSTERED INDEX IX_Hybrid_Sync_Conflict_School_Status
       ON dbo.Hybrid_Sync_Conflict (SchoolID, Status, Created_At DESC);'),
(N'UX_Hybrid_Sync_Conflict_Client_Op (SchoolID, Client_Op_Id) filtered unique',
 CASE WHEN NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.Hybrid_Sync_Conflict')
                       AND name = N'UX_Hybrid_Sync_Conflict_Client_Op') THEN 1 ELSE 0 END,
 N'CREATE UNIQUE NONCLUSTERED INDEX UX_Hybrid_Sync_Conflict_Client_Op
       ON dbo.Hybrid_Sync_Conflict (SchoolID, Client_Op_Id)
       WHERE Client_Op_Id IS NOT NULL;'),
(N'IX_Hybrid_Sync_Conflict_School_Hash',
 CASE WHEN NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.Hybrid_Sync_Conflict')
                       AND name = N'IX_Hybrid_Sync_Conflict_School_Hash') THEN 1 ELSE 0 END,
 N'CREATE NONCLUSTERED INDEX IX_Hybrid_Sync_Conflict_School_Hash
       ON dbo.Hybrid_Sync_Conflict (SchoolID, Request_Hash)
       WHERE Request_Hash IS NOT NULL;');

-- Preview
SELECT N AS [#], Step, CASE WHEN Needed = 1 THEN N'MISSING - will be created' ELSE N'OK (exists)' END AS State
FROM @steps ORDER BY N;

IF @Apply = 0
BEGIN
    PRINT N'Preview only (@Apply = 0). Nothing was changed. Set @Apply = 1 to apply the MISSING steps.';
    RETURN;
END;

IF NOT EXISTS (SELECT 1 FROM @steps WHERE Needed = 1)
BEGIN
    PRINT N'Nothing to do - everything already exists.';
    RETURN;
END;

DECLARE @n int, @step nvarchar(200), @sql nvarchar(max);
BEGIN TRY
    BEGIN TRAN;
    -- the "Needed" flags were computed before any change; each step is re-checked as it runs
    DECLARE c CURSOR LOCAL FAST_FORWARD FOR SELECT N, Step, Sql FROM @steps WHERE Needed = 1 ORDER BY N;
    OPEN c;
    FETCH NEXT FROM c INTO @n, @step, @sql;
    WHILE @@FETCH_STATUS = 0
    BEGIN
        PRINT CONCAT(N'Applying #', @n, N': ', @step);
        EXEC sys.sp_executesql @sql;
        FETCH NEXT FROM c INTO @n, @step, @sql;
    END;
    CLOSE c;
    DEALLOCATE c;
    COMMIT;
    PRINT N'Done. Run again with @Apply = 0 to verify (all steps must say OK).';
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK;
    DECLARE @err nvarchar(2048) = CONCAT(N'FAILED at #', @n, N' (', @step, N'): ', ERROR_MESSAGE(), N' - nothing was changed.');
    RAISERROR(@err, 16, 1);
END CATCH;
