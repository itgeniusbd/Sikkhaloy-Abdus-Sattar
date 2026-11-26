/*==============================================================================
  School 1321, PayOrderID 4813483 only.
  Student ID 2026133 (Imam Hossain, G.M. International School).

  WHY this pay order looks like "0 taka paid" but still cannot be removed from
  the page: Income_PayOrder.PaidAmount is 0, yet one Income_PaymentRecord row
  exists whose PaidAmount is also 0. The Remove Pay Order page now refuses to
  delete any pay order that still has a payment-record row (to protect real
  money history). That 0-taka row is what is blocking 4813483.

  Most likely cause (V2 Payment Collection):
  The clerk ticked this pay order on the same receipt as other real payments,
  but left its paid-amount box at 0. V2 Payment_Collection.aspx posts every
  ticked row, including 0, and the server inserts a PaymentRecord for it.
  The receipt still commits because the OTHER items on it have money.
  (A receipt that is 0 in total is rolled back, so this 0 row almost always
  sits on a receipt that also has real payments.)
  Hybrid CollectAsync already skips PaidAmount <= 0, so this is a V2 behaviour.

  Other possible causes the preview will show:
  - full concession / waiver (Discount = Amount, Status = Paid) plus a 0 record
  - a receipt whose other lines were later unpaid, leaving only this 0 row

  WHAT the DELETE trigger does (Tr_Income_PaymentRecord_DELETE):
  UPDATE Account SET Deleted_Income += PaidAmount
  AccountBalance = (Total_IN + Total_Income + Deleted_Expense)
                 - (Total_OUT + Total_Expense + Deleted_Income)
  For PaidAmount = 0 this adds 0, so the account balance does not change.
  The trigger will still write one Account_Log row ("Deleted Student Payment",
  0 Tk, Balance_Before = Balance_After). That is an audit line only.
  Tr_Income_PayOrder_UPDATE is not involved (this is a DELETE, not an UPDATE).
  There is no DELETE trigger on Income_PayOrder or Income_MoneyReceipt.

  SAFETY:
  - This script never touches any other PayOrderID.
  - It aborts if this order's payment records do not all sum to 0.
  - It aborts if SchoolID is not 1321 or the pay order is missing.
  - A MoneyReceipt is deleted ONLY if, after removing this 0 record, it has
    no remaining payment records AND its TotalAmount is 0.
    If the receipt still has other students' / other pay-orders' records, it
    is left untouched.
  - Default @Commit = 0 rolls everything back. Review the preview and the
    "inside transaction" result sets, then set @Commit = 1 and run again.

  Run this yourself in SSMS against the intended Edu database.
  Do not run it until you have read the preview result sets.
==============================================================================*/

SET NOCOUNT ON;
SET XACT_ABORT ON;

DECLARE @SchoolID   int  = 1321;
DECLARE @PayOrderID int  = 4813483;
DECLARE @Commit     bit  = 0;   -- 0 = preview + ROLLBACK (default). 1 = actually save.

DECLARE @RecSum      float;
DECLARE @RecCount    int;
DECLARE @PaidAmount  float;
DECLARE @Exists      int;
DECLARE @DeletedPR   int;
DECLARE @DeletedPO   int;
DECLARE @DeletedMR   int;
DECLARE @DeletedDisc int;
DECLARE @DeletedLF   int;
DECLARE @DeletedAtt  int;
DECLARE @DeletedTmp  int;

/*------------------------------------------------------------------------------
  1) PREVIEW (read-only). Look at these grids before you change @Commit.
------------------------------------------------------------------------------*/

PRINT '=== 1. The pay order itself ===';
SELECT
    po.PayOrderID,
    s.ID AS StudentCode,
    s.StudentsName,
    po.SchoolID,
    po.PayFor,
    r.Role,
    po.Amount,
    po.Discount,
    po.LateFee,
    po.LateFee_Discount,
    po.PaidAmount,
    po.Receivable_Amount,
    po.Status,
    po.NumberOfPayment,
    po.LastPaidDate,
    po.StartDate,
    po.EndDate,
    po.EducationYearID,
    ey.EducationYear,
    po.StudentID,
    po.StudentClassID
FROM dbo.Income_PayOrder po
LEFT JOIN dbo.Student s          ON s.StudentID = po.StudentID AND s.SchoolID = po.SchoolID
LEFT JOIN dbo.Income_Roles r     ON r.RoleID = po.RoleID
LEFT JOIN dbo.Education_Year ey  ON ey.EducationYearID = po.EducationYearID
WHERE po.PayOrderID = @PayOrderID
  AND po.SchoolID   = @SchoolID;

PRINT '=== 2. Payment record(s) on this pay order ===';
SELECT
    pr.PaymentRecordID,
    pr.PayOrderID,
    pr.PayFor,
    pr.PaidAmount,
    pr.PaidDate,
    pr.MoneyReceiptID,
    pr.AccountID,
    a.AccountName,
    pr.SchoolID,
    pr.EducationYearID,
    pr.StudentID,
    pr.RegistrationID,
    pr.RoleID,
    pr.StudentClassID
FROM dbo.Income_PaymentRecord pr
LEFT JOIN dbo.Account a ON a.AccountID = pr.AccountID
WHERE pr.PayOrderID = @PayOrderID
  AND pr.SchoolID   = @SchoolID;

PRINT '=== 3. Money receipt(s) used by those records, and EVERY payment on the same receipt ===';
SELECT
    mr.MoneyReceiptID,
    mr.MoneyReceipt_SN,
    mr.PrintedReceiptNo,
    mr.TotalAmount AS Receipt_TotalAmount,
    mr.PaidDate,
    mr.CollectionDate,
    mr.PaymentBy,
    mr.StudentID,
    mr.SchoolID,
    sibling.PaymentRecordID,
    sibling.PayOrderID      AS Sibling_PayOrderID,
    sibling.PayFor          AS Sibling_PayFor,
    sibling.PaidAmount      AS Sibling_PaidAmount,
    CASE WHEN sibling.PayOrderID = @PayOrderID THEN 'THIS pay order (will be removed)'
         ELSE 'OTHER pay order (receipt must be kept)' END AS Receipt_Role
FROM dbo.Income_MoneyReceipt mr
INNER JOIN dbo.Income_PaymentRecord target
        ON target.MoneyReceiptID = mr.MoneyReceiptID
       AND target.PayOrderID     = @PayOrderID
       AND target.SchoolID       = @SchoolID
INNER JOIN dbo.Income_PaymentRecord sibling
        ON sibling.MoneyReceiptID = mr.MoneyReceiptID
ORDER BY mr.MoneyReceiptID, sibling.PaymentRecordID;

PRINT '=== 4. How many other payment records remain on each receipt if we remove this pay order ===';
SELECT
    mr.MoneyReceiptID,
    mr.MoneyReceipt_SN,
    mr.TotalAmount,
    COUNT(CASE WHEN pr.PayOrderID = @PayOrderID THEN 1 END) AS Rows_For_This_PayOrder,
    COUNT(CASE WHEN pr.PayOrderID <> @PayOrderID THEN 1 END) AS Other_Rows_On_Receipt,
    ISNULL(SUM(CASE WHEN pr.PayOrderID <> @PayOrderID THEN pr.PaidAmount END), 0) AS Other_Rows_Amount,
    CASE
        WHEN COUNT(CASE WHEN pr.PayOrderID <> @PayOrderID THEN 1 END) > 0
            THEN 'KEEP receipt (other payments exist)'
        WHEN ISNULL(mr.TotalAmount, 0) = 0
            THEN 'DELETE receipt (empty and total is 0)'
        ELSE 'ABORT: receipt would be empty but TotalAmount is not 0'
    END AS Planned_Receipt_Action
FROM dbo.Income_MoneyReceipt mr
INNER JOIN dbo.Income_PaymentRecord pr
        ON pr.MoneyReceiptID = mr.MoneyReceiptID
WHERE mr.MoneyReceiptID IN (
        SELECT MoneyReceiptID
        FROM dbo.Income_PaymentRecord
        WHERE PayOrderID = @PayOrderID
          AND SchoolID   = @SchoolID
          AND MoneyReceiptID IS NOT NULL
    )
GROUP BY mr.MoneyReceiptID, mr.MoneyReceipt_SN, mr.TotalAmount;

PRINT '=== 5. Discount / late-fee / attendance side rows (will be deleted with the pay order) ===';
SELECT 'Income_Discount_Record' AS Src, d.DiscountFeeID AS RowID, d.PayOrderID, d.Reason, d.PreviousAmount, d.PostAmount, d.Date
FROM dbo.Income_Discount_Record d
WHERE d.PayOrderID = @PayOrderID AND (d.SchoolID = @SchoolID OR d.SchoolID IS NULL)
UNION ALL
SELECT 'Income_LateFee_Discount_Record', l.LateFeeDiscountID, l.PayOrderID, l.Reason, l.PreviousAmount, l.PostAmount, l.Date
FROM dbo.Income_LateFee_Discount_Record l
WHERE l.PayOrderID = @PayOrderID AND (l.SchoolID = @SchoolID OR l.SchoolID IS NULL)
UNION ALL
SELECT 'Income_LateFee_Change_Record', c.LateFeeChangeID, c.PayOrderID, NULL, c.PreviousAmount, c.PostAmount, c.Date
FROM dbo.Income_LateFee_Change_Record c
WHERE c.PayOrderID = @PayOrderID AND (c.SchoolID = @SchoolID OR c.SchoolID IS NULL);

IF OBJECT_ID(N'dbo.Attendance_Monthly_Report', N'U') IS NOT NULL
BEGIN
    SELECT 'Attendance_Monthly_Report' AS Src, Monthly_ReportID, PayOrderID, MonthName, FineAmount, MonthStartDate, MonthEndDate
    FROM dbo.Attendance_Monthly_Report
    WHERE PayOrderID = @PayOrderID AND SchoolID = @SchoolID;
END

IF OBJECT_ID(N'dbo.Temp_Online_PaymentRecord', N'U') IS NOT NULL
BEGIN
    SELECT 'Temp_Online_PaymentRecord' AS Src, PaymentRecordID, PayOrderID, PaidAmount, PaidDate, PayFor
    FROM dbo.Temp_Online_PaymentRecord
    WHERE PayOrderID = @PayOrderID;
END

PRINT '=== 6. Existing Account_Log lines for the receipt(s) of this 0 record (read-only, not deleted) ===';
SELECT al.AccountLogID, al.AccountID, al.Amount, al.Add_Subtraction, al.MainCategory,
       al.Pay_For, al.Details, al.Balance_Before, al.Balance_After, al.Activity_Date, al.Insert_Date, al.Insert_Up_De
FROM dbo.Account_Log al
WHERE al.SchoolID = @SchoolID
  AND al.AccountID IN (
        SELECT pr.AccountID
        FROM dbo.Income_PaymentRecord pr
        WHERE pr.PayOrderID = @PayOrderID AND pr.SchoolID = @SchoolID AND pr.AccountID IS NOT NULL
    )
  AND EXISTS (
        SELECT 1
        FROM dbo.Income_PaymentRecord pr
        INNER JOIN dbo.Income_MoneyReceipt mr ON mr.MoneyReceiptID = pr.MoneyReceiptID
        WHERE pr.PayOrderID = @PayOrderID
          AND pr.SchoolID   = @SchoolID
          AND (
                al.Details LIKE N'%' + CAST(mr.MoneyReceipt_SN AS nvarchar(20)) + N'%'
             OR al.Pay_For = pr.PayFor
          )
    )
ORDER BY al.AccountLogID;

/*------------------------------------------------------------------------------
  2) GUARD VALUES
------------------------------------------------------------------------------*/
SELECT
    @Exists     = COUNT(*),
    @PaidAmount = MAX(po.PaidAmount)
FROM dbo.Income_PayOrder po
WHERE po.PayOrderID = @PayOrderID
  AND po.SchoolID   = @SchoolID;

SELECT
    @RecCount = COUNT(*),
    @RecSum   = ISNULL(SUM(pr.PaidAmount), 0)
FROM dbo.Income_PaymentRecord pr
WHERE pr.PayOrderID = @PayOrderID
  AND pr.SchoolID   = @SchoolID;

/*------------------------------------------------------------------------------
  3) DELETE inside a transaction. Default is ROLLBACK.
------------------------------------------------------------------------------*/
BEGIN TRY
    BEGIN TRANSACTION;

    IF (@Exists IS NULL OR @Exists = 0)
        THROW 50001, N'Pay order 4813483 was not found for SchoolID 1321. Nothing deleted.', 1;

    IF (@PaidAmount IS NULL OR @PaidAmount > 0)
        THROW 50002, N'Pay order PaidAmount is not 0. Refusing to delete. Nothing deleted.', 1;

    IF (@RecSum IS NULL OR @RecSum <> 0)
        THROW 50003, N'Payment records on this pay order do not sum to 0. Refusing to delete real money. Nothing deleted.', 1;

    IF EXISTS (
        SELECT 1
        FROM dbo.Income_PaymentRecord
        WHERE PayOrderID = @PayOrderID
          AND SchoolID   = @SchoolID
          AND ISNULL(PaidAmount, 0) <> 0
    )
        THROW 50004, N'A non-zero payment record exists on this pay order. Refusing to delete. Nothing deleted.', 1;

    /* Receipt would be empty but still shows a non-zero total — inconsistent, stop. */
    IF EXISTS (
        SELECT 1
        FROM dbo.Income_MoneyReceipt mr
        WHERE mr.MoneyReceiptID IN (
                SELECT MoneyReceiptID
                FROM dbo.Income_PaymentRecord
                WHERE PayOrderID = @PayOrderID
                  AND SchoolID   = @SchoolID
                  AND MoneyReceiptID IS NOT NULL
            )
          AND ISNULL(mr.TotalAmount, 0) <> 0
          AND NOT EXISTS (
                SELECT 1
                FROM dbo.Income_PaymentRecord o
                WHERE o.MoneyReceiptID = mr.MoneyReceiptID
                  AND NOT (o.PayOrderID = @PayOrderID AND o.SchoolID = @SchoolID)
            )
    )
        THROW 50005, N'A money receipt would become empty but its TotalAmount is not 0. Aborting so the receipt is not deleted wrongly.', 1;

    /* Side rows (same as the app helper, plus late-fee history that would otherwise be orphaned). */
    DELETE FROM dbo.Income_Discount_Record
    WHERE PayOrderID = @PayOrderID
      AND (SchoolID = @SchoolID OR SchoolID IS NULL);
    SET @DeletedDisc = @@ROWCOUNT;

    DELETE FROM dbo.Income_LateFee_Discount_Record
    WHERE PayOrderID = @PayOrderID
      AND (SchoolID = @SchoolID OR SchoolID IS NULL);

    DELETE FROM dbo.Income_LateFee_Change_Record
    WHERE PayOrderID = @PayOrderID
      AND (SchoolID = @SchoolID OR SchoolID IS NULL);
    SET @DeletedLF = @@ROWCOUNT;  /* last statement only; fine as a combined hint */

    IF OBJECT_ID(N'dbo.Attendance_Monthly_Report', N'U') IS NOT NULL
    BEGIN
        DELETE FROM dbo.Attendance_Monthly_Report
        WHERE PayOrderID = @PayOrderID AND SchoolID = @SchoolID;
        SET @DeletedAtt = @@ROWCOUNT;
    END
    ELSE
        SET @DeletedAtt = 0;

    IF OBJECT_ID(N'dbo.Temp_Online_PaymentRecord', N'U') IS NOT NULL
    BEGIN
        DELETE FROM dbo.Temp_Online_PaymentRecord
        WHERE PayOrderID = @PayOrderID;
        SET @DeletedTmp = @@ROWCOUNT;
    END
    ELSE
        SET @DeletedTmp = 0;

    /* Remember receipts before the payment rows disappear. */
    DECLARE @Receipts TABLE (MoneyReceiptID int PRIMARY KEY);
    INSERT INTO @Receipts (MoneyReceiptID)
    SELECT DISTINCT MoneyReceiptID
    FROM dbo.Income_PaymentRecord
    WHERE PayOrderID = @PayOrderID
      AND SchoolID   = @SchoolID
      AND MoneyReceiptID IS NOT NULL;

    /* 0-taka payment record(s) only. The DELETE trigger runs here:
       Deleted_Income += 0, so AccountBalance does not change.
       One Account_Log row of 0 Tk is written (rolled back if @Commit = 0). */
    DELETE FROM dbo.Income_PaymentRecord
    WHERE PayOrderID = @PayOrderID
      AND SchoolID   = @SchoolID
      AND ISNULL(PaidAmount, 0) = 0;
    SET @DeletedPR = @@ROWCOUNT;

    /* Empty, zero-total receipts only. */
    DELETE mr
    FROM dbo.Income_MoneyReceipt mr
    INNER JOIN @Receipts r ON r.MoneyReceiptID = mr.MoneyReceiptID
    WHERE ISNULL(mr.TotalAmount, 0) = 0
      AND NOT EXISTS (
            SELECT 1
            FROM dbo.Income_PaymentRecord pr
            WHERE pr.MoneyReceiptID = mr.MoneyReceiptID
        );
    SET @DeletedMR = @@ROWCOUNT;

    /* Final guard: still no payment records, still unpaid, right school. */
    IF EXISTS (
        SELECT 1 FROM dbo.Income_PaymentRecord
        WHERE PayOrderID = @PayOrderID AND SchoolID = @SchoolID
    )
        THROW 50006, N'A payment record is still attached. Pay order was not deleted.', 1;

    DELETE FROM dbo.Income_PayOrder
    WHERE PayOrderID = @PayOrderID
      AND SchoolID   = @SchoolID
      AND PaidAmount <= 0
      AND NOT EXISTS (
            SELECT 1 FROM dbo.Income_PaymentRecord pr WHERE pr.PayOrderID = Income_PayOrder.PayOrderID
        );
    SET @DeletedPO = @@ROWCOUNT;

    IF (@DeletedPO <> 1)
        THROW 50007, N'Pay order was not deleted (row count was not 1). Transaction will roll back.', 1;

    PRINT '=== 7. Inside the transaction: what remains (should be empty for this pay order) ===';
    SELECT 'Income_PayOrder' AS Src, COUNT(*) AS RowsLeft
    FROM dbo.Income_PayOrder WHERE PayOrderID = @PayOrderID AND SchoolID = @SchoolID
    UNION ALL
    SELECT 'Income_PaymentRecord', COUNT(*)
    FROM dbo.Income_PaymentRecord WHERE PayOrderID = @PayOrderID AND SchoolID = @SchoolID;

    SELECT
        @DeletedPO   AS PayOrder_Deleted,
        @DeletedPR   AS PaymentRecords_Deleted,
        @DeletedMR   AS EmptyZeroReceipts_Deleted,
        @DeletedDisc AS DiscountRows_Deleted,
        @DeletedAtt  AS AttendanceFineRows_Deleted,
        @DeletedTmp  AS TempOnlineRows_Deleted,
        @RecCount    AS PaymentRecords_SeenInPreview;

    IF (@Commit = 1)
    BEGIN
        COMMIT TRANSACTION;
        PRINT N'COMMITTED. Pay order 4813483 has been deleted for school 1321.';
    END
    ELSE
    BEGIN
        ROLLBACK TRANSACTION;
        PRINT N'ROLLED BACK. Nothing was saved.';
        PRINT N'To actually delete, change the line  DECLARE @Commit bit = 0;  to  DECLARE @Commit bit = 1;  and run the script again.';
    END
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0
        ROLLBACK TRANSACTION;

    PRINT N'ERROR: ' + ERROR_MESSAGE();
    PRINT N'Transaction rolled back. Nothing was saved.';

    SELECT
        ERROR_NUMBER()  AS ErrorNumber,
        ERROR_LINE()    AS ErrorLine,
        ERROR_MESSAGE() AS ErrorMessage;
END CATCH;
