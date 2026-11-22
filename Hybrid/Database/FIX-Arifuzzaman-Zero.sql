/*
  FIX — Zero Arifuzzaman commission, paid and due (ReferenceID 6)
  Database: Edu (live).

  Goal on /authority/add-reference:
    কমিশন 0, পরিশোধিত 0, বকেয়া 0

  What this does, in one transaction:
    1) Shows current totals, commission rows, payout rows, and school link dates
    2) Sets School_SignUp_Date = 2026-11-22 on his linked institutions
       so the shared backfill / RecordCommission path will not recreate
       commission for invoices paid before that date
       (rule: PaidOn >= School_SignUp_Date)
    3) Deletes ALL his AAP_Reference_Commission rows
    4) Deletes ALL his AAP_Reference_PaymentRecord payout rows
    5) Shows totals again (should all be 0) and the new signup dates
    6) COMMIT

  Identifies him as ReferenceID = 6 AND phone 01711991223.
  If that pair is not found, nothing is changed.

  Do not set those signup dates back to an older value, and do not run
  FIX-Reference-Commission-Backfill.sql after moving a signup date backward:
  that would bring old commission rows back.

  Future payments on or after 2026-11-22 will still earn commission as usual.

  If the preview looks wrong, change the last statement to ROLLBACK and re-run.
*/

SET NOCOUNT ON;
SET XACT_ABORT ON;

DECLARE @ExpectedId int = 6;
DECLARE @Phone nvarchar(50) = N'01711991223';
DECLARE @Cutoff date = '2026-11-22';

DECLARE @PhoneDigits nvarchar(11) =
    RIGHT(REPLACE(REPLACE(@Phone, N'+88', N''), N' ', N''), 11);

DECLARE @ReferenceID int, @RefName nvarchar(128), @RefPhone nvarchar(50);

SELECT TOP 1
    @ReferenceID = r.ReferenceID,
    @RefName = r.Reference_Name,
    @RefPhone = r.Reference_Phone
FROM dbo.AAP_Reference r
WHERE r.ReferenceID = @ExpectedId
  AND REPLACE(REPLACE(ISNULL(r.Reference_Phone, N''), N'+88', N''), N' ', N'')
      LIKE N'%' + @PhoneDigits;

IF @ReferenceID IS NULL
BEGIN
    SELECT
        N'Aborted: no AAP_Reference row with ReferenceID = 6 and phone 01711991223. Nothing was changed.' AS [Error];

    SELECT
        r.ReferenceID,
        r.Reference_Name,
        r.Reference_Phone
    FROM dbo.AAP_Reference r
    WHERE r.ReferenceID = @ExpectedId
       OR REPLACE(REPLACE(ISNULL(r.Reference_Phone, N''), N'+88', N''), N' ', N'')
          LIKE N'%' + @PhoneDigits
    ORDER BY r.ReferenceID;

    RETURN;
END;

BEGIN TRAN;

-- 1) Before
SELECT
    r.ReferenceID,
    r.Reference_Name,
    r.Reference_Phone,
    CAST(ISNULL((SELECT SUM(rc.Commission_Amount) FROM dbo.AAP_Reference_Commission rc WHERE rc.ReferenceID = r.ReferenceID), 0) AS DECIMAL(18,2)) AS Commission,
    CAST(ISNULL((SELECT SUM(pr.Amount) FROM dbo.AAP_Reference_PaymentRecord pr WHERE pr.ReferenceID = r.ReferenceID), 0) AS DECIMAL(18,2)) AS Paid,
    CAST(
        ISNULL((SELECT SUM(rc.Commission_Amount) FROM dbo.AAP_Reference_Commission rc WHERE rc.ReferenceID = r.ReferenceID), 0)
      - ISNULL((SELECT SUM(pr.Amount) FROM dbo.AAP_Reference_PaymentRecord pr WHERE pr.ReferenceID = r.ReferenceID), 0)
    AS DECIMAL(18,2)) AS Due
FROM dbo.AAP_Reference r
WHERE r.ReferenceID = @ReferenceID;

SELECT
    rc.CommissionID,
    rc.SchoolID,
    s.SchoolName,
    rc.InvoiceID,
    rc.ServiceCharge_Amount,
    rc.Commission_Percentage,
    rc.Commission_Amount,
    rc.Commission_Date
FROM dbo.AAP_Reference_Commission rc
LEFT JOIN dbo.SchoolInfo s ON s.SchoolID = rc.SchoolID
WHERE rc.ReferenceID = @ReferenceID
ORDER BY rc.CommissionID;

SELECT
    pr.ReferencePaymentRecordID,
    pr.Amount,
    pr.PaidDate,
    pr.Paid_By,
    pr.Payment_Method,
    pr.Note,
    pr.InvoiceID,
    pr.Reference_School_ID
FROM dbo.AAP_Reference_PaymentRecord pr
WHERE pr.ReferenceID = @ReferenceID
ORDER BY pr.ReferencePaymentRecordID;

SELECT
    rs.Reference_School_ID,
    rs.SchoolID,
    s.SchoolName,
    rs.Percentage,
    rs.School_SignUp_Date AS SignupDate_Before,
    rs.End_Reference_Date,
    rs.InserDate
FROM dbo.AAP_Reference_School rs
LEFT JOIN dbo.SchoolInfo s ON s.SchoolID = rs.SchoolID
WHERE rs.ReferenceID = @ReferenceID
ORDER BY rs.Reference_School_ID;

-- 2) Cut off old invoices from future backfill (must happen before the deletes)
UPDATE dbo.AAP_Reference_School
SET School_SignUp_Date = @Cutoff
WHERE ReferenceID = @ReferenceID;

SELECT @@ROWCOUNT AS SchoolLinks_SignupUpdatedTo_2026_11_22;

-- 3) Remove commission and payout rows
DELETE FROM dbo.AAP_Reference_Commission
WHERE ReferenceID = @ReferenceID;

SELECT @@ROWCOUNT AS CommissionRowsDeleted;

DELETE FROM dbo.AAP_Reference_PaymentRecord
WHERE ReferenceID = @ReferenceID;

SELECT @@ROWCOUNT AS PayoutRowsDeleted;

-- 4) After — commission, paid and due should all be 0
SELECT
    r.ReferenceID,
    r.Reference_Name,
    r.Reference_Phone,
    CAST(ISNULL((SELECT SUM(rc.Commission_Amount) FROM dbo.AAP_Reference_Commission rc WHERE rc.ReferenceID = r.ReferenceID), 0) AS DECIMAL(18,2)) AS Commission,
    CAST(ISNULL((SELECT SUM(pr.Amount) FROM dbo.AAP_Reference_PaymentRecord pr WHERE pr.ReferenceID = r.ReferenceID), 0) AS DECIMAL(18,2)) AS Paid,
    CAST(
        ISNULL((SELECT SUM(rc.Commission_Amount) FROM dbo.AAP_Reference_Commission rc WHERE rc.ReferenceID = r.ReferenceID), 0)
      - ISNULL((SELECT SUM(pr.Amount) FROM dbo.AAP_Reference_PaymentRecord pr WHERE pr.ReferenceID = r.ReferenceID), 0)
    AS DECIMAL(18,2)) AS Due
FROM dbo.AAP_Reference r
WHERE r.ReferenceID = @ReferenceID;

SELECT
    rs.Reference_School_ID,
    rs.SchoolID,
    s.SchoolName,
    rs.Percentage,
    rs.School_SignUp_Date AS SignupDate_After,
    rs.End_Reference_Date
FROM dbo.AAP_Reference_School rs
LEFT JOIN dbo.SchoolInfo s ON s.SchoolID = rs.SchoolID
WHERE rs.ReferenceID = @ReferenceID
ORDER BY rs.Reference_School_ID;

-- Keep the changes:
COMMIT;
-- To undo instead, comment out COMMIT above and uncomment:
-- ROLLBACK;
