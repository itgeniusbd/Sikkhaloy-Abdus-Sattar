/*
  FIX — Zero Arifuzzaman (ReferenceID 6, phone 01711991223)

  DO NOT run the earlier version of this file that set School_SignUp_Date
  to today. That would restart commission on expired links. This script
  never changes School_SignUp_Date or End_Reference_Date.

  What it does:
    1. Adds AAP_Reference_School.CommissionSettled if the column is missing
       (bit NOT NULL DEFAULT 0). That batch always runs and is idempotent.
    2. Confirms the live person: ReferenceID = 6 AND phone 01711991223.
       If not found, the rest of the script aborts and no rows are changed.
    3. Sets CommissionSettled = 1 on his CURRENT institution links only.
       Those links will never generate commission again (old or future
       payments), including if the backfill script is run later.
    4. Deletes his AAP_Reference_Commission and AAP_Reference_PaymentRecord
       rows so the referrer page shows Commission 0 / Paid 0 / Due 0.
    5. Institutions linked to him AFTER this script keep the default
       CommissionSettled = 0, so only those new links can earn commission
       (still only for fully paid service-charge bills inside the
       signup–expiry window). Expired windows still block commission.

  Safe to run more than once.
  Publish Web and SyncApi after this SQL so the app skips settled links.
  Recommended order: run this SQL first, then publish. The code also
  tolerates a missing column, so publishing first will not break other
  referrers' commission.

  The settle/delete work runs inside a transaction and COMMITs at the end.
  If the after-totals are not 0 / 0 / 0, change COMMIT to ROLLBACK and re-run.
*/

SET NOCOUNT ON;

IF COL_LENGTH(N'dbo.AAP_Reference_School', N'CommissionSettled') IS NULL
BEGIN
    ALTER TABLE dbo.AAP_Reference_School
        ADD CommissionSettled BIT NOT NULL
            CONSTRAINT DF_AAP_Reference_School_CommissionSettled DEFAULT (0);
END
GO

SET NOCOUNT ON;
SET XACT_ABORT ON;

DECLARE @RefID int;
DECLARE @Phone nvarchar(50);

SELECT
    @RefID = r.ReferenceID,
    @Phone = r.Reference_Phone
FROM dbo.AAP_Reference r
WHERE r.ReferenceID = 6
  AND REPLACE(REPLACE(REPLACE(LTRIM(RTRIM(ISNULL(r.Reference_Phone, N''))), N'+88', N''), N' ', N''), N'-', N'') = N'01711991223';

IF @RefID IS NULL
BEGIN
    SELECT N'Aborted: Arifuzzaman (ReferenceID 6, phone 01711991223) was not found. No commission or payment rows were changed. The CommissionSettled column may already have been added.' AS Status;
    RETURN;
END

BEGIN TRAN;

SELECT
    N'Before' AS Stage,
    r.ReferenceID,
    r.Reference_Name,
    r.Reference_Phone,
    CAST(ISNULL((SELECT SUM(c.Commission_Amount) FROM dbo.AAP_Reference_Commission c WHERE c.ReferenceID = r.ReferenceID), 0) AS DECIMAL(18,2)) AS Commission,
    CAST(ISNULL((SELECT SUM(p.Amount) FROM dbo.AAP_Reference_PaymentRecord p WHERE p.ReferenceID = r.ReferenceID), 0) AS DECIMAL(18,2)) AS Paid,
    CAST(
        ISNULL((SELECT SUM(c.Commission_Amount) FROM dbo.AAP_Reference_Commission c WHERE c.ReferenceID = r.ReferenceID), 0)
        - ISNULL((SELECT SUM(p.Amount) FROM dbo.AAP_Reference_PaymentRecord p WHERE p.ReferenceID = r.ReferenceID), 0)
        AS DECIMAL(18,2)
    ) AS Due
FROM dbo.AAP_Reference r
WHERE r.ReferenceID = @RefID;

SELECT
    N'Links to settle (dates will not change)' AS Stage,
    rs.Reference_School_ID,
    rs.SchoolID,
    s.SchoolName,
    rs.Percentage,
    rs.School_SignUp_Date,
    rs.End_Reference_Date,
    rs.CommissionSettled
FROM dbo.AAP_Reference_School rs
LEFT JOIN dbo.SchoolInfo s ON s.SchoolID = rs.SchoolID
WHERE rs.ReferenceID = @RefID
ORDER BY rs.Reference_School_ID;

UPDATE dbo.AAP_Reference_School
SET CommissionSettled = 1
WHERE ReferenceID = @RefID;

SELECT @@ROWCOUNT AS LinksSettled;

DELETE FROM dbo.AAP_Reference_Commission
WHERE ReferenceID = @RefID;

SELECT @@ROWCOUNT AS CommissionRowsDeleted;

DELETE FROM dbo.AAP_Reference_PaymentRecord
WHERE ReferenceID = @RefID;

SELECT @@ROWCOUNT AS PaymentRowsDeleted;

SELECT
    N'After' AS Stage,
    r.ReferenceID,
    r.Reference_Name,
    r.Reference_Phone,
    CAST(ISNULL((SELECT SUM(c.Commission_Amount) FROM dbo.AAP_Reference_Commission c WHERE c.ReferenceID = r.ReferenceID), 0) AS DECIMAL(18,2)) AS Commission,
    CAST(ISNULL((SELECT SUM(p.Amount) FROM dbo.AAP_Reference_PaymentRecord p WHERE p.ReferenceID = r.ReferenceID), 0) AS DECIMAL(18,2)) AS Paid,
    CAST(
        ISNULL((SELECT SUM(c.Commission_Amount) FROM dbo.AAP_Reference_Commission c WHERE c.ReferenceID = r.ReferenceID), 0)
        - ISNULL((SELECT SUM(p.Amount) FROM dbo.AAP_Reference_PaymentRecord p WHERE p.ReferenceID = r.ReferenceID), 0)
        AS DECIMAL(18,2)
    ) AS Due
FROM dbo.AAP_Reference r
WHERE r.ReferenceID = @RefID;

SELECT
    N'Links after settle' AS Stage,
    rs.Reference_School_ID,
    rs.SchoolID,
    s.SchoolName,
    rs.School_SignUp_Date,
    rs.End_Reference_Date,
    rs.CommissionSettled
FROM dbo.AAP_Reference_School rs
LEFT JOIN dbo.SchoolInfo s ON s.SchoolID = rs.SchoolID
WHERE rs.ReferenceID = @RefID
ORDER BY rs.Reference_School_ID;

COMMIT;
