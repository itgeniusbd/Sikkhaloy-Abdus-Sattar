/*
  READ ONLY — Musa Khan referral commission diagnostic
  Database: Edu (live). This script changes nothing.

  Referrer phone: 01986125743 (change @Phone if needed)

  How to read the result sets:
    1) Referrer totals: stored commission vs expected (service-charge after linkage)
    2) Linked institutions
    3) Every paid invoice/payment: amount, date, method, category, whether
       commission was counted, expected amount, and a reason if skipped
    4) Reason totals — this is where the missing 1,125 should show up
       (MISSING_ROW / OTHER_CATEGORY / BEFORE_SIGNUP / etc.)

  Commission rules (same as the Hybrid fix):
    - Categories: 'Service Charge', 'Due Service Charge', 'Service Charge 2nd school'
    - Invoice must be fully paid
    - Base = TotalAmount - Discount
    - Paid date on or after School_SignUp_Date and on or before End_Reference_Date
    - One commission row per invoice
*/

SET NOCOUNT ON;
SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;

DECLARE @Phone nvarchar(50) = N'01986125743';

DECLARE @ReferenceID int, @RefName nvarchar(200), @RefPhone nvarchar(50);
SELECT TOP 1
    @ReferenceID = r.ReferenceID,
    @RefName = r.ReferenceName,
    @RefPhone = r.Phone
FROM dbo.AAP_Reference r
WHERE REPLACE(REPLACE(ISNULL(r.Phone, N''), N'+88', N''), N' ', N'')
      LIKE N'%' + RIGHT(REPLACE(REPLACE(@Phone, N'+88', N''), N' ', N''), 11);

IF @ReferenceID IS NULL
BEGIN
    SELECT N'Referrer not found for phone ' + @Phone AS [Error];
    RETURN;
END;

;WITH pay AS (
    SELECT
        i.InvoiceID,
        i.SchoolID,
        CAST(i.TotalAmount - ISNULL(i.Discount, 0) AS DECIMAL(18,2)) AS BaseAmt,
        CAST(i.TotalAmount AS DECIMAL(18,2)) AS TotalAmount,
        CAST(ISNULL(i.Discount, 0) AS DECIMAL(18,2)) AS Discount,
        CAST(ISNULL(i.PaidAmount, 0) AS DECIMAL(18,2)) AS PaidAmount,
        CAST(COALESCE(
            (SELECT MAX(pr.PaidDate) FROM dbo.AAP_Invoice_Payment_Record pr WHERE pr.InvoiceID = i.InvoiceID),
            i.LastPaidDate,
            i.IssuDate,
            GETDATE()
        ) AS date) AS PaidOn,
        ISNULL(cat.InvoiceCategory, N'(none)') AS InvoiceCategory,
        i.Invoice_SN,
        i.Invoice_For,
        i.MonthName,
        CAST(i.IssuDate AS date) AS IssueDate,
        CASE
            WHEN i.IsPaid = 1 OR ISNULL(i.PaidAmount, 0) >= i.TotalAmount - ISNULL(i.Discount, 0)
            THEN 1 ELSE 0
        END AS IsFullyPaid
    FROM dbo.AAP_Invoice i
    LEFT JOIN dbo.AAP_Invoice_Category cat ON i.InvoiceCategoryID = cat.InvoiceCategoryID
),
link AS (
    SELECT
        rs.Reference_School_ID,
        rs.SchoolID,
        rs.ReferenceID,
        rs.Percentage,
        CAST(rs.School_SignUp_Date AS date) AS School_SignUp_Date,
        CAST(rs.End_Reference_Date AS date) AS End_Reference_Date,
        CAST(rs.InserDate AS date) AS InserDate
    FROM dbo.AAP_Reference_School rs
    WHERE rs.ReferenceID = @ReferenceID
),
method AS (
    SELECT
        pr.InvoiceID,
        MAX(pr.PaidDate) AS LastPayDate,
        SUM(pr.Amount) AS PaymentSum,
        MAX(r.Payment_Method) AS Payment_Method,
        MAX(r.Collected_By) AS Collected_By,
        MAX(r.InvoiceReceipt_SN) AS Receipt_SN
    FROM dbo.AAP_Invoice_Payment_Record pr
    LEFT JOIN dbo.AAP_Invoice_Receipt r ON r.InvoiceReceiptID = pr.InvoiceReceiptID
    GROUP BY pr.InvoiceID
),
online AS (
    SELECT SchoolID, MAX(SP_Method) AS SP_Method, COUNT(*) AS OnlineCount, SUM(Amount) AS OnlineAmount
    FROM dbo.AAP_Invoice_OnlinePayment
    GROUP BY SchoolID
),
rows AS (
    SELECT
        l.SchoolID,
        s.SchoolName,
        l.Percentage,
        l.School_SignUp_Date,
        l.End_Reference_Date,
        l.InserDate,
        p.InvoiceID,
        p.Invoice_SN,
        p.Invoice_For,
        p.MonthName,
        p.InvoiceCategory,
        p.IssueDate,
        p.PaidOn,
        p.TotalAmount,
        p.Discount,
        p.PaidAmount,
        p.BaseAmt,
        p.IsFullyPaid,
        m.Payment_Method,
        m.Collected_By,
        m.Receipt_SN,
        m.PaymentSum,
        rc.CommissionID,
        rc.Commission_Amount AS StoredCommission,
        rc.ServiceCharge_Amount AS StoredBase,
        rc.Commission_Date AS StoredCommissionDate,
        CASE
            WHEN p.InvoiceCategory IN (N'Service Charge', N'Due Service Charge', N'Service Charge 2nd school')
            THEN 1 ELSE 0
        END AS IsServiceCategory,
        CASE
            WHEN p.InvoiceCategory IN (N'Service Charge', N'Due Service Charge', N'Service Charge 2nd school')
             AND p.IsFullyPaid = 1
             AND p.BaseAmt > 0
             AND l.Percentage IS NOT NULL AND l.Percentage > 0
             AND (l.School_SignUp_Date IS NULL OR p.PaidOn >= l.School_SignUp_Date)
             AND (l.End_Reference_Date IS NULL OR p.PaidOn <= l.End_Reference_Date)
            THEN CAST(ROUND(p.BaseAmt * l.Percentage / 100.0, 2) AS DECIMAL(18,2))
            ELSE CAST(0 AS DECIMAL(18,2))
        END AS ExpectedCommission,
        CASE
            WHEN rc.CommissionID IS NOT NULL THEN N'COUNTED'
            WHEN p.IsFullyPaid = 0 THEN N'UNPAID'
            WHEN p.InvoiceCategory NOT IN (N'Service Charge', N'Due Service Charge', N'Service Charge 2nd school')
                THEN N'OTHER_CATEGORY'
            WHEN l.Percentage IS NULL OR l.Percentage <= 0 THEN N'NO_PERCENT'
            WHEN l.School_SignUp_Date IS NOT NULL AND p.PaidOn < l.School_SignUp_Date THEN N'BEFORE_SIGNUP'
            WHEN l.End_Reference_Date IS NOT NULL AND p.PaidOn > l.End_Reference_Date THEN N'AFTER_EXPIRY'
            WHEN p.BaseAmt <= 0 THEN N'ZERO_BASE'
            ELSE N'MISSING_ROW'
        END AS Reason
    FROM link l
    INNER JOIN dbo.SchoolInfo s ON s.SchoolID = l.SchoolID
    INNER JOIN pay p ON p.SchoolID = l.SchoolID
    LEFT JOIN method m ON m.InvoiceID = p.InvoiceID
    LEFT JOIN dbo.AAP_Reference_Commission rc
        ON rc.InvoiceID = p.InvoiceID AND rc.ReferenceID = l.ReferenceID
    WHERE ISNULL(p.PaidAmount, 0) > 0 OR p.IsFullyPaid = 1 OR rc.CommissionID IS NOT NULL
)
-- 1) Referrer totals
SELECT
    @ReferenceID AS ReferenceID,
    @RefName AS ReferrerName,
    @RefPhone AS Phone,
    CAST(ISNULL((SELECT SUM(rc.Commission_Amount) FROM dbo.AAP_Reference_Commission rc WHERE rc.ReferenceID = @ReferenceID), 0) AS DECIMAL(18,2)) AS StoredCommission,
    CAST(ISNULL((SELECT SUM(pr.Amount) FROM dbo.AAP_Reference_PaymentRecord pr WHERE pr.ReferenceID = @ReferenceID), 0) AS DECIMAL(18,2)) AS PaidOut,
    CAST(ISNULL((SELECT SUM(ExpectedCommission) FROM rows), 0) AS DECIMAL(18,2)) AS ExpectedAfterLinkage,
    CAST(ISNULL((SELECT SUM(ExpectedCommission) FROM rows), 0)
        - ISNULL((SELECT SUM(rc.Commission_Amount) FROM dbo.AAP_Reference_Commission rc WHERE rc.ReferenceID = @ReferenceID), 0)
        AS DECIMAL(18,2)) AS Gap_ExpectedMinusStored,
    5822.00 AS UserExpected,
    4697.00 AS UserSawStored,
    1125.00 AS UserMissing;

-- 2) Institutions
SELECT
    l.SchoolID,
    s.SchoolName,
    l.Percentage,
    l.School_SignUp_Date,
    l.End_Reference_Date,
    l.InserDate,
    CAST(ISNULL((SELECT SUM(rc.Commission_Amount) FROM dbo.AAP_Reference_Commission rc WHERE rc.Reference_School_ID = l.Reference_School_ID), 0) AS DECIMAL(18,2)) AS StoredCommission,
    CAST(ISNULL((SELECT SUM(r.ExpectedCommission) FROM rows r WHERE r.SchoolID = l.SchoolID), 0) AS DECIMAL(18,2)) AS ExpectedCommission,
    (SELECT COUNT(*) FROM rows r WHERE r.SchoolID = l.SchoolID AND r.Reason = N'MISSING_ROW') AS MissingRows
FROM link l
INNER JOIN dbo.SchoolInfo s ON s.SchoolID = l.SchoolID
ORDER BY s.SchoolName;

-- 3) Invoice / payment detail
SELECT
    SchoolID,
    SchoolName,
    InvoiceID,
    Invoice_SN,
    Invoice_For,
    MonthName,
    InvoiceCategory,
    IssueDate,
    PaidOn,
    Payment_Method,
    Collected_By,
    Receipt_SN,
    TotalAmount,
    Discount,
    PaidAmount,
    BaseAmt,
    Percentage,
    ExpectedCommission,
    StoredCommission,
    Reason
FROM rows
ORDER BY SchoolName, PaidOn, InvoiceID;

-- 4) Totals by reason — the missing 1,125 should appear here
SELECT
    Reason,
    COUNT(*) AS InvoiceCount,
    CAST(SUM(BaseAmt) AS DECIMAL(18,2)) AS BaseTotal,
    CAST(SUM(ExpectedCommission) AS DECIMAL(18,2)) AS ExpectedCommission,
    CAST(SUM(ISNULL(StoredCommission, 0)) AS DECIMAL(18,2)) AS StoredCommission
FROM rows
GROUP BY Reason
ORDER BY Reason;
