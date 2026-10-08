/*
  Paid_Details_Indexes.sql - OPTIONAL speed-up for Accounts > All Session Report > Student Paid Details
  (/accounts/reports/paid) and other receipt look-ups by date / by receipt.

  The page now reads receipts + payment lines + collector names in ONE batch (no query per receipt), so it is
  fast without these indexes. They help big databases further:
    - Income_MoneyReceipt (SchoolID, PaidDate): the date-range receipt read (today it seeks SchoolID via the
      receipt-number index and looks up PaidDate row by row).
    - Income_PaymentRecord (MoneyReceiptID): payment lines of a receipt (no index starts with MoneyReceiptID today;
      receipt print / receipt edit / delete also look up lines by MoneyReceiptID).
  This script only ADDS nonclustered indexes. It never deletes or changes data.

  HOW TO USE (run it yourself, off-peak, on EduHybrid or Edu - NOT run by the app):
    1. Run as-is: @Apply = 0 -> READ-ONLY. Shows which indexes exist / are missing and the CREATE statements.
    2. Review. Then set @Apply = 1 and run again (IF NOT EXISTS, safe to re-run).
       ONLINE = ON is used when the edition supports it (Enterprise / Developer / Azure SQL).
*/
SET NOCOUNT ON;
DECLARE @Apply BIT = 0;   -- 0 = check only (default), 1 = create the missing indexes

DECLARE @Online NVARCHAR(40) =
    CASE WHEN CAST(SERVERPROPERTY('EngineEdition') AS int) IN (3, 5, 8) THEN N' WITH (ONLINE = ON)' ELSE N'' END;

DECLARE @Idx TABLE (TableName SYSNAME, IndexName SYSNAME, CreateSql NVARCHAR(MAX));
INSERT INTO @Idx (TableName, IndexName, CreateSql) VALUES
(N'Income_MoneyReceipt', N'IX_Income_MoneyReceipt_School_PaidDate',
 N'CREATE NONCLUSTERED INDEX IX_Income_MoneyReceipt_School_PaidDate ON dbo.Income_MoneyReceipt (SchoolID, PaidDate) '
 + N'INCLUDE (MoneyReceipt_SN, StudentID, StudentClassID, EducationYearID, RegistrationID, TotalAmount, PaymentBy)'),
(N'Income_PaymentRecord', N'IX_Income_PaymentRecord_MoneyReceiptID',
 N'CREATE NONCLUSTERED INDEX IX_Income_PaymentRecord_MoneyReceiptID ON dbo.Income_PaymentRecord (MoneyReceiptID) '
 + N'INCLUDE (SchoolID, RoleID, PayFor, EducationYearID, PaidAmount)');

------------------------------------------------------------------------------------------
-- 1) READ-ONLY check
------------------------------------------------------------------------------------------
PRINT '== Paid Details indexes ==';
SELECT i.TableName, i.IndexName,
       CASE WHEN x.index_id IS NULL THEN 'MISSING' ELSE 'exists' END AS State,
       i.CreateSql + @Online AS CreateStatement
FROM @Idx AS i
LEFT JOIN sys.indexes AS x ON x.object_id = OBJECT_ID(N'dbo.' + i.TableName) AND x.name = i.IndexName;

------------------------------------------------------------------------------------------
-- 2) APPLY (only with @Apply = 1)
------------------------------------------------------------------------------------------
IF @Apply = 1
BEGIN
    DECLARE @t SYSNAME, @n SYSNAME, @sql NVARCHAR(MAX);
    DECLARE c CURSOR LOCAL FAST_FORWARD FOR SELECT TableName, IndexName, CreateSql FROM @Idx;
    OPEN c;
    FETCH NEXT FROM c INTO @t, @n, @sql;
    WHILE @@FETCH_STATUS = 0
    BEGIN
        IF OBJECT_ID(N'dbo.' + @t, N'U') IS NOT NULL
           AND NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.' + @t) AND name = @n)
        BEGIN
            SET @sql = @sql + @Online + N';';
            PRINT 'Creating ' + @n + ' ...';
            EXEC sys.sp_executesql @sql;
        END
        ELSE
            PRINT 'Skip ' + @n + ' (exists or table missing).';
        FETCH NEXT FROM c INTO @t, @n, @sql;
    END
    CLOSE c;
    DEALLOCATE c;
    PRINT 'Done.';
END
ELSE
    PRINT 'Check only (@Apply = 0): nothing was changed.';
