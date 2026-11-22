/*
  FIX — Backfill missing referrer commission (ALL referrers, idempotent)
  Database: Edu (live). Run after reviewing READ-Musa-Khan-Commission.sql.

  AAP_Reference columns: Reference_Name, Reference_Phone (not Name/Phone).

  Inserts one AAP_Reference_Commission row per paid Service Charge invoice
  that is missing a row, when the payment date is inside the school’s
  referral window (School_SignUp_Date .. End_Reference_Date).

  Categories (same as the invoice payment report and the Hybrid code fix):
    'Service Charge', 'Due Service Charge', 'Service Charge 2nd school'

  Base amount = TotalAmount - Discount.
  Does not change existing commission rows.
  Does not pay out anything (পরিশোধিত stays as it is).

  Safe to run more than once: INSERT is guarded by NOT EXISTS (InvoiceID).

  Adds AAP_Reference_School.CommissionSettled if the column is missing, then
  skips links where CommissionSettled = 1 (settled / নিষ্পন্ন). Do not use this
  to re-open those links. Run FIX-Arifuzzaman-Zero.sql first if that settle
  has not been applied yet.

  The script runs inside a transaction and COMMITs at the end.
  If the preview looks wrong, change the last line to ROLLBACK and re-run.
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

BEGIN TRAN;

IF OBJECT_ID('tempdb..#inserted') IS NOT NULL DROP TABLE #inserted;
CREATE TABLE #inserted (
    CommissionID          int,
    ReferenceID           int,
    Reference_School_ID   int,
    InvoiceID             int,
    SchoolID              int,
    Commission_Amount     decimal(18,2),
    Commission_Percentage float,
    ServiceCharge_Amount  decimal(18,2),
    Commission_Date       date
);

INSERT INTO dbo.AAP_Reference_Commission
    (ReferenceID, Reference_School_ID, InvoiceID, SchoolID,
     Commission_Amount, Commission_Percentage, ServiceCharge_Amount, Commission_Date)
OUTPUT
    inserted.CommissionID,
    inserted.ReferenceID,
    inserted.Reference_School_ID,
    inserted.InvoiceID,
    inserted.SchoolID,
    inserted.Commission_Amount,
    inserted.Commission_Percentage,
    inserted.ServiceCharge_Amount,
    inserted.Commission_Date
INTO #inserted
SELECT
    p.ReferenceID,
    p.Reference_School_ID,
    p.InvoiceID,
    p.SchoolID,
    CAST(p.BaseAmt * p.Percentage / 100.0 AS DECIMAL(18,2)),
    p.Percentage,
    p.BaseAmt,
    p.PaidOn
FROM (
    SELECT
        d.InvoiceID,
        d.SchoolID,
        d.BaseAmt,
        d.PaidOn,
        rs.ReferenceID,
        rs.Reference_School_ID,
        rs.Percentage,
        ROW_NUMBER() OVER (
            PARTITION BY d.InvoiceID
            ORDER BY rs.School_SignUp_Date DESC, rs.Reference_School_ID DESC
        ) AS rn
    FROM (
        SELECT
            i.InvoiceID,
            i.SchoolID,
            CAST(i.TotalAmount - ISNULL(i.Discount, 0) AS DECIMAL(18,2)) AS BaseAmt,
            CAST(COALESCE(
                (SELECT MAX(pr.PaidDate) FROM dbo.AAP_Invoice_Payment_Record pr WHERE pr.InvoiceID = i.InvoiceID),
                i.LastPaidDate,
                i.IssuDate,
                GETDATE()
            ) AS date) AS PaidOn
        FROM dbo.AAP_Invoice i
        INNER JOIN dbo.AAP_Invoice_Category cat ON i.InvoiceCategoryID = cat.InvoiceCategoryID
            AND cat.InvoiceCategory IN (N'Service Charge', N'Due Service Charge', N'Service Charge 2nd school')
        WHERE NOT EXISTS (
                SELECT 1 FROM dbo.AAP_Reference_Commission c WHERE c.InvoiceID = i.InvoiceID
            )
          AND (
                i.IsPaid = 1
                OR ISNULL(i.PaidAmount, 0) >= i.TotalAmount - ISNULL(i.Discount, 0)
              )
          AND i.TotalAmount - ISNULL(i.Discount, 0) > 0
    ) d
    INNER JOIN dbo.AAP_Reference_School rs ON rs.SchoolID = d.SchoolID
        AND rs.Percentage IS NOT NULL
        AND rs.Percentage > 0
        AND (rs.School_SignUp_Date IS NULL OR d.PaidOn >= rs.School_SignUp_Date)
        AND (rs.End_Reference_Date IS NULL OR d.PaidOn <= rs.End_Reference_Date)
        AND ISNULL(rs.CommissionSettled, 0) = 0
) p
WHERE p.rn = 1;

-- Preview of rows just inserted
SELECT
    i.CommissionID,
    i.ReferenceID,
    r.Reference_Name,
    i.SchoolID,
    s.SchoolName,
    i.InvoiceID,
    inv.Invoice_SN,
    cat.InvoiceCategory,
    i.ServiceCharge_Amount,
    i.Commission_Percentage,
    i.Commission_Amount,
    i.Commission_Date
FROM #inserted i
LEFT JOIN dbo.AAP_Reference r ON r.ReferenceID = i.ReferenceID
LEFT JOIN dbo.SchoolInfo s ON s.SchoolID = i.SchoolID
LEFT JOIN dbo.AAP_Invoice inv ON inv.InvoiceID = i.InvoiceID
LEFT JOIN dbo.AAP_Invoice_Category cat ON cat.InvoiceCategoryID = inv.InvoiceCategoryID
ORDER BY r.Reference_Name, s.SchoolName, i.InvoiceID;

-- Totals, plus Musa Khan (01986125743) after this backfill
SELECT
    COUNT(*) AS RowsInserted,
    CAST(ISNULL(SUM(Commission_Amount), 0) AS DECIMAL(18,2)) AS CommissionInserted
FROM #inserted;

SELECT
    r.ReferenceID,
    r.Reference_Name,
    r.Reference_Phone,
    CAST(ISNULL((SELECT SUM(rc.Commission_Amount) FROM dbo.AAP_Reference_Commission rc WHERE rc.ReferenceID = r.ReferenceID), 0) AS DECIMAL(18,2)) AS StoredCommissionNow
FROM dbo.AAP_Reference r
WHERE REPLACE(REPLACE(ISNULL(r.Reference_Phone, N''), N'+88', N''), N' ', N'')
      LIKE N'%' + N'01986125743';

-- Keep the new rows:
COMMIT;
-- To undo instead, comment out COMMIT above and uncomment:
-- ROLLBACK;
