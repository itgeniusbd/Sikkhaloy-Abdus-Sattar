using System.Data;
using System.Text;
using Microsoft.Data.SqlClient;
using Sikkhaloy.Shared.Accounts;
using Sikkhaloy.Shared.Attendance;
using Sikkhaloy.Shared.Auth;

namespace Sikkhaloy.SyncApi.Services;

public sealed class PaymentSmsService
{
    private readonly EduConnectionFactory _connections;
    private readonly ReportsService _reports;
    private readonly LocalOfficeMode _local;
    private readonly OfficeSmsGateway _gateway;
    private readonly Push.PushNotifier _push;

    public PaymentSmsService(
        EduConnectionFactory connections, ReportsService reports, LocalOfficeMode local, OfficeSmsGateway gateway,
        Push.PushNotifier push)
    {
        _connections = connections;
        _reports = reports;
        _local = local;
        _gateway = gateway;
        _push = push;
    }

    public async Task<PaymentSmsSettingDto> GetSettingAsync(SessionSnapshot session, CancellationToken cancellationToken)
    {
        var dto = new PaymentSmsSettingDto();
        await using var con = _connections.Create();
        await con.OpenAsync(cancellationToken);
        await using (var cmd = new SqlCommand(
                         "SELECT TOP 1 PAY_Buttton_SMS_Enable_Disable FROM dbo.Account WHERE SchoolID = @SchoolID", con))
        {
            cmd.Parameters.AddWithValue("@SchoolID", session.SchoolID);
            var value = await cmd.ExecuteScalarAsync(cancellationToken);
            dto.Active = value is not null and not DBNull && Convert.ToInt32(value) == 1;
        }
        await using (var bal = new SqlCommand("SELECT TOP 1 SMS_Balance FROM dbo.SMS WHERE SchoolID = @SchoolID", con))
        {
            bal.Parameters.AddWithValue("@SchoolID", session.SchoolID);
            var value = await bal.ExecuteScalarAsync(cancellationToken);
            dto.Balance = value is null or DBNull ? 0 : Convert.ToInt32(value);
        }
        return dto;
    }

    public async Task SaveSettingAsync(SessionSnapshot session, bool active, CancellationToken cancellationToken)
    {
        await using var con = _connections.Create();
        await con.OpenAsync(cancellationToken);
        await using var cmd = new SqlCommand("""
UPDATE dbo.Account SET PAY_Buttton_SMS_Enable_Disable = @V WHERE SchoolID = @SchoolID
""", con);
        cmd.Parameters.AddWithValue("@V", active ? 1 : 0);
        cmd.Parameters.AddWithValue("@SchoolID", session.SchoolID);
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<AccountsResult> SendReceiptAsync(SessionSnapshot session, int moneyReceiptId, CancellationToken cancellationToken)
    {
        if (moneyReceiptId <= 0)
            return new AccountsResult { Error = "acc.needReceipt" };
        await using var con = _connections.Create();
        await con.OpenAsync(cancellationToken);
        string phone = "", studentCode = "", studentName = "", receiptNo = "";
        int studentId = 0;
        decimal amount = 0;
        var details = new StringBuilder();
        await using (var cmd = new SqlCommand("""
SELECT mr.MoneyReceiptID, CAST(mr.MoneyReceipt_SN AS nvarchar(20)) AS ReceiptNo, ISNULL(mr.TotalAmount, 0) AS TotalAmount,
       mr.StudentID, ISNULL(s.ID, N'') AS StudentCode, ISNULL(s.StudentsName, N'') AS StudentName,
       ISNULL(s.SMSPhoneNo, N'') AS Phone
FROM dbo.Income_MoneyReceipt AS mr
INNER JOIN dbo.Student AS s ON mr.StudentID = s.StudentID
WHERE mr.MoneyReceiptID = @MID AND mr.SchoolID = @SchoolID
""", con))
        {
            cmd.Parameters.AddWithValue("@MID", moneyReceiptId);
            cmd.Parameters.AddWithValue("@SchoolID", session.SchoolID);
            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
                return new AccountsResult { Error = "acc.empty" };
            receiptNo = reader["ReceiptNo"]?.ToString() ?? "";
            amount = reader["TotalAmount"] is DBNull ? 0 : Convert.ToDecimal(reader["TotalAmount"]);
            studentId = Convert.ToInt32(reader["StudentID"]);
            studentCode = reader["StudentCode"]?.ToString() ?? "";
            studentName = reader["StudentName"]?.ToString() ?? "";
            phone = reader["Phone"]?.ToString() ?? "";
        }
        await using (var lines = new SqlCommand("""
SELECT r.Role, pr.PayFor
FROM dbo.Income_PaymentRecord AS pr
INNER JOIN dbo.Income_Roles AS r ON pr.RoleID = r.RoleID
WHERE pr.MoneyReceiptID = @MID AND pr.SchoolID = @SchoolID
ORDER BY pr.PayOrderID
""", con))
        {
            lines.Parameters.AddWithValue("@MID", moneyReceiptId);
            lines.Parameters.AddWithValue("@SchoolID", session.SchoolID);
            await using var reader = await lines.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                details.Append(", ").Append(reader["Role"]).Append(": ").Append(reader["PayFor"]);
        }

        return await SendCoreAsync(session, studentId, studentCode, studentName, phone, amount, receiptNo,
            details.ToString(), cancellationToken);
    }

    public async Task<AccountsResult> SendInventorySaleAsync(SessionSnapshot session, int saleId, CancellationToken cancellationToken, bool sendSms = true)
    {
        if (saleId <= 0)
            return new AccountsResult { Error = "acc.needReceipt" };

        await using var con = _connections.Create();
        await con.OpenAsync(cancellationToken);
        string phone = "", studentCode = "", party = "", receiptNo = "";
        int studentId = 0;
        decimal amount = 0, due = 0;
        var details = new StringBuilder();
        await using (var cmd = new SqlCommand("""
SELECT d.SaleID, ISNULL(d.InvoiceNo, N'') AS InvoiceNo, ISNULL(d.Total, 0) AS Total,
       ISNULL(d.PaidAmount, CASE WHEN ISNULL(d.ExtraIncomeID, 0) > 0 THEN d.Total ELSE 0 END) AS PaidAmount,
       ISNULL(NULLIF(LTRIM(RTRIM(cust.Name)), N''), ISNULL(d.Customer, N'')) AS Party,
       ISNULL(NULLIF(LTRIM(RTRIM(cust.Phone)), N''), ISNULL(s.SMSPhoneNo, N'')) AS Phone,
       ISNULL(cust.StudentID, 0) AS StudentID,
       ISNULL(NULLIF(LTRIM(RTRIM(cust.StudentCode)), N''), ISNULL(s.ID, N'')) AS StudentCode
FROM dbo.Inv_Sale AS d
LEFT JOIN dbo.Inv_Customer AS cust ON cust.CustomerID = d.CustomerID AND cust.SchoolID = d.SchoolID
LEFT JOIN dbo.Student AS s ON s.StudentID = cust.StudentID
WHERE d.SaleID = @ID AND d.SchoolID = @SchoolID
""", con))
        {
            cmd.Parameters.AddWithValue("@ID", saleId);
            cmd.Parameters.AddWithValue("@SchoolID", session.SchoolID);
            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
                return new AccountsResult { Error = "inv.empty" };
            receiptNo = reader["InvoiceNo"]?.ToString() ?? "";
            if (string.IsNullOrWhiteSpace(receiptNo))
                receiptNo = saleId.ToString();
            var total = reader["Total"] is DBNull ? 0 : Convert.ToDecimal(reader["Total"]);
            var paid = reader["PaidAmount"] is DBNull ? 0 : Convert.ToDecimal(reader["PaidAmount"]);
            amount = paid > 0 ? paid : total;
            due = Math.Max(0, total - paid);
            party = reader["Party"]?.ToString() ?? "";
            phone = reader["Phone"]?.ToString() ?? "";
            studentId = reader["StudentID"] is DBNull ? 0 : Convert.ToInt32(reader["StudentID"]);
            studentCode = reader["StudentCode"]?.ToString() ?? "";
        }
        await using (var lines = new SqlCommand("""
SELECT i.Name, l.Qty
FROM dbo.Inv_SaleLine AS l
INNER JOIN dbo.Inv_Item AS i ON i.ItemID = l.ItemID
WHERE l.SaleID = @ID
ORDER BY l.SaleLineID
""", con))
        {
            lines.Parameters.AddWithValue("@ID", saleId);
            await using var reader = await lines.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var qty = reader["Qty"] is DBNull ? 0 : Convert.ToDecimal(reader["Qty"]);
                details.Append(", ").Append(reader["Name"]);
                if (qty > 0)
                    details.Append(" x").Append(Fmt(qty));
            }
        }

        if (studentId > 0)
        {
            await _push.NotifyPaymentAsync(session, studentId, studentCode, party, amount, receiptNo, false,
                cancellationToken, details.ToString(), due, "sale");
        }
        if (!sendSms)
            return new AccountsResult { Succeeded = true };

        phone = (phone ?? "").Trim();
        if (!IsValidBdMobile(phone))
            return new AccountsResult { Error = "acc.smsNoPhone" };

        var template = await ReadTemplateAsync(con, session.SchoolID, cancellationToken);
        var school = await SessionSchool.ResolveNameAsync(session, con, cancellationToken);
        var name = string.IsNullOrWhiteSpace(party) ? school : party;
        var idText = string.IsNullOrWhiteSpace(studentCode) ? receiptNo : studentCode;
        var msg = BuildMessage(template, name, idText, amount, receiptNo, details.ToString(), due, school);
        var count = SmsCount(msg);
        var balance = 0;
        await using (var bal = new SqlCommand("SELECT TOP 1 SMS_Balance FROM dbo.SMS WHERE SchoolID = @SchoolID", con))
        {
            bal.Parameters.AddWithValue("@SchoolID", session.SchoolID);
            var value = await bal.ExecuteScalarAsync(cancellationToken);
            balance = value is null or DBNull ? 0 : Convert.ToInt32(value);
        }
        if (balance < count)
            return new AccountsResult { Error = "acc.smsLow" };

        var response = await PostGatewayAsync(phone, msg, cancellationToken);
        if (string.IsNullOrWhiteSpace(response))
            return new AccountsResult { Error = "acc.smsFail" };

        var smsId = Guid.NewGuid();
        await using (var ins = new SqlCommand("""
INSERT INTO dbo.SMS_Send_Record
    (SMS_Send_ID, PhoneNumber, TextSMS, TextCount, SMSCount, PurposeOfSMS, Status, Date, SMS_Response)
VALUES
    (@ID, @Phone, @Text, @Len, @Count, N'Inventory Sale', @Status, GETDATE(), @Resp)
""", con))
        {
            ins.Parameters.AddWithValue("@ID", smsId);
            ins.Parameters.AddWithValue("@Phone", phone);
            ins.Parameters.AddWithValue("@Text", msg);
            ins.Parameters.AddWithValue("@Len", msg.Length);
            ins.Parameters.AddWithValue("@Count", count);
            ins.Parameters.AddWithValue("@Status", _local.IsLocal ? "Local" : "Sent");
            ins.Parameters.AddWithValue("@Resp", response);
            await ins.ExecuteNonQueryAsync(cancellationToken);
        }
        if (studentId > 0)
        {
            await using var other = new SqlCommand("""
INSERT INTO dbo.SMS_OtherInfo (SMS_Send_ID, SchoolID, StudentID, EducationYearID)
VALUES (@ID, @SchoolID, @SID, @YearID)
""", con);
            other.Parameters.AddWithValue("@ID", smsId);
            other.Parameters.AddWithValue("@SchoolID", session.SchoolID);
            other.Parameters.AddWithValue("@SID", studentId);
            other.Parameters.AddWithValue("@YearID", session.EducationYearID);
            await other.ExecuteNonQueryAsync(cancellationToken);
        }
        return new AccountsResult { Succeeded = true, Saved = count };
    }

    public async Task<AccountsResult> SendDueSmsAsync(SessionSnapshot session, DueSmsRequest request, CancellationToken cancellationToken)
    {
        var ids = (request.Ids ?? [])
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (ids.Count == 0)
            return new AccountsResult { Error = "rpt.needSelect" };

        await using var con = _connections.Create();
        await con.OpenAsync(cancellationToken);
        var template = await ReadDueTemplateAsync(con, session.SchoolID, cancellationToken);
        var school = await SessionSchool.ResolveNameAsync(session, con, cancellationToken);
        var balance = 0;
        await using (var bal = new SqlCommand("SELECT TOP 1 SMS_Balance FROM dbo.SMS WHERE SchoolID = @SchoolID", con))
        {
            bal.Parameters.AddWithValue("@SchoolID", session.SchoolID);
            var value = await bal.ExecuteScalarAsync(cancellationToken);
            balance = value is null or DBNull ? 0 : Convert.ToInt32(value);
        }

        // Two independent buttons: SMS only, or push only (the push needs no SMS balance and no phone number).
        var pushOnly = string.Equals(request.Channel, "push", StringComparison.OrdinalIgnoreCase);
        var summary = new DueSendSummary { Selected = ids.Count, SmsBalance = balance, PushOnly = pushOnly };
        var jobs = new List<(int StudentId, string Phone, string Message, int Count)>();
        var duePushes = new List<(int StudentId, string Code, string Name, decimal Due, string Details, string ClassName, string RollNo)>();
        foreach (var id in ids)
        {
            var detail = await _reports.GetDueDetailsAsync(session, id, request.RoleId, cancellationToken);
            if (detail.StudentID <= 0)
                detail = await LookupStudentAsync(con, session.SchoolID, id, cancellationToken);
            if (detail.StudentID <= 0)
            {
                summary.NoDue++;
                jobs.Add((0, "", "", 0));
                continue;
            }
            if (detail.Due <= 0)
            {
                summary.NoDue++;
                jobs.Add((0, "", "", 0));
                continue;
            }
            var phone = (detail.Phone ?? "").Trim();
            var dueDetails = string.Join(", ", detail.Lines.Select(x =>
                $"{x.Role}: {x.PayFor} - {Fmt(x.Due)} Tk"));
            var msg = BuildDueMessage(template, detail.Name, detail.ID, detail.Due, dueDetails, school, detail.ClassName, detail.RollNo);
            // The push always carries every head (খাত) and month, even when the SMS template leaves {DueDetails} out.
            duePushes.Add((detail.StudentID, detail.ID, detail.Name, detail.Due,
                string.Join(", ", detail.Lines.Select(x => $"{x.Role}: {x.PayFor} - {Fmt(x.Due)} টাকা")),
                detail.ClassName ?? "", detail.RollNo ?? ""));
            if (!IsValidBdMobile(phone))
            {
                summary.NoPhone++;
                jobs.Add((detail.StudentID, phone, msg, 0));
                continue;
            }
            jobs.Add((detail.StudentID, phone, msg, SmsCount(msg)));
        }

        // Push-only button: free push (text or voice by the school's payment mode), whatever the SMS balance or phone numbers are.
        // The SMS button never sends a push.
        if (pushOnly)
        {
            await SendDuePushesAsync(session, duePushes, summary, cancellationToken);
            return new AccountsResult { Succeeded = summary.PushQueued > 0, Count = summary.PushQueued, Summary = summary };
        }

        var needed = jobs.Sum(x => x.Count);
        summary.SmsNeeded = needed;
        if (needed == 0)
            return new AccountsResult { Succeeded = false, Failed = ids.Count, Error = "acc.smsNoPhone", Summary = summary };
        if (balance < needed)
        {
            summary.SmsLowBalance = true;
            return new AccountsResult { Succeeded = false, Error = "acc.smsLow", Count = balance, Summary = summary };
        }

        var sent = 0;
        var failed = 0;
        foreach (var job in jobs)
        {
            if (job.Count <= 0 || string.IsNullOrWhiteSpace(job.Phone))
            {
                failed++;
                continue;
            }
            var call = await PostGatewayAsync(job.Phone, job.Message, cancellationToken);
            if (string.IsNullOrWhiteSpace(call))
            {
                failed++;
                continue;
            }
            var smsId = Guid.NewGuid();
            await using (var ins = new SqlCommand("""
INSERT INTO dbo.SMS_Send_Record
    (SMS_Send_ID, PhoneNumber, TextSMS, TextCount, SMSCount, PurposeOfSMS, Status, Date, SMS_Response)
VALUES
    (@ID, @Phone, @Text, @Len, @Count, N'Due SMS', @Status, GETDATE(), @Resp)
""", con))
            {
                ins.Parameters.AddWithValue("@ID", smsId);
                ins.Parameters.AddWithValue("@Phone", job.Phone);
                ins.Parameters.AddWithValue("@Text", job.Message);
                ins.Parameters.AddWithValue("@Len", job.Message.Length);
                ins.Parameters.AddWithValue("@Count", job.Count);
                ins.Parameters.AddWithValue("@Status", _local.IsLocal ? "Local" : "Sent");
                ins.Parameters.AddWithValue("@Resp", call);
                await ins.ExecuteNonQueryAsync(cancellationToken);
            }
            await using (var other = new SqlCommand("""
INSERT INTO dbo.SMS_OtherInfo (SMS_Send_ID, SchoolID, StudentID, EducationYearID)
VALUES (@ID, @SchoolID, @SID, @YearID)
""", con))
            {
                other.Parameters.AddWithValue("@ID", smsId);
                other.Parameters.AddWithValue("@SchoolID", session.SchoolID);
                other.Parameters.AddWithValue("@SID", job.StudentId);
                other.Parameters.AddWithValue("@YearID", session.EducationYearID);
                await other.ExecuteNonQueryAsync(cancellationToken);
            }
            sent++;
        }

        summary.SmsSent = sent;
        summary.SmsFailed = failed - summary.NoDue - summary.NoPhone;
        if (summary.SmsFailed < 0)
            summary.SmsFailed = 0;
        return new AccountsResult { Succeeded = sent > 0, Saved = sent, Failed = failed, Count = sent, Summary = summary };
    }

    private async Task SendDuePushesAsync(
        SessionSnapshot session, List<(int StudentId, string Code, string Name, decimal Due, string Details, string ClassName, string RollNo)> duePushes,
        DueSendSummary summary, CancellationToken cancellationToken)
    {
        foreach (var due in duePushes)
        {
            var pushed = await _push.NotifyStudentDueAsync(session, due.StudentId, due.Code, due.Name, due.Due, due.Details, cancellationToken, null, due.ClassName, due.RollNo);
            summary.PushMode = pushed.Mode;
            switch (pushed.Status)
            {
                case "queued":
                    summary.PushQueued++;
                    if (pushed.Devices == 0)
                        summary.PushNoDevice++;
                    break;
                case "dup":
                    summary.PushDuplicate++;
                    break;
                case "off":
                    summary.PushOff = "off";
                    break;
                case "payment":
                    summary.PushOff = "payment";
                    break;
            }
        }
    }

    /// <summary>
    /// Read-only preview of <see cref="SendDueSmsAsync"/> (same template and message rules) for the AI confirm card:
    /// one sample message, valid/invalid phone counts and the total SMS parts. Sends nothing.
    /// </summary>
    public async Task<DueSmsPreview> PreviewDueSmsAsync(SessionSnapshot session, IReadOnlyList<string> ids, string? roleId, CancellationToken cancellationToken)
    {
        var preview = new DueSmsPreview();
        if (ids.Count == 0)
            return preview;
        await using var con = _connections.Create();
        await con.OpenAsync(cancellationToken);
        var template = await ReadDueTemplateAsync(con, session.SchoolID, cancellationToken);
        var school = await SessionSchool.ResolveNameAsync(session, con, cancellationToken);
        await using (var bal = new SqlCommand("SELECT TOP 1 SMS_Balance FROM dbo.SMS WHERE SchoolID = @SchoolID", con))
        {
            bal.Parameters.AddWithValue("@SchoolID", session.SchoolID);
            var value = await bal.ExecuteScalarAsync(cancellationToken);
            preview.Balance = value is null or DBNull ? 0 : Convert.ToInt32(value);
        }
        foreach (var id in ids)
        {
            var detail = await _reports.GetDueDetailsAsync(session, id, roleId, cancellationToken);
            if (detail.StudentID <= 0 || detail.Due <= 0)
            {
                preview.Skipped++;
                continue;
            }
            var dueDetails = string.Join(", ", detail.Lines.Select(x => $"{x.Role}: {x.PayFor} - {Fmt(x.Due)} Tk"));
            var msg = BuildDueMessage(template, detail.Name, detail.ID, detail.Due, dueDetails, school, detail.ClassName, detail.RollNo);
            if (!IsValidBdMobile((detail.Phone ?? "").Trim()))
            {
                preview.InvalidPhones++;
                continue;
            }
            preview.ValidPhones++;
            preview.TotalParts += SmsCount(msg);
            preview.Sample ??= msg;
        }
        preview.HasTemplate = !string.IsNullOrWhiteSpace(template);
        return preview;
    }

    public async Task TrySendAfterCollectAsync(
        SessionSnapshot session, int studentId, string studentCode, string studentName, string? phone,
        decimal amount, string receiptNo, string details, CancellationToken cancellationToken)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(phone) || string.IsNullOrWhiteSpace(studentName) || string.IsNullOrWhiteSpace(studentCode))
            {
                await using var con = _connections.Create();
                await con.OpenAsync(cancellationToken);
                await using var cmd = new SqlCommand(
                    "SELECT ID, StudentsName, SMSPhoneNo FROM dbo.Student WHERE StudentID = @SID AND SchoolID = @SchoolID", con);
                cmd.Parameters.AddWithValue("@SID", studentId);
                cmd.Parameters.AddWithValue("@SchoolID", session.SchoolID);
                await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
                if (await reader.ReadAsync(cancellationToken))
                {
                    studentCode = reader["ID"]?.ToString() ?? studentCode;
                    studentName = reader["StudentsName"]?.ToString() ?? studentName;
                    phone = reader["SMSPhoneNo"]?.ToString() ?? phone;
                }
            }
            await SendCoreAsync(session, studentId, studentCode, studentName, phone ?? "", amount, receiptNo, details, cancellationToken);
        }
        catch
        {
        }
    }

    /// <summary>
    /// After a fee collection (background): free Web Push to the student's devices, then the receipt SMS when
    /// <paramref name="sendSms"/> - unless the school turned on "পুশ গেলে SMS পাঠাবে না" and a device accepted the push.
    /// </summary>
    public async Task TryNotifyAfterCollectAsync(
        SessionSnapshot session, int studentId, decimal amount, string receiptNo, string details, bool sendSms,
        CancellationToken cancellationToken, bool sendPush = true)
    {
        if (!sendPush && !sendSms)
            return;
        string code = "", name = "";
        decimal due = 0;
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(cancellationToken);
            await using var cmd = new SqlCommand(
                "SELECT ID, StudentsName FROM dbo.Student WHERE StudentID = @SID AND SchoolID = @SchoolID", con);
            cmd.Parameters.AddWithValue("@SID", studentId);
            cmd.Parameters.AddWithValue("@SchoolID", session.SchoolID);
            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            if (await reader.ReadAsync(cancellationToken))
            {
                code = reader["ID"]?.ToString() ?? "";
                name = reader["StudentsName"]?.ToString() ?? "";
            }
            await reader.CloseAsync();
            if (!string.IsNullOrWhiteSpace(code))
                due = await CurrentDueAsync(con, code, session.SchoolID, cancellationToken);
        }
        catch
        {
        }
        // push and SMS are separate switches on the collect page: no push when the push switch is off
        var pushed = sendPush && await _push.NotifyPaymentAsync(
            session, studentId, code, name, amount, receiptNo, sendSms, cancellationToken, details, due);
        if (!sendSms || pushed)
            return;
        await TrySendAfterCollectAsync(session, studentId, "", "", "", amount, receiptNo, details, cancellationToken);
    }

    private async Task<AccountsResult> SendCoreAsync(
        SessionSnapshot session, int studentId, string studentCode, string studentName, string phone,
        decimal amount, string receiptNo, string details, CancellationToken cancellationToken)
    {
        phone = (phone ?? "").Trim();
        if (!IsValidBdMobile(phone))
            return new AccountsResult { Error = "acc.smsNoPhone" };

        await using var con = _connections.Create();
        await con.OpenAsync(cancellationToken);
        var template = await ReadTemplateAsync(con, session.SchoolID, cancellationToken);
        var due = await CurrentDueAsync(con, studentCode, session.SchoolID, cancellationToken);
        var school = await SessionSchool.ResolveNameAsync(session, con, cancellationToken);
        var msg = BuildMessage(template, studentName, studentCode, amount, receiptNo, details, due, school);
        var count = SmsCount(msg);
        var balance = 0;
        await using (var bal = new SqlCommand("SELECT TOP 1 SMS_Balance FROM dbo.SMS WHERE SchoolID = @SchoolID", con))
        {
            bal.Parameters.AddWithValue("@SchoolID", session.SchoolID);
            var value = await bal.ExecuteScalarAsync(cancellationToken);
            balance = value is null or DBNull ? 0 : Convert.ToInt32(value);
        }
        if (balance < count)
            return new AccountsResult { Error = "acc.smsLow" };

        var response = await PostGatewayAsync(phone, msg, cancellationToken);
        if (string.IsNullOrWhiteSpace(response))
            return new AccountsResult { Error = "acc.smsFail" };

        var smsId = Guid.NewGuid();
        await using (var ins = new SqlCommand("""
INSERT INTO dbo.SMS_Send_Record
    (SMS_Send_ID, PhoneNumber, TextSMS, TextCount, SMSCount, PurposeOfSMS, Status, Date, SMS_Response)
VALUES
    (@ID, @Phone, @Text, @Len, @Count, N'Payment Collection', @Status, GETDATE(), @Resp)
""", con))
        {
            ins.Parameters.AddWithValue("@ID", smsId);
            ins.Parameters.AddWithValue("@Phone", phone);
            ins.Parameters.AddWithValue("@Text", msg);
            ins.Parameters.AddWithValue("@Len", msg.Length);
            ins.Parameters.AddWithValue("@Count", count);
            ins.Parameters.AddWithValue("@Status", _local.IsLocal ? "Local" : "Sent");
            ins.Parameters.AddWithValue("@Resp", response);
            await ins.ExecuteNonQueryAsync(cancellationToken);
        }
        await using (var other = new SqlCommand("""
INSERT INTO dbo.SMS_OtherInfo (SMS_Send_ID, SchoolID, StudentID, EducationYearID)
VALUES (@ID, @SchoolID, @SID, @YearID)
""", con))
        {
            other.Parameters.AddWithValue("@ID", smsId);
            other.Parameters.AddWithValue("@SchoolID", session.SchoolID);
            other.Parameters.AddWithValue("@SID", studentId);
            other.Parameters.AddWithValue("@YearID", session.EducationYearID);
            await other.ExecuteNonQueryAsync(cancellationToken);
        }
        return new AccountsResult { Succeeded = true, Saved = count };
    }

    public async Task<AccountsResult> SendPlainSmsAsync(
        SessionSnapshot session, string phone, string message, string purpose, CancellationToken cancellationToken)
    {
        phone = (phone ?? "").Trim();
        if (!IsValidBdMobile(phone))
            return new AccountsResult { Error = "rpt.invalidPhone" };

        await using var con = _connections.Create();
        await con.OpenAsync(cancellationToken);
        var count = SmsCount(message);
        var balance = 0;
        await using (var bal = new SqlCommand("SELECT TOP 1 SMS_Balance FROM dbo.SMS WHERE SchoolID = @SchoolID", con))
        {
            bal.Parameters.AddWithValue("@SchoolID", session.SchoolID);
            var value = await bal.ExecuteScalarAsync(cancellationToken);
            balance = value is null or DBNull ? 0 : Convert.ToInt32(value);
        }
        if (balance < count)
            return new AccountsResult { Error = "acc.smsLow" };

        var response = await PostGatewayAsync(phone, message, cancellationToken);
        if (string.IsNullOrWhiteSpace(response))
            return new AccountsResult { Error = "acc.smsFail" };

        var smsId = Guid.NewGuid();
        await using (var ins = new SqlCommand("""
INSERT INTO dbo.SMS_Send_Record
    (SMS_Send_ID, PhoneNumber, TextSMS, TextCount, SMSCount, PurposeOfSMS, Status, Date, SMS_Response)
VALUES
    (@ID, @Phone, @Text, @Len, @Count, @Purpose, @Status, GETDATE(), @Resp)
""", con))
        {
            ins.Parameters.AddWithValue("@ID", smsId);
            ins.Parameters.AddWithValue("@Phone", phone);
            ins.Parameters.AddWithValue("@Text", message);
            ins.Parameters.AddWithValue("@Len", message.Length);
            ins.Parameters.AddWithValue("@Count", count);
            ins.Parameters.AddWithValue("@Purpose", purpose);
            ins.Parameters.AddWithValue("@Status", _local.IsLocal ? "Local" : "Sent");
            ins.Parameters.AddWithValue("@Resp", response);
            await ins.ExecuteNonQueryAsync(cancellationToken);
        }
        return new AccountsResult { Succeeded = true, Saved = count };
    }

    private static async Task<CurrentDueStudentDetailDto> LookupStudentAsync(
        SqlConnection con, int schoolId, string studentCode, CancellationToken cancellationToken)
    {
        var dto = new CurrentDueStudentDetailDto { ID = studentCode };
        await using var cmd = new SqlCommand("""
SELECT TOP 1 StudentID, ID, StudentsName, SMSPhoneNo
FROM dbo.Student
WHERE SchoolID = @SchoolID AND ID = @ID AND Status = N'Active'
""", con);
        cmd.Parameters.AddWithValue("@SchoolID", schoolId);
        cmd.Parameters.AddWithValue("@ID", studentCode);
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
            return dto;
        dto.StudentID = Convert.ToInt32(reader["StudentID"]);
        dto.ID = reader["ID"]?.ToString() ?? studentCode;
        dto.Name = reader["StudentsName"]?.ToString() ?? "";
        dto.Phone = reader["SMSPhoneNo"]?.ToString() ?? "";
        return dto;
    }

    internal static async Task<string?> ReadDueTemplateAsync(SqlConnection con, int schoolId, CancellationToken cancellationToken)
    {
        try
        {
            await using var cmd = new SqlCommand("""
SELECT TOP 1 MessageTemplate
FROM dbo.SMS_Template
WHERE SchoolID = @SchoolID
  AND ISNULL(TemplateType, N'') NOT LIKE N'%Donor%'
  AND ISNULL(TemplateCategory, N'') NOT LIKE N'%Donor%'
  AND (
        TemplateType = N'Due'
        OR ISNULL(TemplateCategory, N'') = N'Due'
        OR TemplateType LIKE N'%Due%'
        OR ISNULL(TemplateCategory, N'') LIKE N'%Due%'
      )
ORDER BY CASE WHEN ISNULL(IsActive, 1) = 1 THEN 0 ELSE 1 END,
         CASE WHEN TemplateType = N'Due' THEN 0
              WHEN ISNULL(TemplateCategory, N'') = N'Due' THEN 1
              ELSE 2 END,
         CreatedDate DESC
""", con);
            cmd.Parameters.AddWithValue("@SchoolID", schoolId);
            return (await cmd.ExecuteScalarAsync(cancellationToken))?.ToString();
        }
        catch
        {
            try
            {
                await using var cmd = new SqlCommand("""
SELECT TOP 1 MessageTemplate
FROM dbo.SMS_Template
WHERE SchoolID = @SchoolID
  AND ISNULL(TemplateType, N'') NOT LIKE N'%Donor%'
  AND TemplateType LIKE N'%Due%'
ORDER BY CASE WHEN TemplateType = N'Due' THEN 0 ELSE 1 END, CreatedDate DESC
""", con);
                cmd.Parameters.AddWithValue("@SchoolID", schoolId);
                return (await cmd.ExecuteScalarAsync(cancellationToken))?.ToString();
            }
            catch
            {
                return null;
            }
        }
    }

    internal static string BuildDueMessage(
        string? template, string name, string id, decimal totalDue, string dueDetails, string school,
        string? className = null, string? rollNo = null)
    {
        var dueText = Fmt(totalDue);
        if (!string.IsNullOrWhiteSpace(template))
        {
            var details = (dueDetails ?? "").Trim().TrimStart(',').TrimEnd(',').Trim();
            var cls = (className ?? "").Trim();
            var roll = (rollNo ?? "").Trim();
            var msg = template
                .Replace("{StudentName}", name)
                .Replace("{ID}", id)
                .Replace("{TotalDue}", dueText)
                .Replace("{Amount}", dueText)
                .Replace("{Class}", cls)
                .Replace("{RollNo}", roll)
                .Replace("{Roll}", roll)
                .Replace("{SchoolName}", school);
            if (!string.IsNullOrWhiteSpace(details))
                msg = msg.Replace("{DueDetails}", details);
            else
                msg = msg.Replace(", {DueDetails}", "").Replace("{DueDetails}", "");
            return msg.Replace("**", "");
        }
        return $"Dear, {name}, ID:{id}. You've Due Payment: {dueText} Tk. Regards, {school}";
    }

    private static string Fmt(decimal amount) =>
        amount == decimal.Truncate(amount)
            ? decimal.Truncate(amount).ToString("0")
            : amount.ToString("0.00");

    internal static async Task<string?> ReadTemplateAsync(SqlConnection con, int schoolId, CancellationToken cancellationToken)
    {
        try
        {
            await using var cmd = new SqlCommand("""
SELECT TOP 1 MessageTemplate
FROM dbo.SMS_Template
WHERE SchoolID = @SchoolID AND TemplateType = N'Payment' AND ISNULL(IsActive, 1) = 1
ORDER BY CreatedDate DESC
""", con);
            cmd.Parameters.AddWithValue("@SchoolID", schoolId);
            return (await cmd.ExecuteScalarAsync(cancellationToken))?.ToString();
        }
        catch
        {
            return null;
        }
    }

    private static async Task<decimal> CurrentDueAsync(SqlConnection con, string studentCode, int schoolId, CancellationToken cancellationToken)
    {
        await using var cmd = new SqlCommand("""
SELECT ISNULL(SUM(
    ISNULL(po.Amount,0)+ISNULL(po.LateFee,0)-ISNULL(po.Discount,0)-ISNULL(po.PaidAmount,0)-ISNULL(po.LateFee_Discount,0)
), 0)
FROM dbo.Income_PayOrder AS po
INNER JOIN dbo.Student AS st ON po.StudentID = st.StudentID
WHERE st.ID = @ID AND st.SchoolID = @SchID AND po.SchoolID = @SchID
  AND po.Status = N'Due'
  AND (
    po.EndDate < GETDATE()
    OR EXISTS (
      SELECT 1 FROM dbo.Income_Roles AS invr
      WHERE invr.RoleID = po.RoleID AND invr.Role = N'Inventory Sale'
    )
  )
""", con);
        cmd.Parameters.AddWithValue("@ID", studentCode);
        cmd.Parameters.AddWithValue("@SchID", schoolId);
        var value = await cmd.ExecuteScalarAsync(cancellationToken);
        return value is null or DBNull ? 0 : Convert.ToDecimal(value);
    }

    internal static string BuildMessage(
        string? template, string name, string id, decimal amount, string receiptNo, string details, decimal due, string school)
    {
        var paid = amount == decimal.Truncate(amount) ? decimal.Truncate(amount).ToString("0") : amount.ToString("0.00");
        var dueText = due == decimal.Truncate(due) ? decimal.Truncate(due).ToString("0") : due.ToString("0.00");
        var payFor = (details ?? "").Trim().TrimStart(',').Trim();
        if (!string.IsNullOrWhiteSpace(template))
        {
            return template
                .Replace("{StudentName}", name)
                .Replace("{ID}", id)
                .Replace("{Amount}", paid)
                .Replace("{ReceiptNo}", receiptNo)
                .Replace("{CurrentDue}", dueText)
                .Replace("{PaymentDetails}", payFor)
                .Replace("{Session}", "")
                .Replace("{SchoolName}", school);
        }
        return $"Congrats! (ID: {id}) {name}. You've Paid: {paid} Tk. Receipt No: {receiptNo}. Regards, {school}";
    }

    private static int SmsCount(string text)
    {
        var unicode = text.Any(ch => ch > 127);
        var size = unicode ? 70 : 160;
        return Math.Max(1, (int)Math.Ceiling(text.Length / (double)size));
    }

    private static bool IsValidBdMobile(string phone)
    {
        var digits = new string(phone.Where(char.IsDigit).ToArray());
        return digits.Length == 11 && digits.StartsWith("01", StringComparison.Ordinal)
               || digits.Length == 13 && digits.StartsWith("8801", StringComparison.Ordinal);
    }

    private async Task<string?> PostGatewayAsync(string number, string text, CancellationToken cancellationToken)
    {
        if (_local.IsLocal)
            return "Localhost - not sent to mobile";
        var call = await _gateway.SendAsync(number, text, cancellationToken);
        return string.IsNullOrWhiteSpace(call.Error) ? call.Body : null;
    }

    public async Task TrySendManualAttendanceAsync(
        SessionSnapshot session, SaveStudentManualRequest request, CancellationToken cancellationToken)
    {
        await using var con = _connections.Create();
        await con.OpenAsync(cancellationToken);
        foreach (var row in request.Rows)
        {
            var status = (row.Attendance ?? "").Trim();
            var pushable = Push.PushNotifier.IsPushAttendance(status);
            if (!row.SendSms && !pushable)
                continue;
            try
            {
                var phone = (row.Phone ?? "").Trim();
                var name = row.Name ?? "";
                var code = row.ID ?? "";
                if (string.IsNullOrWhiteSpace(phone) || string.IsNullOrWhiteSpace(name))
                {
                    await using var cmd = new SqlCommand(
                        "SELECT ID, StudentsName, SMSPhoneNo FROM dbo.Student WHERE StudentID = @SID AND SchoolID = @SchoolID", con);
                    cmd.Parameters.AddWithValue("@SID", row.StudentID);
                    cmd.Parameters.AddWithValue("@SchoolID", session.SchoolID);
                    await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
                    if (await reader.ReadAsync(cancellationToken))
                    {
                        code = reader["ID"]?.ToString() ?? code;
                        name = reader["StudentsName"]?.ToString() ?? name;
                        phone = reader["SMSPhoneNo"]?.ToString() ?? phone;
                    }
                }

                // One attendance switch covers entry, exit, late, late absent and absent.
                // "Skip SMS when the push arrived" replaces the SMS only after a device accepts it.
                if (pushable && await _push.NotifyAttendanceAsync(session, row.StudentID, code, name, status, request.AttendanceDate, cancellationToken, request.ScheduleID))
                    continue;
                if (!row.SendSms || status is not ("Abs" or "Late" or "Bunk"))
                    continue;
                if (await AttendanceSmsAlreadySentAsync(con, session, row.StudentID, request.AttendanceDate, cancellationToken))
                    continue;

                if (!IsValidBdMobile(phone))
                    continue;
                var label = status switch
                {
                    "Late" => "Late",
                    "Bunk" => "Bunk",
                    _ => "Absent"
                };
                var reason = (row.Reason ?? "").Trim();
                var school = (session.SchoolName ?? "").Trim();
                var msg = string.IsNullOrWhiteSpace(reason)
                    ? $"{name} (ID: {code}) is marked {label} on {request.AttendanceDate:dd MMM yyyy}. {school}".Trim()
                    : (string.IsNullOrWhiteSpace(school) || reason.Contains(school, StringComparison.OrdinalIgnoreCase)
                        ? reason
                        : $"{reason} {school}");
                var response = await PostGatewayAsync(phone, msg, cancellationToken);
                if (string.IsNullOrWhiteSpace(response))
                    continue;

                var smsId = Guid.NewGuid();
                var count = SmsCount(msg);
                await using (var ins = new SqlCommand("""
INSERT INTO dbo.SMS_Send_Record
    (SMS_Send_ID, PhoneNumber, TextSMS, TextCount, SMSCount, PurposeOfSMS, Status, Date, SMS_Response)
VALUES
    (@ID, @Phone, @Text, @Len, @Count, N'Attendance', @Status, GETDATE(), @Resp)
""", con))
                {
                    ins.Parameters.AddWithValue("@ID", smsId);
                    ins.Parameters.AddWithValue("@Phone", phone);
                    ins.Parameters.AddWithValue("@Text", msg);
                    ins.Parameters.AddWithValue("@Len", msg.Length);
                    ins.Parameters.AddWithValue("@Count", count);
                    ins.Parameters.AddWithValue("@Status", _local.IsLocal ? "Local" : "Sent");
                    ins.Parameters.AddWithValue("@Resp", response);
                    await ins.ExecuteNonQueryAsync(cancellationToken);
                }
                await using var other = new SqlCommand("""
INSERT INTO dbo.SMS_OtherInfo (SMS_Send_ID, SchoolID, StudentID, TeacherID, EducationYearID)
VALUES (@ID, @SchoolID, @SID, @TID, @YearID)
""", con);
                other.Parameters.AddWithValue("@ID", smsId);
                other.Parameters.AddWithValue("@SchoolID", session.SchoolID);
                other.Parameters.AddWithValue("@SID", row.StudentID);
                other.Parameters.AddWithValue("@TID", session.TeacherID > 0 ? (object)session.TeacherID : DBNull.Value);
                other.Parameters.AddWithValue("@YearID", session.EducationYearID);
                await other.ExecuteNonQueryAsync(cancellationToken);
            }
            catch
            {
            }
        }
    }

    private static async Task<bool> AttendanceSmsAlreadySentAsync(
        SqlConnection con, SessionSnapshot session, int studentId, DateTime date, CancellationToken cancellationToken)
    {
        await using var cmd = new SqlCommand("""
SELECT TOP 1 1
FROM dbo.SMS_OtherInfo AS oi
INNER JOIN dbo.SMS_Send_Record AS sr ON sr.SMS_Send_ID = oi.SMS_Send_ID
WHERE oi.SchoolID = @SchoolID AND oi.StudentID = @SID
  AND CAST(sr.Date AS DATE) = @Date
  AND (sr.PurposeOfSMS = N'Attendance' OR sr.PurposeOfSMS = N'Device Attendance')
""", con);
        cmd.Parameters.AddWithValue("@SchoolID", session.SchoolID);
        cmd.Parameters.AddWithValue("@SID", studentId);
        cmd.Parameters.AddWithValue("@Date", date.Date);
        var value = await cmd.ExecuteScalarAsync(cancellationToken);
        return value is not null and not DBNull;
    }
}

public sealed class DueSmsPreview
{
    public string? Sample { get; set; }
    public int ValidPhones { get; set; }
    public int InvalidPhones { get; set; }
    public int Skipped { get; set; }
    public int TotalParts { get; set; }
    public int Balance { get; set; }
    public bool HasTemplate { get; set; }
}