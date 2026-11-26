-- READ-ONLY diagnostic (SELECT only). Which pay orders of a student have payment records?
-- School 1321, student ID 2026133 (Student.ID). Safe to run on the live DB.
DECLARE @SchoolID int = 1321, @StudentCode nvarchar(50) = N'2026133';

SELECT po.PayOrderID, po.PayFor, po.Amount, po.PaidAmount AS PayOrder_PaidAmount, po.EducationYearID,
       COUNT(pr.PaymentRecordID)  AS Record_Count,
       ISNULL(SUM(pr.PaidAmount), 0) AS Record_Total,
       MIN(pr.PaidAmount) AS Record_Min, MAX(pr.PaidAmount) AS Record_Max,
       CASE WHEN COUNT(pr.PaymentRecordID) = 0 THEN 'Deletable'
            WHEN SUM(pr.PaidAmount) = 0       THEN 'Blocked - records net to 0 (zero or +/- reversal pair)'
            ELSE                                   'Blocked - real money recorded' END AS Verdict
FROM dbo.Income_PayOrder po
INNER JOIN dbo.Student s ON s.StudentID = po.StudentID
LEFT JOIN dbo.Income_PaymentRecord pr ON pr.PayOrderID = po.PayOrderID
WHERE po.SchoolID = @SchoolID AND s.SchoolID = @SchoolID AND CAST(s.ID AS nvarchar(50)) = @StudentCode
GROUP BY po.PayOrderID, po.PayFor, po.Amount, po.PaidAmount, po.EducationYearID
ORDER BY po.PayOrderID;

-- Detail of every payment record behind those pay orders.
SELECT pr.PaymentRecordID, pr.PayOrderID, po.PayFor, pr.PaidAmount, pr.PaidDate, pr.*
FROM dbo.Income_PaymentRecord pr
INNER JOIN dbo.Income_PayOrder po ON po.PayOrderID = pr.PayOrderID
INNER JOIN dbo.Student s ON s.StudentID = po.StudentID
WHERE po.SchoolID = @SchoolID AND s.SchoolID = @SchoolID AND CAST(s.ID AS nvarchar(50)) = @StudentCode
ORDER BY pr.PayOrderID, pr.PaymentRecordID;