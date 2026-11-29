using Microsoft.Data.SqlClient;

namespace Sikkhaloy.SyncApi.Services.Agent;

/// <summary>
/// Keeps AI_Pack_Purchase in step with AAP_Invoice: an Authority "invoice" top-up creates an Unpaid purchase linked
/// to an unpaid 'AI' invoice (credits are granted at once). When that invoice is fully paid (authority payment
/// collection, ShurjoPay invoice payment, or the legacy web app), the purchase becomes Paid.
/// Runs after the payment transaction commits (never inside it, so it can never roll back a real payment) and
/// lazily whenever the AI billing pages load, so payments made by other apps are picked up too.
/// Safe when the AI tables are not installed yet.
/// </summary>
public static class AiInvoiceSync
{
    private const string Sql = """
IF OBJECT_ID(N'dbo.AI_Pack_Purchase', N'U') IS NOT NULL
BEGIN
    UPDATE p
    SET p.Status = N'Paid', p.PaidAt = SYSDATETIME()
    FROM dbo.AI_Pack_Purchase AS p
    INNER JOIN dbo.AAP_Invoice AS i ON i.InvoiceID = p.InvoiceID AND i.SchoolID = p.SchoolID
    WHERE p.Status = N'Unpaid'
      AND p.InvoiceID IS NOT NULL
      AND (@SchoolID = 0 OR p.SchoolID = @SchoolID)
      AND ISNULL(i.PaidAmount, 0) >= i.TotalAmount - ISNULL(i.Discount, 0);
    SELECT @@ROWCOUNT;
END
ELSE
    SELECT 0;
""";

    /// <summary>Marks Unpaid AI purchases Paid when their invoice is paid. <paramref name="schoolId"/> 0 = all schools.</summary>
    public static async Task<int> MarkPaidAsync(SqlConnection con, SqlTransaction? tx, int schoolId, CancellationToken ct)
    {
        await using var cmd = new SqlCommand(Sql, con, tx) { CommandTimeout = 20 };
        cmd.Parameters.AddWithValue("@SchoolID", Math.Max(0, schoolId));
        var n = await cmd.ExecuteScalarAsync(ct);
        return n is null or DBNull ? 0 : Convert.ToInt32(n);
    }

    /// <summary>Best-effort variant on its own connection: logs and swallows errors (a payment must never fail because of this).</summary>
    public static async Task<int> TryMarkPaidAsync(EduConnectionFactory connections, int schoolId, ILogger? log, CancellationToken ct)
    {
        try
        {
            await using var con = connections.Create();
            await con.OpenAsync(ct);
            var n = await MarkPaidAsync(con, null, schoolId, ct);
            if (n > 0)
                log?.LogInformation("AI invoice sync: {Count} AI pack purchase(s) marked Paid (school {SchoolID}).", n, schoolId);
            return n;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log?.LogWarning(ex, "AI invoice sync failed (school {SchoolID}).", schoolId);
            return 0;
        }
    }
}