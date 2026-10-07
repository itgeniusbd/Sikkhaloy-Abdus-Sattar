using System.Collections.Concurrent;
using System.Data;
using System.Diagnostics;
using Microsoft.Data.SqlClient;
using Sikkhaloy.Shared.Authority;

namespace Sikkhaloy.SyncApi.Services;

/// <summary>
/// Server-side background runner for the authority "reset institution data" tools
/// (FULL / SESSION / PURGE / IMAGES). One job at a time; each job is independent of the
/// HTTP request that started it, deletes in small batches per table (own CommandTimeout
/// per batch), keeps per-step progress in memory and mirrors the job state to
/// dbo.Institution_Reset_Progress (which is never part of the delete plan). Every step is
/// idempotent (DELETE TOP (n) ... WHERE SchoolID = @SchoolID), so running the same mode
/// again simply continues with whatever is left.
/// </summary>
public sealed class InstitutionResetRunner
{
    private const string ProgressTable = "Institution_Reset_Progress";
    private const int DefaultBatch = 4000;      // below the 5000-lock escalation threshold
    private const int TriggerBatch = 500;       // tables with DELETE triggers (per-row work)
    private const int BatchTimeoutSeconds = 300;
    private const int CountTimeoutSeconds = 120;
    private const int MaxSweepPasses = 3;

    private readonly EduConnectionFactory _connections;
    private readonly ILogger<InstitutionResetRunner> _log;
    private readonly ConcurrentDictionary<int, ResetJob> _jobs = new();
    private readonly object _gate = new();

    public InstitutionResetRunner(EduConnectionFactory connections, ILogger<InstitutionResetRunner> log)
    {
        _connections = connections;
        _log = log;
    }

    public sealed record StartResult(bool Ok, string? Error, string JobId);

    /// <summary>Loads the Student_Image ids for an IMAGES job.</summary>
    public delegate Task<List<int>> ImageTargetLoader(SqlConnection con, CancellationToken ct);

    public StartResult Start(int schoolId, string mode, int educationYearId, IReadOnlyList<int>? imageYears = null,
        ImageTargetLoader? imageTargets = null)
    {
        lock (_gate)
        {
            var running = _jobs.Values.FirstOrDefault(j => !j.Finished);
            if (running is not null)
            {
                if (running.SchoolId == schoolId && running.Mode == mode)
                    return new StartResult(true, null, running.JobId);
                return new StartResult(false,
                    $"Another reset job is still running (School {running.SchoolId}, {running.Mode}, step {running.CurrentLabel()}). Wait until it finishes.",
                    running.JobId);
            }

            var job = new ResetJob
            {
                JobId = Guid.NewGuid().ToString("N"),
                SchoolId = schoolId,
                Mode = mode,
                YearId = educationYearId,
                ImageYears = imageYears?.ToList() ?? [],
                ImageTargets = imageTargets,
                StartedUtc = DateTime.UtcNow
            };
            _jobs[schoolId] = job;
            _ = Task.Run(() => RunAsync(job));
            return new StartResult(true, null, job.JobId);
        }
    }

    public ResetProgressDto? Snapshot(int schoolId) =>
        _jobs.TryGetValue(schoolId, out var job) ? job.Snapshot() : null;

    public bool IsRunning(int schoolId) =>
        _jobs.TryGetValue(schoolId, out var job) && !job.Finished;

    // ------------------------------------------------------------------ job driver

    private async Task RunAsync(ResetJob job)
    {
        using var stopPersist = new CancellationTokenSource();
        var persistLoop = Task.Run(() => PersistLoopAsync(job, stopPersist.Token));
        try
        {
            await using (var con = await OpenAsync())
                await EnsureProgressTableAsync(con, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Reset progress table unavailable; progress is kept in memory only.");
        }

        try
        {
            if (job.Mode == "IMAGES")
                await RunImagesAsync(job);
            else
                await RunResetAsync(job);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Reset job {JobId} for school {SchoolId} ({Mode}) failed.", job.JobId, job.SchoolId, job.Mode);
            job.Fail(job.CurrentStep?.Name ?? job.Phase, Short(ex.Message));
        }
        finally
        {
            job.Complete();
            stopPersist.Cancel();
            try { await persistLoop; } catch { /* ignored */ }
            for (var attempt = 0; attempt < 4; attempt++)
            {
                if (await PersistAsync(job))
                    break;
                await Task.Delay(1500 * (attempt + 1));
            }
            _log.LogInformation("Reset job {JobId} school {SchoolId} {Mode} finished: {Status} {Message}",
                job.JobId, job.SchoolId, job.Mode, job.Status, job.Message);
        }
    }

    private async Task RunResetAsync(ResetJob job)
    {
        job.SetPhase("Plan", "Reading database structure");
        Meta meta;
        await using (var con = await OpenAsync())
        {
            meta = await LoadMetaAsync(con);
            var check = await PrecheckAsync(con, job, meta);
            if (check is not null)
            {
                job.Fail("Plan", check);
                return;
            }
        }

        BuildPlan(job, meta);

        // ---- count (accurate totals for the progress bar)
        job.SetPhase("Count", null);
        var steps = job.Steps;
        for (var i = 0; i < steps.Count; i++)
        {
            var step = steps[i];
            if (step.Kind is not ("Table" or "Join"))
                continue;
            job.SetCurrent(i, "Counting " + step.Name);
            step.Total = await CountAsync(job, step);
        }

        // ---- delete (one pass in dependency order)
        job.SetPhase("Delete", null);
        var deleteSteps = steps.Where(s => s.Kind is "Table" or "Join").ToList();
        foreach (var step in deleteSteps)
        {
            job.SetCurrent(steps.IndexOf(step), null);
            if (step.Total == 0)
            {
                job.Update(() => step.Status = "Done");
                continue;
            }
            await RunDeleteStepAsync(job, step);
        }

        // ---- sweep: catches FK-order leftovers and rows re-inserted by triggers (Account_Log)
        job.SetPhase("Cleanup", null);
        for (var pass = 1; pass <= MaxSweepPasses; pass++)
        {
            long found = 0;
            foreach (var step in deleteSteps)
            {
                job.SetCurrent(steps.IndexOf(step), $"Cleanup pass {pass}: {step.Name}");
                var before = step.Deleted;
                await RunDeleteStepAsync(job, step);
                found += step.Deleted - before;
            }
            if (found == 0)
                break;
        }

        var failed = deleteSteps.FirstOrDefault(s => s.Status == "Error");
        var posts = steps.Where(s => s.Kind == "Custom").ToList();
        if (failed is not null)
        {
            job.Update(() =>
            {
                foreach (var p in posts)
                    p.Status = "Skipped";
            });
            job.Fail(failed.Name, failed.Error ?? "Failed");
            return;
        }

        // ---- identity / post steps
        job.SetPhase("Finish", null);
        foreach (var step in posts)
        {
            job.SetCurrent(steps.IndexOf(step), null);
            await RunCustomStepAsync(job, step);
            if (step.Status == "Error")
            {
                var rest = posts.SkipWhile(p => p != step).Skip(1).ToList();
                job.Update(() =>
                {
                    foreach (var p in rest)
                        p.Status = "Skipped";
                });
                job.Fail(step.Name, step.Error ?? "Failed");
                return;
            }
        }

        job.Succeed();
    }

    private async Task<string?> PrecheckAsync(SqlConnection con, ResetJob job, Meta meta)
    {
        await using (var cmd = new SqlCommand("SELECT COUNT(*) FROM dbo.SchoolInfo WHERE SchoolID = @SchoolID", con))
        {
            cmd.Parameters.AddWithValue("@SchoolID", job.SchoolId);
            var exists = Convert.ToInt32(await cmd.ExecuteScalarAsync()) > 0;
            // PURGE may be re-run after SchoolInfo is gone (continues with leftovers).
            if (!exists && job.Mode != "PURGE")
                return "Institution not found.";
        }

        if (job.Mode == "SESSION")
        {
            await using var cmd = new SqlCommand(
                "SELECT COUNT(*) FROM dbo.Education_Year WHERE SchoolID = @SchoolID AND EducationYearID = @Year", con);
            cmd.Parameters.AddWithValue("@SchoolID", job.SchoolId);
            cmd.Parameters.AddWithValue("@Year", job.YearId);
            if (Convert.ToInt32(await cmd.ExecuteScalarAsync()) == 0)
                return "Session not found for this institution.";
        }

        if (job.Mode == "FULL")
        {
            // Decide what survives BEFORE anything is deleted (same rules as the old procedure).
            var order = meta.HasColumn("Education_Year", "IsActive")
                ? "CASE WHEN IsActive = 1 THEN 0 ELSE 1 END,"
                : "";
            await using var cmd = new SqlCommand($"""
SELECT TOP 1 EducationYearID FROM dbo.Education_Year
WHERE SchoolID = @SchoolID
ORDER BY CASE WHEN Status = N'True' OR Status = N'1' THEN 0 ELSE 1 END, {order} EducationYearID DESC;
SELECT TOP 1 RegistrationID, UserName FROM dbo.Registration
WHERE SchoolID = @SchoolID AND Category = N'Admin'
ORDER BY RegistrationID;
""", con);
            cmd.Parameters.AddWithValue("@SchoolID", job.SchoolId);
            await using var reader = await cmd.ExecuteReaderAsync();
            if (await reader.ReadAsync())
                job.KeepYearId = Convert.ToInt32(reader[0]);
            await reader.NextResultAsync();
            if (await reader.ReadAsync())
                job.AdminRegistrationId = Convert.ToInt32(reader[0]);
        }
        return null;
    }

    // ------------------------------------------------------------------ plan

    private static readonly HashSet<string> GlobalKeep = new(StringComparer.OrdinalIgnoreCase)
    {
        ProgressTable,
        "Link_Category", "Link_SubCategory", "Link_Pages",
        "AAP_Invoice_Category", "AAP_Reference", "AAP_Reference_Target"
    };

    private static readonly HashSet<string> IdentityTables = new(StringComparer.OrdinalIgnoreCase)
    {
        "SchoolInfo", "Education_Year", "Education_Year_User", "Registration", "Admin", "AST", "SMS"
    };

    private static readonly HashSet<string> PlatformBilling = new(StringComparer.OrdinalIgnoreCase)
    {
        "AAP_Invoice", "AAP_Invoice_Receipt", "AAP_Invoice_Payment_Record", "AAP_Invoice_OnlinePayment",
        "AAP_Reference_School", "AAP_Reference_Commission", "AAP_Reference_PaymentRecord", "AAP_Reference_PayOrder"
    };

    /// <summary>Delete triggers that only handle ONE row per statement (scalar SELECT FROM deleted).</summary>
    private static readonly HashSet<string> SingleRowTriggerTables = new(StringComparer.OrdinalIgnoreCase)
    {
        "AccountIN_Record", "AccountOUT_Record", "Expenditure", "Extra_Income", "SMS_Recharge_Record"
    };

    /// <summary>Fallback when trigger metadata is not visible to the login.</summary>
    private static readonly HashSet<string> KnownTriggerTables = new(StringComparer.OrdinalIgnoreCase)
    {
        "AccountIN_Record", "AccountOUT_Record", "Expenditure", "Extra_Income", "SMS_Recharge_Record",
        "Income_PaymentRecord", "CommitteePaymentRecord", "CommitteeDonation",
        "Employee_Allowance_Records", "Employee_Bonus_Records", "Employee_Deduction_Records", "Employee_Fine_Records",
        "Employee_Payorder_Monthly", "Employee_Payorder_Records",
        "AAP_Reference_PaymentRecord", "AAP_Reference_PayOrder"
    };

    /// <summary>Ledger rows go first, while the lookup rows their delete triggers read still exist.</summary>
    private static readonly string[] Priority =
    [
        "Account_Log", "AccountIN_Record", "AccountOUT_Record",
        "Income_PaymentRecord", "Income_MoneyReceipt", "Income_Discount_Record",
        "Income_LateFee_Change_Record", "Income_LateFee_Discount_Record", "Income_PayOrder",
        "Expenditure", "Extra_Income", "CommitteePaymentRecord", "CommitteeMoneyReceipt", "CommitteeDonation",
        "Employee_Payorder_Records", "Employee_Allowance_Records", "Employee_Bonus_Records",
        "Employee_Deduction_Records", "Employee_Fine_Records", "Employee_Payorder_Monthly", "Employee_Payorder",
        "SMS_Recharge_Record"
    ];

    /// <summary>Rows a legacy delete trigger can log, and what it does to balances (see BypassSql).</summary>
    internal sealed record TriggerGuard(string Key, string Unsafe, string Compensate);

    private sealed record GuardSpec(string Table, string Key, string[] Needs, string Unsafe, string Compensate);

    private static string MissingAccount(string column) =>
        $"(t.[{column}] IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.[Account] a WHERE a.[AccountID] = t.[{column}]))";

    private static string AccountDelta(string table, string key, string accountColumn, string target, string op, string amount) => $"""
UPDATE a SET a.[{target}] = a.[{target}] {op} s.Amt
FROM dbo.[Account] a
INNER JOIN (SELECT t.[{accountColumn}] AS AccountID, SUM(ISNULL(t.[{amount}], 0)) AS Amt
            FROM dbo.[{table}] t INNER JOIN @ids i ON i.Id = t.[{key}]
            WHERE t.[{accountColumn}] IS NOT NULL GROUP BY t.[{accountColumn}]) s ON s.AccountID = a.[AccountID];
""";

    /// <summary>
    /// Legacy money delete triggers write an Account_Log row whose SchoolID, EducationYearID, Amount,
    /// ClassOrOtherCategory, SubCategory, Balance_Before/After and Activity_Date are NOT NULL. A row whose
    /// account / category / class / role / pay-order / receipt / donation is gone (or whose own year,
    /// amount or date is NULL) makes the trigger fail. Those rows ("Unsafe") are removed with the trigger
    /// bypassed for that batch; "Compensate" is the trigger's balance arithmetic, done set-based.
    /// </summary>
    private static readonly GuardSpec[] GuardSpecs =
    [
        new("AccountIN_Record", "AccountIN_ID",
            ["AccountIN_Record.AccountID", "AccountIN_Record.AccountIN_Amount", "Account.AccountID", "Account.Total_IN"],
            MissingAccount("AccountID"),
            AccountDelta("AccountIN_Record", "AccountIN_ID", "AccountID", "Total_IN", "-", "AccountIN_Amount")),
        new("AccountOUT_Record", "AccountOUT_ID",
            ["AccountOUT_Record.AccountID", "AccountOUT_Record.AccountOUT_Amount", "Account.AccountID", "Account.Total_OUT"],
            MissingAccount("AccountID"),
            AccountDelta("AccountOUT_Record", "AccountOUT_ID", "AccountID", "Total_OUT", "-", "AccountOUT_Amount")),
        new("Expenditure", "ExpenseID",
            ["Expenditure.AccountID", "Expenditure.EducationYearID", "Expenditure.Amount", "Expenditure.ExpenseDate",
             "Expenditure.ExpenseCategoryID", "Expense_CategoryName.ExpenseCategoryID", "Expense_CategoryName.CategoryName",
             "Account.AccountID", "Account.Deleted_Expense"],
            MissingAccount("AccountID")
            + " OR t.[EducationYearID] IS NULL OR t.[Amount] IS NULL OR t.[ExpenseDate] IS NULL"
            + " OR NOT EXISTS (SELECT 1 FROM dbo.[Expense_CategoryName] c WHERE c.[ExpenseCategoryID] = t.[ExpenseCategoryID] AND c.[CategoryName] IS NOT NULL)",
            AccountDelta("Expenditure", "ExpenseID", "AccountID", "Deleted_Expense", "+", "Amount")),
        new("Extra_Income", "Extra_IncomeID",
            ["Extra_Income.AccountID", "Extra_Income.Extra_IncomeAmount", "Extra_Income.Extra_IncomeCategoryID",
             "Extra_IncomeCategory.Extra_IncomeCategoryID", "Extra_IncomeCategory.Extra_Income_CategoryName",
             "Extra_IncomeCategory.Total_Extra_Income", "Account.AccountID", "Account.Deleted_Income"],
            MissingAccount("AccountID")
            + " OR NOT EXISTS (SELECT 1 FROM dbo.[Extra_IncomeCategory] c WHERE c.[Extra_IncomeCategoryID] = t.[Extra_IncomeCategoryID] AND c.[Extra_Income_CategoryName] IS NOT NULL)",
            """
UPDATE c SET c.[Total_Extra_Income] = c.[Total_Extra_Income] - s.Amt
FROM dbo.[Extra_IncomeCategory] c
INNER JOIN (SELECT t.[Extra_IncomeCategoryID] AS CategoryID, SUM(ISNULL(t.[Extra_IncomeAmount], 0)) AS Amt
            FROM dbo.[Extra_Income] t INNER JOIN @ids i ON i.Id = t.[Extra_IncomeID]
            GROUP BY t.[Extra_IncomeCategoryID]) s ON s.CategoryID = c.[Extra_IncomeCategoryID];
""" + AccountDelta("Extra_Income", "Extra_IncomeID", "AccountID", "Deleted_Income", "+", "Extra_IncomeAmount")),
        new("Income_PaymentRecord", "PaymentRecordID",
            ["Income_PaymentRecord.AccountID", "Income_PaymentRecord.EducationYearID", "Income_PaymentRecord.PaidAmount",
             "Income_PaymentRecord.PaidDate", "Income_PaymentRecord.StudentClassID", "Income_PaymentRecord.RoleID",
             "StudentsClass.StudentClassID", "StudentsClass.ClassID", "CreateClass.ClassID", "CreateClass.Class",
             "Income_Roles.RoleID", "Income_Roles.Role", "Account.AccountID", "Account.Deleted_Income"],
            MissingAccount("AccountID")
            + " OR t.[EducationYearID] IS NULL OR t.[PaidAmount] IS NULL OR t.[PaidDate] IS NULL"
            + " OR NOT EXISTS (SELECT 1 FROM dbo.[StudentsClass] sc INNER JOIN dbo.[CreateClass] cc ON cc.[ClassID] = sc.[ClassID] WHERE sc.[StudentClassID] = t.[StudentClassID] AND cc.[Class] IS NOT NULL)"
            + " OR NOT EXISTS (SELECT 1 FROM dbo.[Income_Roles] r WHERE r.[RoleID] = t.[RoleID] AND r.[Role] IS NOT NULL)",
            AccountDelta("Income_PaymentRecord", "PaymentRecordID", "AccountID", "Deleted_Income", "+", "PaidAmount")),
        new("Employee_Payorder_Records", "Employee_Payorder_RecordID",
            ["Employee_Payorder_Records.AccountID", "Employee_Payorder_Records.EducationYearID", "Employee_Payorder_Records.Amount",
             "Employee_Payorder_Records.Paid_date", "Employee_Payorder_Records.Employee_PayorderID",
             "Employee_Payorder.Employee_PayorderID", "Employee_Payorder.Employee_Payorder_NameID", "Employee_Payorder.PaidAmount",
             "Employee_Payorder_Name.Employee_Payorder_NameID", "Employee_Payorder_Name.Payorder_Name",
             "Account.AccountID", "Account.Deleted_Expense"],
            MissingAccount("AccountID")
            + " OR t.[EducationYearID] IS NULL OR t.[Amount] IS NULL OR t.[Paid_date] IS NULL"
            + " OR NOT EXISTS (SELECT 1 FROM dbo.[Employee_Payorder] p INNER JOIN dbo.[Employee_Payorder_Name] n ON n.[Employee_Payorder_NameID] = p.[Employee_Payorder_NameID] WHERE p.[Employee_PayorderID] = t.[Employee_PayorderID] AND n.[Payorder_Name] IS NOT NULL)",
            """
UPDATE p SET p.[PaidAmount] = p.[PaidAmount] - s.Amt
FROM dbo.[Employee_Payorder] p
INNER JOIN (SELECT t.[Employee_PayorderID] AS PayorderID, SUM(ISNULL(t.[Amount], 0)) AS Amt
            FROM dbo.[Employee_Payorder_Records] t INNER JOIN @ids i ON i.Id = t.[Employee_Payorder_RecordID]
            WHERE t.[Employee_PayorderID] IS NOT NULL GROUP BY t.[Employee_PayorderID]) s ON s.PayorderID = p.[Employee_PayorderID];
""" + AccountDelta("Employee_Payorder_Records", "Employee_Payorder_RecordID", "AccountID", "Deleted_Expense", "+", "Amount")),
        new("CommitteePaymentRecord", "CommitteePaymentRecordId",
            ["CommitteePaymentRecord.CommitteeMoneyReceiptId", "CommitteePaymentRecord.CommitteeDonationId", "CommitteePaymentRecord.PaidAmount",
             "CommitteeMoneyReceipt.CommitteeMoneyReceiptId", "CommitteeMoneyReceipt.AccountId", "CommitteeMoneyReceipt.TotalAmount",
             "CommitteeDonation.CommitteeDonationId", "CommitteeDonation.CommitteeDonationCategoryId", "CommitteeDonation.CommitteeMemberId",
             "CommitteeDonation.PaidAmount", "CommitteeDonationCategory.CommitteeDonationCategoryId", "CommitteeDonationCategory.DonationCategory",
             "CommitteeMember.CommitteeMemberId", "Account.AccountID", "Account.Deleted_Income"],
            "NOT EXISTS (SELECT 1 FROM dbo.[CommitteeMoneyReceipt] m INNER JOIN dbo.[Account] a ON a.[AccountID] = m.[AccountId] WHERE m.[CommitteeMoneyReceiptId] = t.[CommitteeMoneyReceiptId])"
            + " OR NOT EXISTS (SELECT 1 FROM dbo.[CommitteeDonation] d INNER JOIN dbo.[CommitteeDonationCategory] dc ON dc.[CommitteeDonationCategoryId] = d.[CommitteeDonationCategoryId]"
            + " INNER JOIN dbo.[CommitteeMember] cm ON cm.[CommitteeMemberId] = d.[CommitteeMemberId] WHERE d.[CommitteeDonationId] = t.[CommitteeDonationId] AND dc.[DonationCategory] IS NOT NULL)",
            """
UPDATE a SET a.[Deleted_Income] = a.[Deleted_Income] + s.Amt
FROM dbo.[Account] a
INNER JOIN (SELECT m.[AccountId] AS AccountID, SUM(ISNULL(t.[PaidAmount], 0)) AS Amt
            FROM dbo.[CommitteePaymentRecord] t INNER JOIN @ids i ON i.Id = t.[CommitteePaymentRecordId]
            INNER JOIN dbo.[CommitteeMoneyReceipt] m ON m.[CommitteeMoneyReceiptId] = t.[CommitteeMoneyReceiptId]
            GROUP BY m.[AccountId]) s ON s.AccountID = a.[AccountID];
UPDATE d SET d.[PaidAmount] = d.[PaidAmount] - s.Amt
FROM dbo.[CommitteeDonation] d
INNER JOIN (SELECT t.[CommitteeDonationId] AS DonationId, SUM(ISNULL(t.[PaidAmount], 0)) AS Amt
            FROM dbo.[CommitteePaymentRecord] t INNER JOIN @ids i ON i.Id = t.[CommitteePaymentRecordId]
            GROUP BY t.[CommitteeDonationId]) s ON s.DonationId = d.[CommitteeDonationId];
UPDATE m SET m.[TotalAmount] = m.[TotalAmount] - s.Amt
FROM dbo.[CommitteeMoneyReceipt] m
INNER JOIN (SELECT t.[CommitteeMoneyReceiptId] AS ReceiptId, SUM(ISNULL(t.[PaidAmount], 0)) AS Amt
            FROM dbo.[CommitteePaymentRecord] t INNER JOIN @ids i ON i.Id = t.[CommitteePaymentRecordId]
            GROUP BY t.[CommitteeMoneyReceiptId]) s ON s.ReceiptId = m.[CommitteeMoneyReceiptId];
""")
    ];

    /// <summary>Tables a delete trigger reads or updates: they must still exist when the trigger runs.</summary>
    private static IEnumerable<(string Triggered, string Lookup)> TriggerLookups()
    {
        foreach (var g in GuardSpecs)
        {
            foreach (var table in g.Needs.Select(n => n[..n.IndexOf('.')]).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!table.Equals(g.Table, StringComparison.OrdinalIgnoreCase))
                    yield return (g.Table, table);
            }
        }
        yield return ("CommitteeDonation", "CommitteeMember");
        yield return ("SMS_Recharge_Record", "SMS");
    }

    private static TriggerGuard? GuardFor(Meta meta, TableInfo table, List<string> triggers)
    {
        if (triggers.Count == 0)
            return null;
        var spec = GuardSpecs.FirstOrDefault(g => g.Table.Equals(table.Name, StringComparison.OrdinalIgnoreCase));
        if (spec is null || !meta.HasColumn(spec.Table, spec.Key))
            return null;
        foreach (var need in spec.Needs)
        {
            var dot = need.IndexOf('.');
            if (!meta.HasColumn(need[..dot], need[(dot + 1)..]))
                return null;
        }
        return new TriggerGuard(spec.Key, spec.Unsafe, spec.Compensate);
    }

    private static bool IsKept(string mode, string table)
    {
        if (GlobalKeep.Contains(table)
            || table.StartsWith("aspnet_", StringComparison.OrdinalIgnoreCase)
            || table.StartsWith("Authority_", StringComparison.OrdinalIgnoreCase))
            return true;
        if (IdentityTables.Contains(table))
            return true; // FULL/SESSION keep them; PURGE removes them in the final identity steps
        return mode switch
        {
            "FULL" => PlatformBilling.Contains(table),
            "SESSION" => PlatformBilling.Contains(table) || table.Equals("Account", StringComparison.OrdinalIgnoreCase),
            _ => false
        };
    }

    private static void BuildPlan(ResetJob job, Meta meta)
    {
        var mode = job.Mode;
        var session = mode == "SESSION";
        var plan = new Dictionary<string, TableInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in meta.Tables.Values)
        {
            if (t.SchoolColumn is null || IsKept(mode, t.Name))
                continue;
            if (session && !t.HasYear)
                continue;
            plan[t.Name] = t;
        }

        // Dependency order: a child (FK holder) must be emptied before its parent.
        var mustPrecede = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase); // parent -> children
        foreach (var fk in meta.ForeignKeys)
        {
            if (fk.Action != 0 || !plan.ContainsKey(fk.Parent) || !plan.ContainsKey(fk.Child)
                || fk.Parent.Equals(fk.Child, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!mustPrecede.TryGetValue(fk.Parent, out var set))
                mustPrecede[fk.Parent] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            set.Add(fk.Child);
        }
        foreach (var (triggered, lookup) in TriggerLookups())
        {
            if (!plan.ContainsKey(triggered) || !plan.ContainsKey(lookup)
                || triggered.Equals(lookup, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!mustPrecede.TryGetValue(lookup, out var set))
                mustPrecede[lookup] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            set.Add(triggered);
        }

        int Rank(string name)
        {
            var i = Array.FindIndex(Priority, p => p.Equals(name, StringComparison.OrdinalIgnoreCase));
            return i < 0 ? Priority.Length : i;
        }

        var ordered = new List<string>();
        var done = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var remaining = plan.Keys.OrderBy(Rank).ThenBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        while (remaining.Count > 0)
        {
            var next = remaining.FirstOrDefault(n =>
                !mustPrecede.TryGetValue(n, out var kids) || kids.All(k => done.Contains(k)));
            next ??= remaining[0]; // cycle: fall back to priority order, the sweep retries FK failures
            ordered.Add(next);
            done.Add(next);
            remaining.Remove(next);
        }

        var hasAccountLog = plan.ContainsKey("Account_Log");
        foreach (var name in ordered)
        {
            var t = plan[name];
            var yearFilter = session ? $" AND {Q(t.YearColumn!)} = @Year" : "";

            // Children that block this table but are not deleted by SchoolID themselves.
            foreach (var join in JoinChildren(meta, plan, t, mode))
            {
                job.Steps.Add(new ResetStep
                {
                    Name = join.Child + " (via " + t.Name + ")",
                    Kind = "Join",
                    Table = join.Child,
                    Filter = $"{Q(join.ChildColumn)} IN (SELECT p.{Q(join.ParentColumn)} FROM dbo.{Q(t.Name)} p WHERE p.{Q(t.SchoolColumn!)} = @SchoolID{(session ? $" AND p.{Q(t.YearColumn!)} = @Year" : "")})",
                    BatchSize = DefaultBatch,
                    UsesYear = session
                });
            }

            var triggers = meta.DeleteTriggers.TryGetValue(t.Name, out var tr) ? tr : [];
            var triggered = triggers.Count > 0 || KnownTriggerTables.Contains(t.Name);
            var batch = !triggered ? DefaultBatch
                : session && SingleRowTriggerTables.Contains(t.Name) ? 1 // keep balance triggers exact
                : TriggerBatch;
            job.Steps.Add(new ResetStep
            {
                Name = t.Name,
                Kind = "Table",
                Table = t.Name,
                Filter = $"{Q(t.SchoolColumn!)} = @SchoolID{yearFilter}",
                BatchSize = batch,
                UsesYear = session,
                DeleteTriggers = triggers,
                Guard = GuardFor(meta, t, triggers),
                CleanAccountLog = triggered && hasAccountLog && !t.Name.Equals("Account_Log", StringComparison.OrdinalIgnoreCase)
            });
        }

        foreach (var custom in mode switch
                 {
                     "FULL" => FullPostSteps(job, meta),
                     "SESSION" => SessionPostSteps(),
                     _ => PurgeIdentitySteps(meta)
                 })
            job.Steps.Add(custom);
    }

    private sealed record JoinInfo(string Child, string ChildColumn, string ParentColumn);

    private static IEnumerable<JoinInfo> JoinChildren(Meta meta, Dictionary<string, TableInfo> plan, TableInfo parent, string mode)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var fk in meta.ForeignKeys)
        {
            if (fk.Action != 0 || !fk.Parent.Equals(parent.Name, StringComparison.OrdinalIgnoreCase))
                continue;
            if (plan.ContainsKey(fk.Child) || IsKept(mode, fk.Child) || fk.Child.Equals(parent.Name, StringComparison.OrdinalIgnoreCase))
                continue;
            if (seen.Add(fk.Child + "|" + fk.ChildColumn))
                yield return new JoinInfo(fk.Child, fk.ChildColumn, fk.ParentColumn);
        }

        // Known links without a declared FK (child tables that carry no SchoolID).
        (string Parent, string Child, string ChildCol, string ParentCol)[] known =
        [
            ("SMS_OtherInfo", "SMS_Send_Record", "SMS_Send_ID", "SMS_Send_ID"),
            ("StudentNotice", "StudentNoticeClass", "StudentNoticeId", "StudentNoticeId")
        ];
        foreach (var k in known)
        {
            if (!k.Parent.Equals(parent.Name, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!meta.Tables.TryGetValue(k.Child, out var child) || child.SchoolColumn is not null)
                continue;
            if (!meta.HasColumn(k.Child, k.ChildCol) || !meta.HasColumn(k.Parent, k.ParentCol))
                continue;
            if (seen.Add(k.Child + "|" + k.ChildCol))
                yield return new JoinInfo(child.Name, k.ChildCol, k.ParentCol);
        }

        if (parent.Name.Equals("Teacher", StringComparison.OrdinalIgnoreCase) && meta.HasColumn("Teacher", "TeacherID"))
        {
            foreach (var child in meta.Tables.Values.Where(x =>
                         x.Name.StartsWith("Teacher_", StringComparison.OrdinalIgnoreCase)
                         && x.SchoolColumn is null
                         && meta.HasColumn(x.Name, "TeacherID")))
            {
                if (seen.Add(child.Name + "|TeacherID"))
                    yield return new JoinInfo(child.Name, "TeacherID", "TeacherID");
            }
        }
    }

    // ---- custom (identity / post) steps --------------------------------------------------

    private static string MembershipDeleteSql(string namesSource) => $"""
DECLARE @names TABLE (LoweredUserName NVARCHAR(256) NOT NULL PRIMARY KEY);
INSERT INTO @names (LoweredUserName)
SELECT DISTINCT LOWER(LEFT(LTRIM(RTRIM(x.UserName)), 256))
FROM ({namesSource}) x
WHERE x.UserName IS NOT NULL AND LTRIM(RTRIM(x.UserName)) <> N'';
-- never touch a login that another institution still uses
DELETE nm FROM @names nm
WHERE EXISTS (SELECT 1 FROM dbo.Registration r WHERE r.SchoolID <> @SchoolID AND r.UserName = nm.LoweredUserName)
   OR EXISTS (SELECT 1 FROM dbo.SchoolInfo s WHERE s.SchoolID <> @SchoolID AND s.UserName = nm.LoweredUserName);
DECLARE @ids TABLE (UserId UNIQUEIDENTIFIER NOT NULL PRIMARY KEY);
INSERT INTO @ids (UserId)
SELECT DISTINCT u.UserId FROM dbo.aspnet_Users u INNER JOIN @names nm ON u.LoweredUserName = nm.LoweredUserName;
IF OBJECT_ID(N'dbo.aspnet_Profile', N'U') IS NOT NULL
BEGIN
    DELETE p FROM dbo.aspnet_Profile p INNER JOIN @ids i ON i.UserId = p.UserId; SET @n += @@ROWCOUNT;
END
IF OBJECT_ID(N'dbo.aspnet_PersonalizationPerUser', N'U') IS NOT NULL
BEGIN
    DELETE p FROM dbo.aspnet_PersonalizationPerUser p INNER JOIN @ids i ON i.UserId = p.UserId; SET @n += @@ROWCOUNT;
END
DELETE r FROM dbo.aspnet_UsersInRoles r INNER JOIN @ids i ON i.UserId = r.UserId; SET @n += @@ROWCOUNT;
DELETE m FROM dbo.aspnet_Membership m INNER JOIN @ids i ON i.UserId = m.UserId; SET @n += @@ROWCOUNT;
DELETE u FROM dbo.aspnet_Users u INNER JOIN @ids i ON i.UserId = u.UserId; SET @n += @@ROWCOUNT;
""";

    private static List<ResetStep> FullPostSteps(ResetJob job, Meta meta)
    {
        var steps = new List<ResetStep>();
        if (job.KeepYearId > 0)
        {
            steps.Add(Custom("Education_Year (keep 1 session)", """
DELETE FROM dbo.Education_Year_User WHERE SchoolID = @SchoolID AND EducationYearID <> @Keep; SET @n += @@ROWCOUNT;
DELETE FROM dbo.Education_Year WHERE SchoolID = @SchoolID AND EducationYearID <> @Keep; SET @n += @@ROWCOUNT;
IF @Admin > 0
BEGIN
    DELETE FROM dbo.Education_Year_User
    WHERE SchoolID = @SchoolID AND EducationYearID = @Keep AND (RegistrationID IS NULL OR RegistrationID <> @Admin);
    SET @n += @@ROWCOUNT;
    IF NOT EXISTS (SELECT 1 FROM dbo.Education_Year_User WHERE SchoolID = @SchoolID AND EducationYearID = @Keep AND RegistrationID = @Admin)
        INSERT INTO dbo.Education_Year_User (EducationYearID, SchoolID, RegistrationID) VALUES (@Keep, @SchoolID, @Admin);
END
"""));
        }

        if (job.AdminRegistrationId > 0)
        {
            var linkUsers = meta.Tables.ContainsKey("Link_Users")
                ? "DELETE lu FROM dbo.Link_Users lu INNER JOIN @regs r ON r.RegistrationID = lu.RegistrationID; SET @n += @@ROWCOUNT;"
                : "";
            // Logins of the non-admin users; the admin login always survives.
            var membership = MembershipDeleteSql(
                "SELECT r.UserName FROM dbo.Registration r INNER JOIN @regs g ON g.RegistrationID = r.RegistrationID "
                + "UNION SELECT a.UserName FROM dbo.AST a INNER JOIN @regs g ON g.RegistrationID = a.RegistrationID");
            steps.Add(Custom("Registration (non-admin users)", $"""
DECLARE @regs TABLE (RegistrationID INT NOT NULL PRIMARY KEY);
INSERT INTO @regs (RegistrationID)
SELECT RegistrationID FROM dbo.Registration WHERE SchoolID = @SchoolID AND RegistrationID <> @Admin;
{membership}
{linkUsers}
DELETE e FROM dbo.Education_Year_User e INNER JOIN @regs r ON r.RegistrationID = e.RegistrationID; SET @n += @@ROWCOUNT;
DELETE a FROM dbo.AST a INNER JOIN @regs r ON r.RegistrationID = a.RegistrationID; SET @n += @@ROWCOUNT;
DELETE a FROM dbo.Admin a INNER JOIN @regs r ON r.RegistrationID = a.RegistrationID; SET @n += @@ROWCOUNT;
DELETE g FROM dbo.Registration g INNER JOIN @regs r ON r.RegistrationID = g.RegistrationID; SET @n += @@ROWCOUNT;
"""));
        }

        steps.Add(Custom("SMS (balance 0)", """
IF EXISTS (SELECT 1 FROM dbo.SMS WHERE SchoolID = @SchoolID)
    UPDATE dbo.SMS SET SMS_Balance = 0 WHERE SchoolID = @SchoolID;
ELSE
    INSERT INTO dbo.SMS (SchoolID, SMS_Balance, Masking, Date) VALUES (@SchoolID, 0, N'Sikkhaloy', GETDATE());
"""));
        return steps;
    }

    private static List<ResetStep> SessionPostSteps() =>
    [
        Custom("Education_Year_User (session users)", """
DECLARE @Admin INT = (SELECT TOP 1 RegistrationID FROM dbo.Registration
                      WHERE SchoolID = @SchoolID AND Category = N'Admin' ORDER BY RegistrationID);
DELETE FROM dbo.Education_Year_User
WHERE SchoolID = @SchoolID AND EducationYearID = @Year
  AND (@Admin IS NULL OR RegistrationID IS NULL OR RegistrationID <> @Admin);
SET @n += @@ROWCOUNT;
IF OBJECT_ID(N'dbo.User_Active_Sessions', N'U') IS NOT NULL
   AND COL_LENGTH(N'dbo.User_Active_Sessions', N'SchoolID') IS NOT NULL
BEGIN
    EXEC sp_executesql N'DELETE FROM dbo.User_Active_Sessions WHERE SchoolID = @SchoolID; SET @c = @@ROWCOUNT;',
        N'@SchoolID INT, @c INT OUTPUT', @SchoolID = @SchoolID, @c = @c OUTPUT;
    SET @n += ISNULL(@c, 0);
END
""", usesYear: true)
    ];

    private static List<ResetStep> PurgeIdentitySteps(Meta meta)
    {
        var steps = new List<ResetStep>
        {
            Custom("aspnet logins (Membership)", MembershipDeleteSql(
                "SELECT UserName FROM dbo.Registration WHERE SchoolID = @SchoolID "
                + "UNION SELECT UserName FROM dbo.AST WHERE SchoolID = @SchoolID "
                + "UNION SELECT UserName FROM dbo.SchoolInfo WHERE SchoolID = @SchoolID"))
        };
        var linkUsers = meta.Tables.ContainsKey("Link_Users")
            ? "DELETE lu FROM dbo.Link_Users lu WHERE lu.RegistrationID IN (SELECT RegistrationID FROM dbo.Registration WHERE SchoolID = @SchoolID); SET @n += @@ROWCOUNT;"
            : "";
        steps.Add(Custom("Admin / AST / Education_Year / SMS", $"""
{linkUsers}
DELETE FROM dbo.Admin WHERE SchoolID = @SchoolID; SET @n += @@ROWCOUNT;
DELETE FROM dbo.AST WHERE SchoolID = @SchoolID; SET @n += @@ROWCOUNT;
DELETE FROM dbo.Education_Year_User WHERE SchoolID = @SchoolID; SET @n += @@ROWCOUNT;
DELETE FROM dbo.Education_Year WHERE SchoolID = @SchoolID; SET @n += @@ROWCOUNT;
DELETE FROM dbo.SMS WHERE SchoolID = @SchoolID; SET @n += @@ROWCOUNT;
"""));
        steps.Add(Custom("Registration", """
DELETE FROM dbo.Registration WHERE SchoolID = @SchoolID; SET @n += @@ROWCOUNT;
"""));
        steps.Add(Custom("SchoolInfo", """
IF OBJECT_ID(N'dbo.SchoolInfo_DueNoticeSettings', N'U') IS NOT NULL
BEGIN
    DELETE FROM dbo.SchoolInfo_DueNoticeSettings WHERE SchoolID = @SchoolID; SET @n += @@ROWCOUNT;
END
DELETE FROM dbo.SchoolInfo WHERE SchoolID = @SchoolID; SET @n += @@ROWCOUNT;
"""));
        return steps;
    }

    private static ResetStep Custom(string name, string body, bool usesYear = false) => new()
    {
        Name = name,
        Kind = "Custom",
        Sql = body,
        UsesYear = usesYear
    };

    // ------------------------------------------------------------------ execution

    private async Task<long> CountAsync(ResetJob job, ResetStep step)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                await using var con = await OpenAsync();
                await using var cmd = new SqlCommand(
                    $"SELECT COUNT_BIG(*) FROM dbo.{Q(step.Table)} WITH (NOLOCK) WHERE {step.Filter}", con)
                {
                    CommandTimeout = CountTimeoutSeconds
                };
                BindCommon(cmd, job, step.UsesYear);
                return Convert.ToInt64(await cmd.ExecuteScalarAsync());
            }
            catch (SqlException ex) when (attempt == 0 && ex.Number is -2 or 1222 or 1205)
            {
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Count failed for {Table}", step.Table);
                return -1;
            }
        }
        return -1;
    }

    private async Task RunDeleteStepAsync(ResetJob job, ResetStep step)
    {
        job.Update(() =>
        {
            step.Status = "Running";
            step.Error = null;
        });
        var batch = step.BatchSize;
        int lockRetries = 0, timeoutRetries = 0, connRetries = 0, batches = 0;
        SqlConnection? con = null;
        try
        {
            // 1) Rows the legacy delete trigger cannot log (e.g. account / category / class row missing):
            //    removed first, trigger bypassed only inside that batch's transaction, with the
            //    trigger's own balance updates applied by us (so SESSION keeps Account totals right).
            if (step.Guard is not null)
                await DeleteBypassedAsync(job, step, step.Guard.Unsafe, step.Guard);

            // 2) Normal batches: the trigger fires as in the app.
            while (true)
            {
                con ??= await OpenAsync();
                int n;
                try
                {
                    n = await DeleteBatchAsync(con, job, step, batch);
                }
                catch (SqlException ex) when (IsLockConflict(ex) && lockRetries < 8)
                {
                    lockRetries++;
                    job.Note($"{step.Name}: busy (lock {ex.Number}), retry {lockRetries}");
                    await Task.Delay(1500 * lockRetries);
                    continue;
                }
                catch (SqlException ex) when (ex.Number == -2 && timeoutRetries < 6)
                {
                    timeoutRetries++;
                    batch = Math.Max(Math.Min(50, step.BatchSize), batch / 4);
                    job.Note($"{step.Name}: batch timed out, retry with {batch} rows");
                    await DisposeAsync(con);
                    con = null;
                    continue;
                }
                catch (SqlException ex) when (IsTransient(ex) && connRetries < 3)
                {
                    connRetries++;
                    await DisposeAsync(con);
                    con = null;
                    await Task.Delay(2000 * connRetries);
                    continue;
                }
                catch (SqlException ex) when ((job.Mode is "FULL" or "PURGE") && !step.BypassTried && RaisedByTrigger(ex, step))
                {
                    // FULL/PURGE only (the whole ledger goes, balances do not matter): the trigger still
                    // failed on rows the guard did not foresee -> remove this school's remaining rows
                    // with the trigger bypassed per batch transaction.
                    step.BypassTried = true;
                    job.Note($"{step.Name}: delete trigger failed ({Short(ex.Message)}); removing the rest with the trigger bypassed per batch");
                    await DisposeAsync(con);
                    con = null;
                    await DeleteBypassedAsync(job, step, "1 = 1", null);
                    break;
                }

                job.Update(() =>
                {
                    step.Deleted += n;
                    if (step.Total >= 0 && step.Deleted > step.Total)
                        step.Total = step.Deleted;
                });
                lockRetries = 0;
                connRetries = 0;

                // Keep Account_Log small while ledger triggers write to it (its serial-number
                // function scans this school's log on every trigger call). Row-by-row batches
                // only clean every 200 rows; the sweep removes the rest.
                batches++;
                if (n > 0 && step.CleanAccountLog && (batch > 1 || batches % 200 == 0))
                    await CleanAccountLogAsync(con, job);
                if (n < batch)
                    break;
            }
            job.Update(() =>
            {
                step.Status = "Done";
                step.Error = null;
            });
        }
        catch (Exception ex)
        {
            job.Update(() =>
            {
                step.Status = "Error";
                step.Error = Short(ex.Message);
            });
            _log.LogWarning(ex, "Reset step {Step} failed for school {SchoolId}", step.Name, job.SchoolId);
        }
        finally
        {
            await DisposeAsync(con);
        }
    }

    /// <summary>
    /// One batch: DELETE only runs when at least one row exists (locked first). A DELETE that
    /// matches 0 rows still fires the AFTER DELETE trigger with an empty DELETED table, and the
    /// single-row money triggers (AccountIN/OUT_Record, Expenditure, Extra_Income) then insert a
    /// NULL SchoolID into Account_Log and fail.
    /// </summary>
    private static async Task<int> DeleteBatchAsync(SqlConnection con, ResetJob job, ResetStep step, int batch)
    {
        await using var cmd = new SqlCommand(BatchSql(step), con)
        {
            CommandTimeout = BatchTimeoutSeconds
        };
        BindCommon(cmd, job, step.UsesYear);
        cmd.Parameters.Add("@BatchSize", SqlDbType.Int).Value = batch;
        var affected = cmd.Parameters.Add("@Affected", SqlDbType.Int);
        affected.Direction = ParameterDirection.Output;
        await cmd.ExecuteNonQueryAsync();
        return affected.Value is int i ? i : 0;
    }

    internal static string BatchSql(string table, string filter) => $"""
SET NOCOUNT ON; SET XACT_ABORT ON; SET LOCK_TIMEOUT 30000; SET DEADLOCK_PRIORITY LOW;
SET @Affected = 0;
BEGIN TRAN;
IF EXISTS (SELECT 1 FROM dbo.{Q(table)} WITH (UPDLOCK, ROWLOCK) WHERE {filter})
BEGIN
    DELETE TOP (@BatchSize) FROM dbo.{Q(table)} WHERE {filter};
    SET @Affected = @@ROWCOUNT;
END
COMMIT;
""";

    private static string BatchSql(ResetStep step) => BatchSql(step.Table, step.Filter);

    /// <summary>
    /// Deletes rows matching <paramref name="predicate"/> with the table's DELETE trigger(s) disabled
    /// INSIDE one transaction per batch. DISABLE TRIGGER holds a schema lock on the table until COMMIT,
    /// so no other session (other schools, normal app use) can touch the table while the trigger is
    /// off; on any error the transaction rolls back and the trigger is on again.
    /// </summary>
    internal static string BypassSql(string table, string filter, IReadOnlyList<string> triggers, string predicate, TriggerGuard? guard)
    {
        var disable = string.Join("\n", triggers.Select(t => $"DISABLE TRIGGER dbo.{Q(t)} ON dbo.{Q(table)};"));
        var enable = string.Join("\n", triggers.Select(t => $"ENABLE TRIGGER dbo.{Q(t)} ON dbo.{Q(table)};"));
        var body = guard is null
            ? $"""
DELETE TOP (@BatchSize) FROM dbo.{Q(table)} WHERE {filter};
SET @Affected = @@ROWCOUNT;
"""
            : $"""
DECLARE @ids TABLE (Id INT NOT NULL PRIMARY KEY);
INSERT INTO @ids (Id)
SELECT TOP (@BatchSize) t.{Q(guard.Key)} FROM dbo.{Q(table)} t WHERE {filter} AND ({predicate});
-- what the bypassed trigger would have done to balances / totals
{guard.Compensate}
DELETE t FROM dbo.{Q(table)} t INNER JOIN @ids i ON i.Id = t.{Q(guard.Key)};
SET @Affected = @@ROWCOUNT;
""";
        return $"""
SET NOCOUNT ON; SET XACT_ABORT ON; SET LOCK_TIMEOUT 30000; SET DEADLOCK_PRIORITY LOW;
SET @Affected = 0;
IF NOT EXISTS (SELECT 1 FROM dbo.{Q(table)} t WHERE {filter} AND ({predicate}))
    RETURN;
BEGIN TRAN;
{disable}
{body}
{enable}
COMMIT;
""";
    }

    private async Task DeleteBypassedAsync(ResetJob job, ResetStep step, string predicate, TriggerGuard? guard)
    {
        if (step.DeleteTriggers.Count == 0)
            return;
        var sql = BypassSql(step.Table, step.Filter, step.DeleteTriggers, predicate, guard);
        var lockRetries = 0;
        SqlConnection? con = null;
        try
        {
            while (true)
            {
                con ??= await OpenAsync();
                int n;
                try
                {
                    await using var cmd = new SqlCommand(sql, con) { CommandTimeout = BatchTimeoutSeconds };
                    BindCommon(cmd, job, step.UsesYear);
                    cmd.Parameters.Add("@BatchSize", SqlDbType.Int).Value = TriggerBatch;
                    var affected = cmd.Parameters.Add("@Affected", SqlDbType.Int);
                    affected.Direction = ParameterDirection.Output;
                    await cmd.ExecuteNonQueryAsync();
                    n = affected.Value is int i ? i : 0;
                }
                catch (SqlException ex) when ((IsLockConflict(ex) || ex.Number == -2 || IsTransient(ex)) && lockRetries < 8)
                {
                    lockRetries++;
                    await DisposeAsync(con);
                    con = null;
                    await Task.Delay(1500 * lockRetries);
                    continue;
                }
                catch (SqlException ex) when (IsPermission(ex))
                {
                    throw new InvalidOperationException(
                        $"Some {step.Table} rows cannot go through its legacy delete trigger (their account / category / class row is missing), "
                        + $"and switching that trigger off for them needs ALTER permission on dbo.{step.Table}: {Short(ex.Message)}");
                }
                if (n > 0)
                {
                    job.Update(() =>
                    {
                        step.Deleted += n;
                        if (step.Total >= 0 && step.Deleted > step.Total)
                            step.Total = step.Deleted;
                    });
                }
                lockRetries = 0;
                if (n < TriggerBatch)
                    break;
            }
        }
        finally
        {
            await DisposeAsync(con);
        }
    }

    /// <summary>Removes Account_Log rows that ledger delete triggers just wrote for this school.</summary>
    private async Task CleanAccountLogAsync(SqlConnection con, ResetJob job)
    {
        var log = job.Steps.FirstOrDefault(s => s.Kind == "Table" && s.Table.Equals("Account_Log", StringComparison.OrdinalIgnoreCase));
        if (log is null)
            return;
        try
        {
            while (true)
            {
                var n = await DeleteBatchAsync(con, job, log, DefaultBatch);
                if (n > 0)
                {
                    job.Update(() =>
                    {
                        log.Deleted += n;
                        if (log.Total >= 0)
                            log.Total += n; // rows created during the run, keep the bar honest
                    });
                }
                if (n < DefaultBatch)
                    break;
            }
        }
        catch (SqlException ex)
        {
            _log.LogDebug(ex, "Account_Log cleanup deferred to sweep.");
        }
    }

    private async Task RunCustomStepAsync(ResetJob job, ResetStep step)
    {
        job.Update(() => step.Status = "Running");
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await using var con = await OpenAsync();
                await using var cmd = new SqlCommand($"""
SET NOCOUNT ON; SET XACT_ABORT ON; SET LOCK_TIMEOUT 30000; SET DEADLOCK_PRIORITY LOW;
DECLARE @n INT = 0, @c INT = 0;
{step.Sql}
SET @Affected = @n;
""", con)
                {
                    CommandTimeout = BatchTimeoutSeconds
                };
                BindCommon(cmd, job, step.UsesYear);
                if (step.Sql.Contains("@Keep", StringComparison.Ordinal))
                    cmd.Parameters.Add("@Keep", SqlDbType.Int).Value = job.KeepYearId;
                if (step.Sql.Contains("@Admin", StringComparison.Ordinal) && !step.Sql.Contains("DECLARE @Admin", StringComparison.Ordinal))
                    cmd.Parameters.Add("@Admin", SqlDbType.Int).Value = job.AdminRegistrationId;
                var affected = cmd.Parameters.Add("@Affected", SqlDbType.Int);
                affected.Direction = ParameterDirection.Output;
                await cmd.ExecuteNonQueryAsync();
                var n = affected.Value is int i ? i : 0;
                job.Update(() =>
                {
                    step.Deleted += n;
                    step.Total = step.Deleted;
                    step.Status = "Done";
                    step.Error = null;
                });
                return;
            }
            catch (SqlException ex) when ((IsLockConflict(ex) || ex.Number == -2 || IsTransient(ex)) && attempt < 6)
            {
                await Task.Delay(1500 * (attempt + 1));
            }
            catch (Exception ex)
            {
                job.Update(() =>
                {
                    step.Status = "Error";
                    step.Error = Short(ex.Message);
                });
                _log.LogWarning(ex, "Reset step {Step} failed for school {SchoolId}", step.Name, job.SchoolId);
                return;
            }
        }
    }

    // ------------------------------------------------------------------ IMAGES

    private async Task RunImagesAsync(ResetJob job)
    {
        var step = new ResetStep { Name = "Student_Image (photos)", Kind = "Images", Table = "Student_Image" };
        job.Update(() => job.Steps.Add(step));
        job.SetPhase("Count", null);
        job.SetCurrent(0, "Finding photos");

        List<int> ids;
        await using (var con = await OpenAsync())
        {
            ids = job.ImageTargets is null ? [] : await job.ImageTargets(con, CancellationToken.None);
        }
        job.Update(() => step.Total = ids.Count);

        job.SetPhase("Delete", null);
        job.SetCurrent(0, null);
        job.Update(() => step.Status = "Running");
        const int chunk = 100;
        SqlConnection? conn = null;
        try
        {
            for (var offset = 0; offset < ids.Count; offset += chunk)
            {
                var part = ids.Skip(offset).Take(chunk).ToList();
                for (var attempt = 0; ; attempt++)
                {
                    try
                    {
                        conn ??= await OpenAsync();
                        await using var cmd = new SqlCommand
                        {
                            Connection = conn,
                            CommandTimeout = BatchTimeoutSeconds
                        };
                        var names = new List<string>(part.Count);
                        for (var i = 0; i < part.Count; i++)
                        {
                            names.Add("@p" + i);
                            cmd.Parameters.Add("@p" + i, SqlDbType.Int).Value = part[i];
                        }
                        cmd.CommandText = $"""
SET NOCOUNT ON; SET XACT_ABORT ON; SET LOCK_TIMEOUT 30000; SET DEADLOCK_PRIORITY LOW;
UPDATE dbo.Student_Image SET Image = NULL, Guardian_Photo = NULL
WHERE StudentImageID IN ({string.Join(",", names)});
""";
                        await cmd.ExecuteNonQueryAsync();
                        break;
                    }
                    catch (SqlException ex) when ((IsLockConflict(ex) || ex.Number == -2 || IsTransient(ex)) && attempt < 6)
                    {
                        await DisposeAsync(conn);
                        conn = null;
                        await Task.Delay(1500 * (attempt + 1));
                    }
                }
                job.Update(() => step.Deleted += part.Count);
            }
            job.Update(() => step.Status = "Done");
        }
        catch (Exception ex)
        {
            job.Update(() =>
            {
                step.Status = "Error";
                step.Error = Short(ex.Message);
            });
            job.Fail(step.Name, Short(ex.Message));
            return;
        }
        finally
        {
            await DisposeAsync(conn);
        }
        job.Succeed();
    }

    // ------------------------------------------------------------------ persistence

    private async Task PersistLoopAsync(ResetJob job, CancellationToken stop)
    {
        var last = DateTime.MinValue;
        while (!stop.IsCancellationRequested)
        {
            try { await Task.Delay(1000, stop); } catch (OperationCanceledException) { break; }
            if (!job.ConsumeDirty() && DateTime.UtcNow - last < TimeSpan.FromSeconds(10))
                continue;
            if (await PersistAsync(job))
                last = DateTime.UtcNow;
        }
    }

    private async Task<bool> PersistAsync(ResetJob job)
    {
        try
        {
            var s = job.Snapshot();
            var message = s.Status == "Running"
                ? $"[{s.StepIndex}/{s.StepCount}] {s.Phase}: {s.Step}"
                : s.Status == "Error" && !string.IsNullOrEmpty(s.ErrorStep)
                    ? s.ErrorStep + ": " + s.Message
                    : s.Message;
            await using var con = await OpenAsync();
            await using var cmd = new SqlCommand("""
SET LOCK_TIMEOUT 10000;
MERGE dbo.Institution_Reset_Progress AS t
USING (SELECT @SchoolID AS SchoolID) AS s ON t.SchoolID = s.SchoolID
WHEN MATCHED THEN UPDATE SET
    Mode = @Mode, EducationYearID = @EducationYearID, TotalRows = @TotalRows, DeletedRows = @DeletedRows,
    Status = @Status, Message = @Message, UpdatedAt = SYSUTCDATETIME()
WHEN NOT MATCHED THEN INSERT
    (SchoolID, Mode, EducationYearID, TotalRows, DeletedRows, Status, Message, UpdatedAt)
VALUES
    (@SchoolID, @Mode, @EducationYearID, @TotalRows, @DeletedRows, @Status, @Message, SYSUTCDATETIME());
""", con)
            {
                CommandTimeout = 20
            };
            cmd.Parameters.AddWithValue("@SchoolID", job.SchoolId);
            cmd.Parameters.AddWithValue("@Mode", job.Mode);
            cmd.Parameters.AddWithValue("@EducationYearID", job.YearId > 0 ? job.YearId : DBNull.Value);
            cmd.Parameters.AddWithValue("@TotalRows", s.TotalRows);
            cmd.Parameters.AddWithValue("@DeletedRows", s.DeletedRows);
            cmd.Parameters.AddWithValue("@Status", s.Status);
            cmd.Parameters.AddWithValue("@Message", (object?)Truncate(message, 500) ?? DBNull.Value);
            await cmd.ExecuteNonQueryAsync();
            return true;
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "Persisting reset progress failed.");
            return false;
        }
    }

    internal static async Task EnsureProgressTableAsync(SqlConnection con, CancellationToken ct)
    {
        await using var cmd = new SqlCommand("""
IF OBJECT_ID(N'dbo.Institution_Reset_Progress', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Institution_Reset_Progress
    (
        SchoolID         INT            NOT NULL CONSTRAINT PK_Institution_Reset_Progress PRIMARY KEY,
        Mode             VARCHAR(20)    NOT NULL,
        EducationYearID  INT            NULL,
        TotalRows        BIGINT         NOT NULL CONSTRAINT DF_InstResetProg_Total DEFAULT (0),
        DeletedRows      BIGINT         NOT NULL CONSTRAINT DF_InstResetProg_Deleted DEFAULT (0),
        Status           NVARCHAR(20)   NOT NULL,
        Message          NVARCHAR(500)  NULL,
        UpdatedAt        DATETIME2(0)   NOT NULL CONSTRAINT DF_InstResetProg_Updated DEFAULT (SYSUTCDATETIME())
    );
END
""", con);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    // ------------------------------------------------------------------ metadata

    private sealed class TableInfo
    {
        public string Name { get; init; } = "";
        public string? SchoolColumn { get; set; }
        public string? YearColumn { get; set; }
        public bool HasYear => YearColumn is not null;
        public HashSet<string> Columns { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private sealed record ForeignKey(string Child, string ChildColumn, string Parent, string ParentColumn, int Action);

    private sealed class Meta
    {
        public Dictionary<string, TableInfo> Tables { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<ForeignKey> ForeignKeys { get; } = [];
        public Dictionary<string, List<string>> DeleteTriggers { get; } = new(StringComparer.OrdinalIgnoreCase);

        public bool HasColumn(string table, string column) =>
            Tables.TryGetValue(table, out var t) && t.Columns.Contains(column);
    }

    private static async Task<Meta> LoadMetaAsync(SqlConnection con)
    {
        var meta = new Meta();
        await using var cmd = new SqlCommand("""
SELECT t.name AS TableName, c.name AS ColumnName
FROM sys.tables t
INNER JOIN sys.columns c ON c.object_id = t.object_id
WHERE t.schema_id = SCHEMA_ID(N'dbo') AND t.is_ms_shipped = 0;

SELECT OBJECT_NAME(fk.parent_object_id) AS Child, COL_NAME(fkc.parent_object_id, fkc.parent_column_id) AS ChildCol,
       OBJECT_NAME(fk.referenced_object_id) AS Parent, COL_NAME(fkc.referenced_object_id, fkc.referenced_column_id) AS ParentCol,
       fk.delete_referential_action AS DeleteAction
FROM sys.foreign_keys fk
INNER JOIN sys.foreign_key_columns fkc ON fkc.constraint_object_id = fk.object_id
WHERE fk.is_disabled = 0
  AND OBJECT_SCHEMA_NAME(fk.parent_object_id) = N'dbo' AND OBJECT_SCHEMA_NAME(fk.referenced_object_id) = N'dbo'
  AND (SELECT COUNT(*) FROM sys.foreign_key_columns x WHERE x.constraint_object_id = fk.object_id) = 1;

SELECT OBJECT_NAME(tr.parent_id) AS TableName, tr.name AS TriggerName
FROM sys.triggers tr
INNER JOIN sys.trigger_events te ON te.object_id = tr.object_id
WHERE tr.parent_class = 1 AND tr.is_disabled = 0 AND te.type_desc = N'DELETE'
  AND OBJECT_SCHEMA_NAME(tr.parent_id) = N'dbo';
""", con)
        {
            CommandTimeout = 120
        };
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var table = reader.GetString(0);
            var column = reader.GetString(1);
            if (!meta.Tables.TryGetValue(table, out var info))
                meta.Tables[table] = info = new TableInfo { Name = table };
            info.Columns.Add(column);
            if (column.Equals("SchoolID", StringComparison.OrdinalIgnoreCase)
                && (info.SchoolColumn is null || column == "SchoolID"))
                info.SchoolColumn = column;
            if (column.Equals("EducationYearID", StringComparison.OrdinalIgnoreCase))
                info.YearColumn = column;
        }

        await reader.NextResultAsync();
        while (await reader.ReadAsync())
        {
            if (reader.IsDBNull(0) || reader.IsDBNull(1) || reader.IsDBNull(2) || reader.IsDBNull(3))
                continue;
            meta.ForeignKeys.Add(new ForeignKey(
                reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                Convert.ToInt32(reader.GetValue(4))));
        }

        await reader.NextResultAsync();
        while (await reader.ReadAsync())
        {
            if (reader.IsDBNull(0))
                continue;
            var table = reader.GetString(0);
            if (!meta.DeleteTriggers.TryGetValue(table, out var list))
                meta.DeleteTriggers[table] = list = [];
            list.Add(reader.GetString(1));
        }
        return meta;
    }

    // ------------------------------------------------------------------ helpers

    private async Task<SqlConnection> OpenAsync()
    {
        var con = _connections.Create();
        await con.OpenAsync();
        return con;
    }

    private static async Task DisposeAsync(SqlConnection? con)
    {
        if (con is null)
            return;
        try { await con.DisposeAsync(); } catch { /* ignored */ }
    }

    private static void BindCommon(SqlCommand cmd, ResetJob job, bool year)
    {
        cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = job.SchoolId;
        if (year)
            cmd.Parameters.Add("@Year", SqlDbType.Int).Value = job.YearId;
    }

    private static string Q(string name) => "[" + name.Replace("]", "]]") + "]";

    private static bool IsLockConflict(SqlException ex) => ex.Number is 1222 or 1205;

    /// <summary>True when the error came from inside one of this table's DELETE triggers.</summary>
    private static bool RaisedByTrigger(SqlException ex, ResetStep step)
    {
        if (step.DeleteTriggers.Count == 0 || IsLockConflict(ex) || ex.Number == -2 || IsTransient(ex) || IsPermission(ex))
            return false;
        foreach (SqlError error in ex.Errors)
        {
            if (!string.IsNullOrEmpty(error.Procedure)
                && step.DeleteTriggers.Any(t => t.Equals(error.Procedure, StringComparison.OrdinalIgnoreCase)
                                                || error.Procedure.EndsWith("." + t, StringComparison.OrdinalIgnoreCase)))
                return true;
        }
        return false;
    }

    private static bool IsPermission(SqlException ex) => ex.Number is 229 or 230 or 262 or 297 or 300 or 1088 or 4606 or 15151;

    private static bool IsTransient(SqlException ex) =>
        ex.Number is -1 or 2 or 53 or 64 or 233 or 10053 or 10054 or 10060 or 40143 or 40197 or 40501 or 40613 or 49918 or 49919 or 49920;

    private static string Short(string? message)
    {
        var m = (message ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
        return m.Length > 400 ? m[..400] + "…" : m;
    }

    private static string? Truncate(string? value, int max) =>
        value is null ? null : value.Length <= max ? value : value[..max];

    internal static string FormatElapsed(TimeSpan ts)
    {
        if (ts.TotalHours >= 1)
            return $"{(int)ts.TotalHours}h {ts.Minutes}m {ts.Seconds}s";
        if (ts.TotalMinutes >= 1)
            return $"{(int)ts.TotalMinutes}m {ts.Seconds}s";
        return $"{ts.Seconds}s";
    }

    // ------------------------------------------------------------------ job state

    private sealed class ResetStep
    {
        public string Name { get; init; } = "";
        public string Kind { get; init; } = "Table"; // Table, Join, Custom, Images
        public string Table { get; init; } = "";
        public string Filter { get; init; } = "";
        public string Sql { get; init; } = "";
        public bool UsesYear { get; init; }
        public int BatchSize { get; init; } = DefaultBatch;
        public List<string> DeleteTriggers { get; init; } = [];
        public bool CleanAccountLog { get; init; }
        public bool BypassTried { get; set; }
        public TriggerGuard? Guard { get; init; }
        public string Status { get; set; } = "Pending";
        public long Total { get; set; } = -1;
        public long Deleted { get; set; }
        public string? Error { get; set; }
    }

    private sealed class ResetJob
    {
        private readonly object _sync = new();
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private bool _dirty = true;
        private int _current = -1;
        private string? _label;
        private string? _note;

        public string JobId { get; init; } = "";
        public int SchoolId { get; init; }
        public string Mode { get; init; } = "";
        public int YearId { get; init; }
        public List<int> ImageYears { get; init; } = [];
        public ImageTargetLoader? ImageTargets { get; init; }
        public DateTime StartedUtc { get; init; }
        public int KeepYearId { get; set; }
        public int AdminRegistrationId { get; set; }
        public List<ResetStep> Steps { get; } = [];

        public string Status { get; private set; } = "Running";
        public string Phase { get; private set; } = "Plan";
        public string? Message { get; private set; }
        public string ErrorStep { get; private set; } = "";
        public volatile bool Finished;

        public ResetStep? CurrentStep
        {
            get { lock (_sync) return _current >= 0 && _current < Steps.Count ? Steps[_current] : null; }
        }

        public string CurrentLabel()
        {
            lock (_sync) return _label ?? CurrentStep?.Name ?? Phase;
        }

        public void Update(Action change)
        {
            lock (_sync)
            {
                change();
                _dirty = true;
            }
        }

        public void SetPhase(string phase, string? label) => Update(() =>
        {
            Phase = phase;
            _label = label;
        });

        public void SetCurrent(int index, string? label) => Update(() =>
        {
            _current = index;
            _label = label;
            _note = null;
        });

        public void Note(string note) => Update(() => _note = note);

        public void Fail(string step, string message) => Update(() =>
        {
            if (Status == "Error")
                return; // keep the first failure
            Status = "Error";
            ErrorStep = step;
            Message = message;
        });

        public void Succeed() => Update(() =>
        {
            if (Status != "Running")
                return;
            Status = "Done";
            var deleted = Steps.Sum(s => s.Deleted);
            Message = $"Completed in {FormatElapsed(_clock.Elapsed)}. Rows removed: {deleted:N0}.";
        });

        public void Complete() => Update(() =>
        {
            if (Status == "Running")
            {
                Status = "Error";
                ErrorStep = CurrentStep?.Name ?? Phase;
                Message ??= "Stopped unexpectedly.";
            }
            Finished = true;
            _label = null;
            _clock.Stop();
        });

        public bool ConsumeDirty()
        {
            lock (_sync)
            {
                var d = _dirty;
                _dirty = false;
                return d;
            }
        }

        public ResetProgressDto Snapshot()
        {
            lock (_sync)
            {
                long total = 0, deleted = 0;
                foreach (var s in Steps)
                {
                    var t = s.Total < 0 ? s.Deleted : Math.Max(s.Total, s.Deleted);
                    total += t;
                    deleted += Math.Min(s.Deleted, t);
                }

                var count = Steps.Count;
                var current = _current >= 0 && _current < count ? Steps[_current] : null;
                int percent;
                if (Status == "Done")
                    percent = 100;
                else if (total > 0)
                    percent = (int)Math.Min(99, Math.Floor(100.0 * deleted / total));
                else
                    percent = count == 0 ? 0 : (int)Math.Min(99, 100.0 * Math.Max(0, _current) / count);

                var step = _label ?? current?.Name ?? "";
                if (_note is not null && Status == "Running")
                    step = step + " — " + _note;

                return new ResetProgressDto
                {
                    Ok = true,
                    HasProgress = true,
                    JobId = JobId,
                    SchoolId = SchoolId,
                    Mode = Mode,
                    EducationYearId = YearId > 0 ? YearId : null,
                    Status = Status,
                    Phase = Phase,
                    Message = Message,
                    ErrorStep = ErrorStep,
                    Step = Status == "Running" ? step : (ErrorStep.Length > 0 ? ErrorStep : ""),
                    StepIndex = current is null ? 0 : _current + 1,
                    StepCount = count,
                    StepDeleted = current?.Deleted ?? 0,
                    StepTotal = current is null ? 0 : Math.Max(current.Total, current.Deleted),
                    TotalRows = total,
                    DeletedRows = deleted,
                    Percent = percent,
                    ElapsedSeconds = (int)_clock.Elapsed.TotalSeconds,
                    Steps = Steps
                        .Where(s => s.Total > 0 || s.Deleted > 0 || s.Error is not null || s.Status is "Running" || s.Kind == "Custom")
                        .Take(300)
                        .Select(s => new ResetStepDto
                        {
                            Name = s.Name,
                            Status = s.Status,
                            Deleted = s.Deleted,
                            Total = s.Total < 0 ? s.Deleted : Math.Max(s.Total, s.Deleted),
                            Error = s.Error
                        })
                        .ToList()
                };
            }
        }
    }
}
