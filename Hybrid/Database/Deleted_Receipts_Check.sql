/* =====================================================================================================================
   Deleted_Receipts_Check.sql          READ-ONLY (SELECT only; #temp tables in tempdb, nothing in the school database
                                        is changed). Safe to run on live.

   Lists the student fee receipts / payment lines DELETED in a date range, who deleted them, and the cash-log
   subtraction rows (the "deleted" figure in Offline_Payment_Mismatch_Check.sql S0).

   WHERE DELETES ARE LOGGED (there is no Deleted_* / history table for receipts):
     - DELETE on dbo.Income_PaymentRecord fires trigger Tr_Income_PaymentRecord_DELETE, which writes ONE row per
       deleted payment line into dbo.Account_Log:
           MainCategory = 'Deleted Student Payment', Add_Subtraction = 'Subtraction', Insert_Up_De = 'De'
           Amount, Pay_For (month / pay for), SubCategory (role), ClassOrOtherCategory (class),
           Activity_Date = the ORIGINAL paid date, Insert_Date + Insert_Time = WHEN it was deleted,
           RegistrationID = the deleting login (from CONTEXT_INFO) or, if none was set, the original collector,
           Details = 'Receipt No: <SN>. Deleted <role> <amount> Tk. ID = <student ID>. Operated By: <name>'
     - The money receipt row (Income_MoneyReceipt) is deleted completely; no copy is kept.
     - KNOWN GAP: the Hybrid app sets CONTEXT_INFO with the bytes reversed, so for receipts deleted from Hybrid the
       log's RegistrationID is a garbage number (e.g. -352124928 = 1003 reversed) and Details is NULL (the trigger
       cannot find the name, and NULL + text = NULL). This script reverses the bytes back to find the user, and
       recovers receipt no. / original time from the matching 'Student Payment' (Add) log row written when the
       money was collected. If that row has no text either (collector's Admin name has an empty last name), the
       receipt no. is GUESSED from the hole in the school's receipt numbers at the collection time.
       The student then comes from the payment SMS (if one was sent) or is only "possible" (R4).

   HOW TO RUN: SSMS on the school database -> set the 3 values below -> Execute. Results:
     R1  summary (count / total; must equal the "deleted" cash figure, e.g. 6,300 for 1144 on 2026-10-08)
     R2  one row per deleted receipt: receipt no, student, class, amount, original paid date / collection time,
         collector, deleted time, deleted by, lines, how each value was found
     R3  every deleted payment line (= every cash-log subtraction row) with its matching original log row
     R4  possible students for receipts whose student could not be identified for certain
     R5  cash-log subtraction rows per account (the cash side of the deletes)
   ===================================================================================================================== */
SET NOCOUNT ON;
SET TRANSACTION ISOLATION LEVEL READ COMMITTED;

DECLARE @SchoolID int  = 1144;
DECLARE @From     date = '2026-10-08';   -- deleted ON or after this date
DECLARE @To       date = '2026-10-08';   -- deleted ON or before this date

IF OBJECT_ID('tempdb..#del') IS NOT NULL DROP TABLE #del;
IF OBJECT_ID('tempdb..#add') IS NOT NULL DROP TABLE #add;
IF OBJECT_ID('tempdb..#grp') IS NOT NULL DROP TABLE #grp;

/* ---- every deleted payment line in the range (one Account_Log row each) ---------------------------------------- */
SELECT  al.AccountLogID,
        al.AccountID,
        al.EducationYearID,
        al.RegistrationID                                   AS RawRegID,
        CAST(al.Amount AS decimal(18,2))                    AS Amount,
        al.Amount                                           AS AmountF,
        al.Pay_For                                          AS PayFor,
        al.SubCategory                                      AS Role,
        al.ClassOrOtherCategory                             AS Class,
        al.Activity_Date                                    AS PaidDate,
        DATEADD(ms, DATEDIFF(ms, CAST('00:00' AS time), ISNULL(al.Insert_Time, CAST('00:00' AS time))),
                CAST(al.Insert_Date AS datetime))           AS DeletedAt,
        al.Details,
        CASE WHEN al.Details LIKE N'Receipt No: %'
             THEN LTRIM(RTRIM(SUBSTRING(al.Details, 13, CHARINDEX(N'.', al.Details + N'.', 13) - 13))) END AS SnFromLog,
        CASE WHEN CHARINDEX(N'. ID = ', al.Details) > 0
             THEN LTRIM(RTRIM(SUBSTRING(al.Details, CHARINDEX(N'. ID = ', al.Details) + 7,
                  CHARINDEX(N'. Operated', al.Details + N'. Operated', CHARINDEX(N'. ID = ', al.Details))
                  - CHARINDEX(N'. ID = ', al.Details) - 7))) END AS StudentCodeFromLog,
        CAST(NULL AS int)           AS DeleterRegID,
        CAST(NULL AS nvarchar(20))  AS DeleterSource,
        CAST(NULL AS int)           AS Island
INTO    #del
FROM    dbo.Account_Log AS al
WHERE   al.SchoolID = @SchoolID
  AND   al.MainCategory = N'Deleted Student Payment'
  AND   al.Insert_Date >= @From AND al.Insert_Date <= @To;

/* who deleted: the logged RegistrationID, or the same 4 bytes reversed (Hybrid CONTEXT_INFO byte order) */
UPDATE d
SET    DeleterRegID  = CASE WHEN r1.RegistrationID IS NOT NULL THEN d.RawRegID
                            WHEN r2.RegistrationID IS NOT NULL THEN sw.Swapped END,
       DeleterSource = CASE WHEN r1.RegistrationID IS NOT NULL THEN N'log'
                            WHEN r2.RegistrationID IS NOT NULL THEN N'log (bytes reversed)'
                            ELSE N'unknown' END
FROM   #del AS d
CROSS APPLY (SELECT CAST(SUBSTRING(b, 4, 1) + SUBSTRING(b, 3, 1) + SUBSTRING(b, 2, 1) + SUBSTRING(b, 1, 1) AS int) AS Swapped
             FROM (SELECT CAST(ISNULL(d.RawRegID, 0) AS binary(4)) AS b) AS x) AS sw
LEFT JOIN dbo.Registration AS r1 ON r1.RegistrationID = d.RawRegID   AND r1.SchoolID = @SchoolID
LEFT JOIN dbo.Registration AS r2 ON r2.RegistrationID = sw.Swapped   AND r2.SchoolID = @SchoolID;
-- (this UPDATE only touches the #del temp table)

/* lines deleted in one go = one "island": same raw login, at most ~3 seconds apart */
;WITH o AS (
    SELECT AccountLogID, RawRegID, DeletedAt,
           LAG(RawRegID)  OVER (ORDER BY AccountLogID) AS PrevReg,
           LAG(DeletedAt) OVER (ORDER BY AccountLogID) AS PrevAt
    FROM #del),
s AS (
    SELECT AccountLogID,
           SUM(CASE WHEN PrevAt IS NULL OR ISNULL(PrevReg, -1) <> ISNULL(RawRegID, -1)
                         OR DATEDIFF(second, PrevAt, DeletedAt) > 3 THEN 1 ELSE 0 END)
               OVER (ORDER BY AccountLogID ROWS UNBOUNDED PRECEDING) AS Island
    FROM o)
UPDATE d SET Island = s.Island FROM #del AS d INNER JOIN s ON s.AccountLogID = d.AccountLogID;

/* ---- the 'Student Payment' (Add) log rows written when that money was collected ---------------------------------- */
SELECT  a.AccountLogID, a.AccountID, a.EducationYearID, a.RegistrationID, a.Amount, a.Pay_For, a.SubCategory,
        a.ClassOrOtherCategory, a.Activity_Date,
        DATEADD(ms, DATEDIFF(ms, CAST('00:00' AS time), ISNULL(a.Insert_Time, CAST('00:00' AS time))),
                CAST(a.Insert_Date AS datetime)) AS CollectedAt,
        CASE WHEN a.Details LIKE N'Receipt No: %'
             THEN LTRIM(RTRIM(SUBSTRING(a.Details, 13, CHARINDEX(N'.', a.Details + N'.', 13) - 13))) END AS Sn
INTO    #add
FROM    dbo.Account_Log AS a
WHERE   a.SchoolID = @SchoolID
  AND   a.MainCategory = N'Student Payment'
  AND   a.Activity_Date IN (SELECT DISTINCT PaidDate FROM #del)
  AND   a.AccountLogID < (SELECT MAX(AccountLogID) FROM #del);

/* per deleted line: best matching Add row. Same account / year / amount / pay for / role / class / paid date,
   written before the delete; preferred: the receipt no. in its text no longer holds such a line (= the deleted one) */
IF OBJECT_ID('tempdb..#m') IS NOT NULL DROP TABLE #m;
SELECT  d.AccountLogID, m.AddLogID, m.AddSn, m.CollectedAt, m.CollectorRegID, m.Candidates, m.LineStillThere
INTO    #m
FROM    #del AS d
OUTER APPLY (
    SELECT TOP (1)
           a.AccountLogID AS AddLogID, a.Sn AS AddSn, a.CollectedAt, a.RegistrationID AS CollectorRegID,
           COUNT(*) OVER () AS Candidates,
           st.Still AS LineStillThere
    FROM   #add AS a
    OUTER APPLY (SELECT CASE WHEN EXISTS (
                    SELECT 1 FROM dbo.Income_MoneyReceipt AS mr
                    INNER JOIN dbo.Income_PaymentRecord AS pr
                            ON pr.StudentID = mr.StudentID AND pr.MoneyReceiptID = mr.MoneyReceiptID AND pr.SchoolID = mr.SchoolID
                    WHERE mr.SchoolID = @SchoolID AND mr.MoneyReceipt_SN = TRY_CAST(a.Sn AS int)
                      AND pr.PayFor = d.PayFor AND ABS(pr.PaidAmount - d.AmountF) < 0.005)
                 THEN 1 ELSE 0 END AS Still) AS st
    WHERE  ISNULL(a.AccountID, -1) = ISNULL(d.AccountID, -1)
      AND  ISNULL(a.EducationYearID, -1) = ISNULL(d.EducationYearID, -1)
      AND  ABS(a.Amount - d.AmountF) < 0.005
      AND  ISNULL(a.Pay_For, N'') = ISNULL(d.PayFor, N'')
      AND  ISNULL(a.SubCategory, N'') = ISNULL(d.Role, N'')
      AND  ISNULL(a.ClassOrOtherCategory, N'') = ISNULL(d.Class, N'')
      AND  a.Activity_Date = d.PaidDate
      AND  a.AccountLogID < d.AccountLogID
      AND  (d.SnFromLog IS NULL OR a.Sn = d.SnFromLog)
    ORDER BY st.Still, a.AccountLogID DESC
) AS m;

/* ---- one row per deleted receipt -------------------------------------------------------------------------------- */
;WITH lines AS (
    SELECT d.*, m.AddLogID, m.AddSn, m.CollectedAt, m.CollectorRegID, m.Candidates, m.LineStillThere,
           COALESCE(d.SnFromLog, CASE WHEN m.LineStillThere = 0 THEN m.AddSn END) AS LineSn
    FROM #del AS d LEFT JOIN #m AS m ON m.AccountLogID = d.AccountLogID),
isl AS (
    SELECT Island, MIN(LineSn) AS MinSn, MAX(LineSn) AS MaxSn FROM lines GROUP BY Island)
SELECT  l.*,
        COALESCE(l.LineSn, CASE WHEN i.MinSn = i.MaxSn THEN i.MinSn END, N'batch-' + CAST(l.Island AS nvarchar(10))) AS GroupKey
INTO    #grp
FROM    lines AS l INNER JOIN isl AS i ON i.Island = l.Island;

/* names: Admin / Teacher full name, else the user name */
IF OBJECT_ID('tempdb..#who') IS NOT NULL DROP TABLE #who;
SELECT r.RegistrationID,
       COALESCE(NULLIF(LTRIM(RTRIM(CONCAT(ad.FirstName, N' ', ad.LastName))), N''),
                NULLIF(LTRIM(RTRIM(CONCAT(t.FirstName, N' ', t.LastName))), N''), r.UserName)
       + N' (' + ISNULL(r.UserName, N'') + N')' AS Name
INTO   #who
FROM   dbo.Registration AS r
OUTER APPLY (SELECT TOP (1) FirstName, LastName FROM dbo.Admin   WHERE RegistrationID = r.RegistrationID) AS ad
OUTER APPLY (SELECT TOP (1) FirstName, LastName FROM dbo.Teacher WHERE RegistrationID = r.RegistrationID) AS t
WHERE  r.RegistrationID IN (SELECT DeleterRegID FROM #grp UNION SELECT CollectorRegID FROM #grp);

/* receipt no. still unknown but the original collection time is known: look for a hole in the school's receipt
   numbers at that time (the receipt collected just before and just after). One missing number = very likely it. */
IF OBJECT_ID('tempdb..#gap') IS NOT NULL DROP TABLE #gap;
SELECT  g.GroupKey, pv.Sn AS PrevSn, nx.Sn AS NextSn,
        CASE WHEN pv.Sn IS NOT NULL AND nx.Sn = pv.Sn + 2 THEN CAST(pv.Sn + 1 AS nvarchar(20))
             WHEN pv.Sn IS NOT NULL AND nx.Sn > pv.Sn + 2
                  THEN N'one of ' + CAST(pv.Sn + 1 AS nvarchar(20)) + N'-' + CAST(nx.Sn - 1 AS nvarchar(20))
             WHEN pv.Sn IS NOT NULL AND nx.Sn IS NULL THEN CAST(pv.Sn + 1 AS nvarchar(20)) + N' or later'
        END AS GuessSn
INTO    #gap
FROM    (SELECT GroupKey, MIN(CollectedAt) AS CollectedAt FROM #grp
         WHERE GroupKey LIKE N'batch-%' GROUP BY GroupKey HAVING MIN(CollectedAt) IS NOT NULL) AS g
OUTER APPLY (SELECT TOP (1) mr.MoneyReceipt_SN AS Sn FROM dbo.Income_MoneyReceipt AS mr
             WHERE mr.SchoolID = @SchoolID AND ISNULL(mr.CollectionDate, mr.PaidDate) <= g.CollectedAt
             ORDER BY mr.MoneyReceipt_SN DESC) AS pv
OUTER APPLY (SELECT TOP (1) mr.MoneyReceipt_SN AS Sn FROM dbo.Income_MoneyReceipt AS mr
             WHERE mr.SchoolID = @SchoolID AND mr.MoneyReceipt_SN > pv.Sn
             ORDER BY mr.MoneyReceipt_SN) AS nx;

/* student per receipt: from the delete log text, else from the payment SMS of that receipt no. */
IF OBJECT_ID('tempdb..#stu') IS NOT NULL DROP TABLE #stu;
SELECT  g.GroupKey,
        COALESCE(s1.StudentID, s2.StudentID) AS StudentID,
        CASE WHEN s1.StudentID IS NOT NULL THEN N'delete log text'
             WHEN s2.StudentID IS NOT NULL THEN N'payment SMS'
             ELSE N'unknown (see R4)' END AS StudentSource
INTO    #stu
FROM    (SELECT x.GroupKey, MAX(x.StudentCodeFromLog) AS Code, MIN(x.CollectedAt) AS CollectedAt, MAX(x.DeletedAt) AS DeletedAt,
                CASE WHEN x.GroupKey NOT LIKE N'batch-%' THEN x.GroupKey
                     WHEN MAX(gp.GuessSn) NOT LIKE N'%[^0-9]%' THEN MAX(gp.GuessSn) END AS SmsSn
         FROM #grp AS x LEFT JOIN #gap AS gp ON gp.GroupKey = x.GroupKey
         GROUP BY x.GroupKey) AS g
OUTER APPLY (SELECT TOP (1) st.StudentID FROM dbo.Student AS st
             WHERE st.SchoolID = @SchoolID AND st.ID = g.Code) AS s1
OUTER APPLY (SELECT TOP (1) o.StudentID
             FROM dbo.SMS_Send_Record AS sr
             INNER JOIN dbo.SMS_OtherInfo AS o ON o.SMS_Send_ID = sr.SMS_Send_ID
             WHERE o.SchoolID = @SchoolID AND o.StudentID IS NOT NULL
               AND g.SmsSn IS NOT NULL
               AND sr.TextSMS LIKE N'%Receipt No: ' + g.SmsSn + N'.%'
               AND sr.Date >= DATEADD(day, -1, ISNULL(g.CollectedAt, DATEADD(day, -60, g.DeletedAt)))
               AND sr.Date <= g.DeletedAt
             ORDER BY sr.SMS_Send_ID DESC) AS s2;

/* ===== R1 summary ================================================================================================= */
SELECT  N'R1 summary'                                   AS [Result],
        @SchoolID                                       AS SchoolID,
        @From                                           AS DeletedFrom,
        @To                                             AS DeletedTo,
        COUNT(*)                                        AS DeletedPaymentLines,
        COUNT(DISTINCT GroupKey)                        AS DeletedReceipts,
        ISNULL(SUM(Amount), 0)                          AS TotalDeleted,
        COUNT(*) - COUNT(Details)                       AS LinesWithEmptyLogText,
        COUNT(CASE WHEN DeleterSource = N'log (bytes reversed)' THEN 1 END) AS LinesDeletedFromHybrid
FROM    #grp;

/* ===== R2 one row per deleted receipt ============================================================================= */
SELECT  N'R2 receipt'                                   AS [Result],
        CASE WHEN g.GroupKey NOT LIKE N'batch-%' THEN g.GroupKey
             WHEN gp.GuessSn IS NOT NULL THEN gp.GuessSn + N' (guess)'
             ELSE N'(unknown)' END                      AS ReceiptNo,
        st.ID                                           AS StudentID,
        st.StudentsName                                 AS StudentName,
        MAX(g.Class)                                    AS Class,
        sc.RollNo,
        SUM(g.Amount)                                   AS Amount,
        MIN(g.PaidDate)                                 AS OriginalPaidDate,
        MIN(g.CollectedAt)                              AS OriginalCollectedAt,
        MAX(wc.Name)                                    AS OriginalCollector,
        MAX(g.DeletedAt)                                AS DeletedAt,
        MAX(wd.Name)                                    AS DeletedBy,
        MAX(g.DeleterSource)                            AS DeletedBySource,
        STRING_AGG(CAST(CONCAT(g.Role, N' ', g.PayFor, N': ', FORMAT(g.Amount, N'0.##')) AS nvarchar(max)), N' | ')
            WITHIN GROUP (ORDER BY g.AccountLogID)      AS PayOrderLines,
        COUNT(*)                                        AS Lines,
        CASE WHEN g.GroupKey LIKE N'batch-%' THEN N'not identified'
             WHEN EXISTS (SELECT 1 FROM dbo.Income_MoneyReceipt AS mr
                          WHERE mr.SchoolID = @SchoolID AND mr.MoneyReceipt_SN = TRY_CAST(g.GroupKey AS int))
             THEN N'this no. exists now (only some lines deleted, or the no. was reused)'
             ELSE N'receipt removed' END                AS ReceiptNow,
        MAX(ss.StudentSource)                           AS StudentFoundBy,
        CASE WHEN MAX(g.SnFromLog) IS NOT NULL THEN N'delete log text'
             WHEN g.GroupKey LIKE N'batch-%' AND gp.GuessSn IS NOT NULL
                  THEN N'hole in receipt numbers between ' + CAST(gp.PrevSn AS nvarchar(20)) + N' and '
                       + ISNULL(CAST(gp.NextSn AS nvarchar(20)), N'(none yet)')
             WHEN g.GroupKey LIKE N'batch-%' THEN N'-'
             ELSE N'matched original collection log' END AS ReceiptNoFoundBy
FROM    #grp AS g
LEFT JOIN #gap AS gp ON gp.GroupKey = g.GroupKey
LEFT JOIN #stu AS ss ON ss.GroupKey = g.GroupKey
LEFT JOIN dbo.Student AS st ON st.StudentID = ss.StudentID
OUTER APPLY (SELECT TOP (1) x.RollNo FROM dbo.StudentsClass AS x
             WHERE x.StudentID = ss.StudentID AND x.EducationYearID = g.EducationYearID) AS sc
LEFT JOIN #who AS wc ON wc.RegistrationID = g.CollectorRegID
LEFT JOIN #who AS wd ON wd.RegistrationID = g.DeleterRegID
GROUP BY g.GroupKey, gp.GuessSn, gp.PrevSn, gp.NextSn, st.ID, st.StudentsName, sc.RollNo
ORDER BY MAX(g.DeletedAt), g.GroupKey;

/* ===== R3 every deleted line (= every cash-log subtraction row) =================================================== */
SELECT  N'R3 line'                                      AS [Result],
        g.AccountLogID                                  AS DeleteLogID,
        CASE WHEN g.GroupKey NOT LIKE N'batch-%' THEN g.GroupKey
             WHEN gp.GuessSn IS NOT NULL THEN gp.GuessSn + N' (guess)'
             ELSE N'(unknown)' END                      AS ReceiptNo,
        g.DeletedAt,
        g.Amount,
        g.Role,
        g.PayFor,
        g.Class,
        g.PaidDate                                      AS OriginalPaidDate,
        g.CollectedAt                                   AS OriginalCollectedAt,
        g.AddLogID                                      AS OriginalLogID,
        g.Candidates                                    AS OriginalLogCandidates,
        a.AccountName,
        g.RawRegID                                      AS LoggedRegID,
        g.DeleterRegID,
        wd.Name                                         AS DeletedBy,
        g.Details                                       AS LogText
FROM    #grp AS g
LEFT JOIN #gap AS gp ON gp.GroupKey = g.GroupKey
LEFT JOIN dbo.Account AS a ON a.AccountID = g.AccountID
LEFT JOIN #who AS wd ON wd.RegistrationID = g.DeleterRegID
ORDER BY g.AccountLogID;

/* ===== R4 possible students (only for receipts whose student is unknown) ===========================================
   A student is "possible" when, in that class / year, he has a pay order for EVERY deleted line of the receipt
   (same role + pay for) and that pay order is now unpaid again OR was paid again on/after the deleted time
   (or paid on the same original date by another receipt). More than one row per receipt = not certain.      */
IF OBJECT_ID('tempdb..#unk') IS NOT NULL DROP TABLE #unk;
SELECT g.GroupKey, g.AccountLogID, g.Role, g.PayFor, g.Class, g.EducationYearID, g.Amount, g.PaidDate, g.DeletedAt
INTO   #unk
FROM   #grp AS g INNER JOIN #stu AS s ON s.GroupKey = g.GroupKey
WHERE  s.StudentID IS NULL;

IF OBJECT_ID('tempdb..#po') IS NOT NULL DROP TABLE #po;
SELECT u.GroupKey, u.AccountLogID, po.PayOrderID, po.StudentID, u.DeletedAt, u.PaidDate,
       CASE WHEN po.Amount - ISNULL(po.Discount, 0) + ISNULL(po.LateFee, 0) - ISNULL(po.LateFee_Discount, 0)
                 - ISNULL(po.PaidAmount, 0) >= u.Amount - 0.005 THEN 1 ELSE 0 END AS DueAgain,
       0 AS PaidAgain
INTO   #po
FROM   #unk AS u
INNER JOIN dbo.Income_Roles AS r ON r.Role = u.Role AND r.SchoolID = @SchoolID
INNER JOIN dbo.Income_PayOrder AS po ON po.SchoolID = @SchoolID AND po.RoleID = r.RoleID
                                    AND po.PayFor = u.PayFor AND po.EducationYearID = u.EducationYearID
INNER JOIN dbo.StudentsClass AS sc ON sc.StudentClassID = po.StudentClassID
INNER JOIN dbo.CreateClass AS cc ON cc.ClassID = sc.ClassID AND ISNULL(cc.Class, N'') = ISNULL(u.Class, N'');

UPDATE p SET PaidAgain = 1      -- (#po is a temp table)
FROM   #po AS p
WHERE  EXISTS (SELECT 1 FROM dbo.Income_PaymentRecord AS pr
               WHERE pr.StudentID = p.StudentID AND pr.SchoolID = @SchoolID AND pr.PayOrderID = p.PayOrderID
                 AND (pr.PaidDate >= p.DeletedAt OR CAST(pr.PaidDate AS date) = p.PaidDate));

;WITH need AS (SELECT GroupKey, COUNT(*) AS N FROM #unk GROUP BY GroupKey),
cand AS (
    SELECT p.GroupKey, p.StudentID, MAX(p.DueAgain) AS DueAgain, MAX(p.PaidAgain) AS PaidAgain
    FROM #po AS p
    WHERE p.DueAgain = 1 OR p.PaidAgain = 1
    GROUP BY p.GroupKey, p.StudentID
    HAVING COUNT(DISTINCT p.AccountLogID) = (SELECT n.N FROM need AS n WHERE n.GroupKey = p.GroupKey)),
ranked AS (
    SELECT c.*, COUNT(*) OVER (PARTITION BY c.GroupKey) AS Possible,
           ROW_NUMBER() OVER (PARTITION BY c.GroupKey ORDER BY c.PaidAgain DESC, c.StudentID) AS rn
    FROM cand AS c)
SELECT  N'R4 possible student'                          AS [Result],
        CASE WHEN rk.GroupKey NOT LIKE N'batch-%' THEN rk.GroupKey
             WHEN gp.GuessSn IS NOT NULL THEN gp.GuessSn + N' (guess)'
             ELSE N'(unknown) ' + rk.GroupKey END        AS ReceiptNo,
        rk.Possible                                     AS PossibleStudents,
        st.ID                                           AS StudentID,
        st.StudentsName                                 AS StudentName,
        CASE WHEN rk.PaidAgain = 1 THEN N'paid again / same day by another receipt' ELSE N'' END AS PaidAgain,
        CASE WHEN rk.DueAgain = 1 THEN N'now due again' ELSE N'' END AS DueAgain
FROM    ranked AS rk
INNER JOIN dbo.Student AS st ON st.StudentID = rk.StudentID
LEFT JOIN #gap AS gp ON gp.GroupKey = rk.GroupKey
WHERE   rk.rn <= 10
ORDER BY rk.GroupKey, rk.rn;

/* ===== R5 cash side: subtraction rows per account ================================================================= */
SELECT  N'R5 cash log'                                  AS [Result],
        g.AccountID,
        ISNULL(a.AccountName, N'(no account)')          AS AccountName,
        COUNT(*)                                        AS SubtractionRows,
        SUM(g.Amount)                                   AS Subtracted
FROM    #grp AS g
LEFT JOIN dbo.Account AS a ON a.AccountID = g.AccountID
GROUP BY g.AccountID, a.AccountName
UNION ALL
SELECT  N'R5 cash log', NULL, N'TOTAL', COUNT(*), ISNULL(SUM(Amount), 0) FROM #grp;

DROP TABLE #po;
DROP TABLE #unk;
DROP TABLE #gap;
DROP TABLE #m;
DROP TABLE #who;
DROP TABLE #stu;
DROP TABLE #grp;
DROP TABLE #add;
DROP TABLE #del;
