/* =====================================================================================================
   Offline_Payment_Mismatch_Check.sql                       READ-ONLY  (SELECT statements only)
   -----------------------------------------------------------------------------------------------------
   Purpose
     Finds fee receipts collected offline on the desktop app (outbox -> api/sync/accounts/collect) that
     did not land fully on the server, pay orders that were collected twice (online + offline, or two
     collectors), and cash log (Account_Log) entries that do not match the payment rows.

   Safe to run on LIVE
     * Only SELECTs against real tables - no INSERT / UPDATE / DELETE / MERGE / procedure calls.
     * Results are staged with SELECT ... INTO #temp tables (tempdb, gone when the window closes).
     * S5 uses sp_executesql only to run a SELECT when that table exists.
     * Needs SQL Server 2017+ (STRING_AGG, CONCAT_WS).
     * SET LOCK_TIMEOUT so it never waits long behind fee collection.
     * A login with db_datareader is enough.

   How to run
     1. SSMS -> connect to the LIVE Edu database (read-only login is fine).
     2. Edit the parameters below (@SchoolID, @From, @To, optional filters).
     3. Execute (F5). Each result grid has a "Section" column - read them in order:
          S0  Summary (counts per check)
          S1  Receipts with NO payment rows / partial rows / TotalAmount <> payment rows / cash log mismatch /
              the same receipt number used twice
          S2  Cash log (Account_Log 'Student Payment') entries whose receipt is missing or has no payment rows
              (net of 'Deleted Student Payment', so properly deleted receipts are not listed)
          S3  Payment rows with no receipt (orphans)
          S4  Duplicate collection: pay orders over-paid, PaidAmount <> payment rows, or collected
              on more than one receipt inside the date range
          S5  Online gateway rows (Temp_Online_PaymentRecord) on the same pay orders
          S6  Receipts by education year (a stale desktop session can stamp an old year)
          S7  Cash account reconciliation for the range (payment rows vs Account_Log)
          S8  Sync bursts: many receipts by one collector in the same minute (offline queue flush)
     Every row shows Student ID, name, class/roll, receipt no, amount, collector and time.
     Offline receipts that were sent with no back-date get PaidDate = the time they were SYNCED,
     not the time they were collected. CollectionDate = server insert time (NULL on old receipts).
   ===================================================================================================== */
SET NOCOUNT ON;
SET LOCK_TIMEOUT 15000;
SET TRANSACTION ISOLATION LEVEL READ COMMITTED;

DECLARE @SchoolID       int           = 1144;
DECLARE @From           date          = '2026-10-08';
DECLARE @To             date          = '2026-10-08';
DECLARE @CollectorRegID int           = NULL;   -- optional: only this collector's receipts (RegistrationID)
DECLARE @StudentCode    nvarchar(50)  = NULL;   -- optional: only this Student ID (Student.ID)

DECLARE @FromDt datetime = CAST(@From AS datetime);
DECLARE @ToNext datetime = DATEADD(DAY, 1, CAST(@To AS datetime));
DECLARE @Eps    float    = 0.009;

IF OBJECT_ID('tempdb..#r')    IS NOT NULL DROP TABLE #r;
IF OBJECT_ID('tempdb..#p')    IS NOT NULL DROP TABLE #p;
IF OBJECT_ID('tempdb..#rs')   IS NOT NULL DROP TABLE #rs;
IF OBJECT_ID('tempdb..#log')  IS NOT NULL DROP TABLE #log;
IF OBJECT_ID('tempdb..#ls')   IS NOT NULL DROP TABLE #ls;
IF OBJECT_ID('tempdb..#sn')   IS NOT NULL DROP TABLE #sn;
IF OBJECT_ID('tempdb..#po')   IS NOT NULL DROP TABLE #po;
IF OBJECT_ID('tempdb..#pa')   IS NOT NULL DROP TABLE #pa;
IF OBJECT_ID('tempdb..#reg')  IS NOT NULL DROP TABLE #reg;
IF OBJECT_ID('tempdb..#who')  IS NOT NULL DROP TABLE #who;
IF OBJECT_ID('tempdb..#stu')  IS NOT NULL DROP TABLE #stu;

/* ---------- receipts in range (by paid time OR server insert time) ---------- */
SELECT mr.MoneyReceiptID, mr.MoneyReceipt_SN, mr.PrintedReceiptNo, mr.StudentID, mr.StudentClassID,
       mr.RegistrationID, mr.EducationYearID, mr.PaidDate, mr.CollectionDate, mr.PaymentBy,
       TotalAmount = CAST(ISNULL(mr.TotalAmount, 0) AS float)
INTO #r
FROM dbo.Income_MoneyReceipt AS mr
WHERE mr.SchoolID = @SchoolID
  AND ((mr.PaidDate >= @FromDt AND mr.PaidDate < @ToNext)
    OR (mr.CollectionDate >= @FromDt AND mr.CollectionDate < @ToNext))
  AND (@CollectorRegID IS NULL OR mr.RegistrationID = @CollectorRegID)
  AND (@StudentCode IS NULL OR EXISTS (SELECT 1 FROM dbo.Student AS s
                                       WHERE s.StudentID = mr.StudentID AND s.ID = @StudentCode));
CREATE CLUSTERED INDEX cx ON #r (MoneyReceiptID);

/* ---------- payment rows: of those receipts + any paid in range ---------- */
SELECT pr.PaymentRecordID, pr.StudentID, pr.StudentClassID, pr.RegistrationID, pr.EducationYearID, pr.RoleID,
       pr.PayOrderID, PaidAmount = CAST(ISNULL(pr.PaidAmount, 0) AS float), pr.PayFor, pr.PaidDate,
       pr.MoneyReceiptID, pr.AccountID
INTO #p
FROM dbo.Income_PaymentRecord AS pr
WHERE pr.SchoolID = @SchoolID
  AND pr.MoneyReceiptID IN (SELECT MoneyReceiptID FROM #r)
UNION
SELECT pr.PaymentRecordID, pr.StudentID, pr.StudentClassID, pr.RegistrationID, pr.EducationYearID, pr.RoleID,
       pr.PayOrderID, CAST(ISNULL(pr.PaidAmount, 0) AS float), pr.PayFor, pr.PaidDate,
       pr.MoneyReceiptID, pr.AccountID
FROM dbo.Income_PaymentRecord AS pr
WHERE pr.SchoolID = @SchoolID
  AND pr.PaidDate >= @FromDt AND pr.PaidDate < @ToNext
  AND (@CollectorRegID IS NULL OR pr.RegistrationID = @CollectorRegID)
  AND (@StudentCode IS NULL OR EXISTS (SELECT 1 FROM dbo.Student AS s
                                       WHERE s.StudentID = pr.StudentID AND s.ID = @StudentCode));

SELECT r.MoneyReceiptID,
       PayRows      = COUNT(p.PaymentRecordID),
       PayTotal     = ISNULL(SUM(p.PaidAmount), 0),
       CashTotal    = ISNULL(SUM(CASE WHEN p.AccountID IS NOT NULL THEN p.PaidAmount END), 0),
       NoAccountRows = SUM(CASE WHEN p.PaymentRecordID IS NOT NULL AND p.AccountID IS NULL THEN 1 ELSE 0 END),
       PayOrders    = COUNT(DISTINCT p.PayOrderID)
INTO #rs
FROM #r AS r
LEFT JOIN #p AS p ON p.MoneyReceiptID = r.MoneyReceiptID
GROUP BY r.MoneyReceiptID;

/* ---------- cash log entries (written by Tr_Income_PaymentRecord_INSERT / _DELETE) ---------- */
SELECT al.AccountLogID, al.AccountID, al.RegistrationID, al.EducationYearID,
       Amount = CAST(ISNULL(al.Amount, 0) AS float), al.Add_Subtraction, al.MainCategory, al.Details,
       al.Insert_Date, al.Insert_Time, al.Activity_Date, al.Balance_Before, al.Balance_After,
       ReceiptSN = TRY_CAST(LTRIM(RTRIM(CASE WHEN al.Details LIKE N'Receipt No: %'
                     THEN SUBSTRING(al.Details, 13, CHARINDEX(N'.', al.Details + N'.', 13) - 13) END)) AS int)
INTO #log
FROM dbo.Account_Log AS al
WHERE al.SchoolID = @SchoolID
  AND al.MainCategory IN (N'Student Payment', N'Deleted Student Payment')
  AND ((al.Insert_Date >= @From AND al.Insert_Date <= @To)
    OR (al.Activity_Date >= @From AND al.Activity_Date <= @To))
  AND (@CollectorRegID IS NULL OR al.RegistrationID = @CollectorRegID);

SELECT ReceiptSN,
       LogAdd   = SUM(CASE WHEN Add_Subtraction = N'Add' THEN Amount ELSE 0 END),
       LogSub   = SUM(CASE WHEN Add_Subtraction <> N'Add' THEN Amount ELSE 0 END),
       LogRows  = COUNT(*)
INTO #ls
FROM #log
WHERE ReceiptSN IS NOT NULL
GROUP BY ReceiptSN;

/* per receipt NUMBER: how many receipts carry it and how much cash their payment rows added
   (the cash log links to a receipt only by the number in Details, so duplicates are merged here) */
SELECT k.ReceiptSN,
       Receipts  = COUNT(DISTINCT mr.MoneyReceiptID),
       PayRows   = COUNT(pr.PaymentRecordID),
       CashTotal = ISNULL(SUM(CASE WHEN pr.AccountID IS NOT NULL THEN CAST(pr.PaidAmount AS float) END), 0)
INTO #sn
FROM (SELECT ReceiptSN FROM #ls UNION SELECT MoneyReceipt_SN FROM #r WHERE MoneyReceipt_SN IS NOT NULL) AS k
LEFT JOIN dbo.Income_MoneyReceipt AS mr ON mr.SchoolID = @SchoolID AND mr.MoneyReceipt_SN = k.ReceiptSN
LEFT JOIN dbo.Income_PaymentRecord AS pr ON pr.StudentID = mr.StudentID AND pr.MoneyReceiptID = mr.MoneyReceiptID
GROUP BY k.ReceiptSN;

/* ---------- pay orders touched in range (duplicate / over-payment check) ---------- */
SELECT DISTINCT PayOrderID INTO #po FROM #p WHERE PayOrderID IS NOT NULL;

SELECT po.PayOrderID, po.StudentID, po.StudentClassID, po.RoleID, po.PayFor, po.EducationYearID,
       Payable   = CAST(ISNULL(po.Amount, 0) + ISNULL(po.LateFee, 0) - ISNULL(po.Discount, 0)
                        - ISNULL(po.LateFee_Discount, 0) AS float),
       PoPaid    = CAST(ISNULL(po.PaidAmount, 0) AS float),
       RowsPaid  = CAST(ISNULL(x.RowsPaid, 0) AS float),
       Receipts  = ISNULL(x.Receipts, 0),
       ReceiptsInRange = ISNULL(x.ReceiptsInRange, 0),
       OnlineRows = ISNULL(x.OnlineRows, 0),
       InstitutionRows = ISNULL(x.InstitutionRows, 0)
INTO #pa
FROM dbo.Income_PayOrder AS po
JOIN #po ON #po.PayOrderID = po.PayOrderID
OUTER APPLY (
    SELECT RowsPaid = SUM(pr.PaidAmount),
           Receipts = COUNT(DISTINCT pr.MoneyReceiptID),
           ReceiptsInRange = COUNT(DISTINCT CASE WHEN pr.PaidDate >= @FromDt AND pr.PaidDate < @ToNext
                                                 THEN pr.MoneyReceiptID END),
           OnlineRows = SUM(CASE WHEN ISNULL(mr.PaymentBy, N'') <> N'Institution' THEN 1 ELSE 0 END),
           InstitutionRows = SUM(CASE WHEN mr.PaymentBy = N'Institution' THEN 1 ELSE 0 END)
    FROM dbo.Income_PaymentRecord AS pr
    LEFT JOIN dbo.Income_MoneyReceipt AS mr ON mr.MoneyReceiptID = pr.MoneyReceiptID
    WHERE pr.StudentID = po.StudentID AND pr.PayOrderID = po.PayOrderID AND pr.SchoolID = @SchoolID
) AS x
WHERE po.SchoolID = @SchoolID;

/* ---------- names: collectors (same order as the Hybrid reports) and students ---------- */
SELECT DISTINCT RegistrationID
INTO #reg
FROM (SELECT RegistrationID FROM #r UNION SELECT RegistrationID FROM #p UNION SELECT RegistrationID FROM #log) AS u
WHERE RegistrationID IS NOT NULL;

SELECT g.RegistrationID,
       Collector = COALESCE(n.Name, N'#' + CAST(g.RegistrationID AS nvarchar(20))),
       CollectorUser = rg.UserName,
       CollectorType = COALESCE(rg.Category, N'(deleted login)')
INTO #who
FROM #reg AS g
LEFT JOIN dbo.Registration AS rg ON rg.RegistrationID = g.RegistrationID
OUTER APPLY (
    SELECT TOP (1) s.Name
    FROM (
        SELECT o = 1, Name = LTRIM(RTRIM(CONCAT(a.FirstName, N' ', a.LastName)))
        FROM dbo.Admin AS a WHERE a.RegistrationID = g.RegistrationID
        UNION ALL
        SELECT 2, LTRIM(RTRIM(CONCAT(t.FirstName, N' ', t.LastName)))
        FROM dbo.Teacher AS t WHERE t.RegistrationID = g.RegistrationID AND t.SchoolID = @SchoolID
        UNION ALL
        SELECT 3, LTRIM(RTRIM(ai.Name))
        FROM dbo.Authority_Info AS ai WHERE ai.RegistrationID = g.RegistrationID
        UNION ALL
        SELECT 4, LTRIM(RTRIM(CONCAT(t.FirstName, N' ', t.LastName)))
        FROM dbo.Teacher AS t WHERE t.RegistrationID = g.RegistrationID
        UNION ALL
        SELECT 5, rg.UserName WHERE rg.UserName IS NOT NULL
    ) AS s
    WHERE NULLIF(s.Name, N'') IS NOT NULL
    ORDER BY s.o
) AS n;

SELECT k.StudentID, k.StudentClassID,
       StudentCode = s.ID, StudentName = s.StudentsName,
       ClassName = c.Class, Section = cs.Section, RollNo = sc.RollNo
INTO #stu
FROM (SELECT StudentID, StudentClassID FROM #r
      UNION SELECT StudentID, StudentClassID FROM #p
      UNION SELECT StudentID, StudentClassID FROM #pa) AS k
LEFT JOIN dbo.Student AS s ON s.StudentID = k.StudentID
LEFT JOIN dbo.StudentsClass AS sc ON sc.StudentClassID = k.StudentClassID
LEFT JOIN dbo.CreateClass AS c ON c.ClassID = sc.ClassID
LEFT JOIN dbo.CreateSection AS cs ON cs.SectionID = TRY_CAST(sc.SectionID AS int)
WHERE k.StudentID IS NOT NULL;

/* ---------- S1: receipts with missing / partial / mismatching payment rows ---------- */
SELECT Section = 'S1 receipt check',
       Issue = CONCAT_WS(N', ',
                 CASE WHEN rs.PayRows = 0 THEN N'NO_PAYMENT_ROWS' END,
                 CASE WHEN rs.PayRows > 0 AND ABS(r.TotalAmount - rs.PayTotal) > @Eps THEN N'TOTAL_<>_PAYMENT_ROWS' END,
                 CASE WHEN rs.NoAccountRows > 0 THEN N'PAYMENT_ROW_WITHOUT_ACCOUNT(no cash)' END,
                 CASE WHEN ABS(ISNULL(ls.LogAdd, 0) - ISNULL(ls.LogSub, 0) - ISNULL(sn.CashTotal, 0)) > @Eps
                      THEN N'CASH_LOG_<>_PAYMENT_ROWS' END,
                 CASE WHEN sn.Receipts > 1 THEN N'DUPLICATE_RECEIPT_NO' END),
       ReceiptNo = r.MoneyReceipt_SN, r.PrintedReceiptNo,
       StudentID = st.StudentCode, st.StudentName, Class = st.ClassName, st.Section, Roll = st.RollNo,
       ReceiptTotal = r.TotalAmount, PaymentRowsTotal = rs.PayTotal, rs.PayRows, rs.PayOrders,
       CashLogNet = ISNULL(ls.LogAdd, 0) - ISNULL(ls.LogSub, 0), CashRowsForThisNo = ISNULL(sn.CashTotal, 0),
       ReceiptsWithThisNo = sn.Receipts,
       w.Collector, w.CollectorUser, CollectorRegID = r.RegistrationID,
       r.PaidDate, r.CollectionDate, r.PaymentBy, r.EducationYearID, r.MoneyReceiptID
FROM #r AS r
JOIN #rs AS rs ON rs.MoneyReceiptID = r.MoneyReceiptID
LEFT JOIN #ls AS ls ON ls.ReceiptSN = r.MoneyReceipt_SN
LEFT JOIN #sn AS sn ON sn.ReceiptSN = r.MoneyReceipt_SN
LEFT JOIN #stu AS st ON st.StudentID = r.StudentID AND st.StudentClassID = r.StudentClassID
LEFT JOIN #who AS w ON w.RegistrationID = r.RegistrationID
WHERE rs.PayRows = 0
   OR ABS(r.TotalAmount - rs.PayTotal) > @Eps
   OR rs.NoAccountRows > 0
   OR ABS(ISNULL(ls.LogAdd, 0) - ISNULL(ls.LogSub, 0) - ISNULL(sn.CashTotal, 0)) > @Eps
   OR sn.Receipts > 1
ORDER BY r.CollectionDate, r.MoneyReceipt_SN;

/* ---------- S2: cash added by the log but the receipt / payment rows are missing ----------
   Net = 'Student Payment' Add minus 'Deleted Student Payment' for that receipt number, so receipts
   that were collected and later deleted (net 0) are not listed. */
SELECT Section = 'S2 cash log without payment',
       Issue = CONCAT_WS(N', ',
                 CASE WHEN l.ReceiptSN IS NULL THEN N'LOG_HAS_NO_RECEIPT_NO'
                      WHEN ISNULL(sn.Receipts, 0) = 0 THEN N'RECEIPT_NOT_FOUND(cash added, no receipt)'
                      WHEN sn.PayRows = 0 THEN N'RECEIPT_HAS_NO_PAYMENT_ROWS'
                      ELSE N'CASH_LOG_<>_PAYMENT_ROWS' END,
                 CASE WHEN sn.Receipts > 1 THEN N'DUPLICATE_RECEIPT_NO' END),
       ReceiptNo = l.ReceiptSN,
       StudentID = s.ID, StudentName = s.StudentsName, Class = c.Class, Roll = sc.RollNo,
       LogAmount = l.Amount, l.Add_Subtraction, l.AccountID,
       CashLogNet = ISNULL(ls.LogAdd, 0) - ISNULL(ls.LogSub, 0), CashRowsForThisNo = ISNULL(sn.CashTotal, 0),
       ReceiptsWithThisNo = ISNULL(sn.Receipts, 0),
       w.Collector, w.CollectorUser, CollectorRegID = l.RegistrationID,
       l.Activity_Date, l.Insert_Date, l.Insert_Time, l.Details, l.AccountLogID
FROM #log AS l
LEFT JOIN #ls AS ls ON ls.ReceiptSN = l.ReceiptSN
LEFT JOIN #sn AS sn ON sn.ReceiptSN = l.ReceiptSN
OUTER APPLY (SELECT TOP (1) mr.StudentID, mr.StudentClassID
             FROM dbo.Income_MoneyReceipt AS mr
             WHERE mr.SchoolID = @SchoolID AND mr.MoneyReceipt_SN = l.ReceiptSN
             ORDER BY mr.MoneyReceiptID) AS m
LEFT JOIN dbo.Student AS s ON s.StudentID = m.StudentID
LEFT JOIN dbo.StudentsClass AS sc ON sc.StudentClassID = m.StudentClassID
LEFT JOIN dbo.CreateClass AS c ON c.ClassID = sc.ClassID
LEFT JOIN #who AS w ON w.RegistrationID = l.RegistrationID
WHERE l.MainCategory = N'Student Payment'
  AND (l.ReceiptSN IS NULL
    OR ABS(ISNULL(ls.LogAdd, 0) - ISNULL(ls.LogSub, 0) - ISNULL(sn.CashTotal, 0)) > @Eps)
ORDER BY l.Insert_Date, l.Insert_Time, l.AccountLogID;

/* ---------- S3: payment rows without a receipt ---------- */
SELECT Section = 'S3 payment row without receipt',
       StudentID = st.StudentCode, st.StudentName, Class = st.ClassName, Roll = st.RollNo,
       p.PaymentRecordID, p.PayOrderID, p.PayFor, p.PaidAmount, p.AccountID, p.MoneyReceiptID,
       w.Collector, w.CollectorUser, CollectorRegID = p.RegistrationID, p.PaidDate
FROM #p AS p
LEFT JOIN dbo.Income_MoneyReceipt AS mr ON mr.MoneyReceiptID = p.MoneyReceiptID
LEFT JOIN #stu AS st ON st.StudentID = p.StudentID AND st.StudentClassID = p.StudentClassID
LEFT JOIN #who AS w ON w.RegistrationID = p.RegistrationID
WHERE mr.MoneyReceiptID IS NULL
ORDER BY p.PaidDate;

/* ---------- S4: duplicate collection for the same pay order ---------- */
SELECT Section = 'S4 duplicate / over-paid pay order',
       Issue = CONCAT_WS(N', ',
                 CASE WHEN pa.RowsPaid > pa.Payable + @Eps THEN N'OVER_PAID' END,
                 CASE WHEN ABS(pa.PoPaid - pa.RowsPaid) > @Eps THEN N'PAYORDER_PAID_<>_PAYMENT_ROWS' END,
                 CASE WHEN pa.ReceiptsInRange > 1 THEN N'2+_RECEIPTS_IN_RANGE(check)' END,
                 CASE WHEN pa.OnlineRows > 0 AND pa.InstitutionRows > 0 THEN N'ONLINE_AND_INSTITUTION' END),
       StudentID = st.StudentCode, st.StudentName, Class = st.ClassName, Roll = st.RollNo,
       pa.PayOrderID, PayFor = pa.PayFor, Role = ro.Role, pa.Payable, PayOrderPaid = pa.PoPaid,
       PaymentRowsPaid = pa.RowsPaid, OverPaid = CASE WHEN pa.RowsPaid > pa.Payable THEN pa.RowsPaid - pa.Payable ELSE 0 END,
       ReceiptNo = mr.MoneyReceipt_SN, mr.PaymentBy, RowAmount = CAST(pr.PaidAmount AS float), pr.PaymentRecordID,
       Collector = COALESCE(w.Collector, rg.UserName, N'#' + CAST(pr.RegistrationID AS nvarchar(20))),
       CollectorRegID = pr.RegistrationID, pr.PaidDate, mr.CollectionDate
FROM #pa AS pa
JOIN dbo.Income_PaymentRecord AS pr
  ON pr.StudentID = pa.StudentID AND pr.PayOrderID = pa.PayOrderID AND pr.SchoolID = @SchoolID
LEFT JOIN dbo.Income_MoneyReceipt AS mr ON mr.MoneyReceiptID = pr.MoneyReceiptID
LEFT JOIN dbo.Income_Roles AS ro ON ro.RoleID = pa.RoleID
LEFT JOIN #stu AS st ON st.StudentID = pa.StudentID AND st.StudentClassID = pa.StudentClassID
LEFT JOIN #who AS w ON w.RegistrationID = pr.RegistrationID
LEFT JOIN dbo.Registration AS rg ON rg.RegistrationID = pr.RegistrationID
WHERE pa.RowsPaid > pa.Payable + @Eps
   OR ABS(pa.PoPaid - pa.RowsPaid) > @Eps
   OR pa.ReceiptsInRange > 1
   OR (pa.OnlineRows > 0 AND pa.InstitutionRows > 0)
ORDER BY CASE WHEN pa.RowsPaid > pa.Payable + @Eps THEN 0 ELSE 1 END, st.StudentCode, pa.PayOrderID, pr.PaidDate;

/* ---------- S5: online gateway rows on the same pay orders ---------- */
IF OBJECT_ID(N'dbo.Temp_Online_PaymentRecord', N'U') IS NOT NULL
    EXEC sys.sp_executesql N'
SELECT Section = ''S5 online gateway rows'',
       StudentID = s.ID, StudentName = s.StudentsName, t.PayOrderID, t.PayFor,
       OnlineAmount = CAST(t.PaidAmount AS float), t.PaidDate, t.AccountID, t.PaymentRecordID
FROM dbo.Temp_Online_PaymentRecord AS t
JOIN #po ON #po.PayOrderID = t.PayOrderID
LEFT JOIN dbo.Student AS s ON s.StudentID = t.StudentID
ORDER BY t.PaidDate;';

/* ---------- S6: receipts by education year (stale desktop session check) ---------- */
SELECT Section = 'S6 receipts by year',
       r.EducationYearID, EducationYear = ey.EducationYear, YearStatus = ey.Status,
       w.Collector, w.CollectorUser, CollectorRegID = r.RegistrationID,
       Receipts = COUNT(*), Total = SUM(r.TotalAmount),
       FirstTime = MIN(r.CollectionDate), LastTime = MAX(r.CollectionDate)
FROM #r AS r
LEFT JOIN dbo.Education_Year AS ey ON ey.EducationYearID = r.EducationYearID
LEFT JOIN #who AS w ON w.RegistrationID = r.RegistrationID
GROUP BY r.EducationYearID, ey.EducationYear, ey.Status, w.Collector, w.CollectorUser, r.RegistrationID
ORDER BY r.EducationYearID, w.Collector;

/* ---------- S7: cash account reconciliation for the range ---------- */
SELECT Section = 'S7 cash account',
       a.AccountID, a.AccountName,
       PaymentRowsInRange = ISNULL(pp.Amt, 0),
       CashLogAddInRange = ISNULL(lg.AddAmt, 0),
       CashLogDeletedInRange = ISNULL(lg.SubAmt, 0),
       Difference = ISNULL(lg.AddAmt, 0) - ISNULL(pp.Amt, 0),
       CurrentBalance = a.AccountBalance, a.Total_Income, a.Deleted_Income
FROM dbo.Account AS a
OUTER APPLY (SELECT Amt = SUM(p.PaidAmount) FROM #p AS p
             WHERE p.AccountID = a.AccountID AND p.PaidDate >= @FromDt AND p.PaidDate < @ToNext) AS pp
OUTER APPLY (SELECT AddAmt = SUM(CASE WHEN l.MainCategory = N'Student Payment' AND l.Add_Subtraction = N'Add' THEN l.Amount END),
                    SubAmt = SUM(CASE WHEN l.MainCategory = N'Deleted Student Payment' THEN l.Amount END)
             FROM #log AS l
             WHERE l.AccountID = a.AccountID AND l.Activity_Date >= @From AND l.Activity_Date <= @To) AS lg
WHERE a.SchoolID = @SchoolID
ORDER BY a.AccountID;

/* ---------- S8: sync bursts (offline queue flush = many receipts per minute) ---------- */
SELECT Section = 'S8 sync burst',
       w.Collector, w.CollectorUser, CollectorRegID = r.RegistrationID,
       Minute = DATEADD(MINUTE, DATEDIFF(MINUTE, 0, r.CollectionDate), 0),
       Receipts = COUNT(*), Total = SUM(r.TotalAmount),
       ReceiptNos = STRING_AGG(CAST(r.MoneyReceipt_SN AS nvarchar(max)), N', ') WITHIN GROUP (ORDER BY r.MoneyReceipt_SN)
FROM #r AS r
LEFT JOIN #who AS w ON w.RegistrationID = r.RegistrationID
WHERE r.CollectionDate IS NOT NULL
GROUP BY w.Collector, w.CollectorUser, r.RegistrationID, DATEADD(MINUTE, DATEDIFF(MINUTE, 0, r.CollectionDate), 0)
HAVING COUNT(*) >= 3
ORDER BY Minute;

/* ---------- S0: summary ---------- */
SELECT Section = 'S0 summary', SchoolID = @SchoolID, [From] = @From, [To] = @To,
       ReceiptsInRange      = (SELECT COUNT(*) FROM #r),
       ReceiptTotal         = (SELECT ISNULL(SUM(TotalAmount), 0) FROM #r),
       PaymentRowsInRange   = (SELECT COUNT(*) FROM #p),
       PaymentRowsTotal     = (SELECT ISNULL(SUM(PaidAmount), 0) FROM #p),
       S1_NoPaymentRows     = (SELECT COUNT(*) FROM #rs WHERE PayRows = 0),
       S1_TotalMismatch     = (SELECT COUNT(*) FROM #r AS r JOIN #rs ON #rs.MoneyReceiptID = r.MoneyReceiptID
                               WHERE #rs.PayRows > 0 AND ABS(r.TotalAmount - #rs.PayTotal) > @Eps),
       CashLogRows          = (SELECT COUNT(*) FROM #log),
       CashLogAdd           = (SELECT ISNULL(SUM(CASE WHEN MainCategory = N'Student Payment' AND Add_Subtraction = N'Add' THEN Amount END), 0) FROM #log),
       CashLogDeleted       = (SELECT ISNULL(SUM(CASE WHEN MainCategory = N'Deleted Student Payment' THEN Amount END), 0) FROM #log),
       S2_CashWithoutPayment = (SELECT COUNT(*) FROM #ls AS l LEFT JOIN #sn ON #sn.ReceiptSN = l.ReceiptSN
                                WHERE ABS(l.LogAdd - l.LogSub - ISNULL(#sn.CashTotal, 0)) > @Eps),
       DuplicateReceiptNos  = (SELECT COUNT(*) FROM #sn WHERE Receipts > 1),
       S4_OverPaidPayOrders = (SELECT COUNT(*) FROM #pa WHERE RowsPaid > Payable + @Eps),
       S4_TwiceInRange      = (SELECT COUNT(*) FROM #pa WHERE ReceiptsInRange > 1);
