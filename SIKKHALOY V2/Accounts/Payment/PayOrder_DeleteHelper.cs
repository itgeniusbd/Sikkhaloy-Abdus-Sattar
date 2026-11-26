using System;
using System.Collections.Generic;
using System.Configuration;
using System.Data;
using System.Data.SqlClient;
using System.Linq;

namespace EDUCATION.COM.ACCOUNTS.Payment
{
    public class PayOrderBlocked
    {
        public int PayOrderID { get; set; }
        public string PayFor { get; set; }
        public int RecordCount { get; set; }
        public decimal RecordAmount { get; set; }
        public decimal PaidAmount { get; set; }
    }

    public class PayOrderFailed
    {
        public int PayOrderID { get; set; }
        public string PayFor { get; set; }
        public string Message { get; set; }
    }

    public class PayOrderDeleteResult
    {
        public PayOrderDeleteResult()
        {
            DeletedIds = new List<int>();
            Blocked = new List<PayOrderBlocked>();
            Failed = new List<PayOrderFailed>();
        }

        public int Requested { get; set; }
        public int NotFound { get; set; }
        public List<int> DeletedIds { get; private set; }
        public List<PayOrderBlocked> Blocked { get; private set; }
        public List<PayOrderFailed> Failed { get; private set; }
    }

    public static class PayOrder_DeleteHelper
    {
        public const int DefaultBatchSize = 50;

        private const string DeleteDiscountSql =
            "DELETE FROM Income_Discount_Record WHERE SchoolID = @SchoolID AND PayOrderID IN (SELECT id FROM dbo.In_Function_Parameter(@IDs))";

        private const string DeleteAttendanceSql =
            @"IF OBJECT_ID(N'dbo.Attendance_Monthly_Report', N'U') IS NOT NULL
              DELETE FROM Attendance_Monthly_Report
              WHERE SchoolID = @SchoolID
                AND PayOrderID IN (SELECT id FROM dbo.In_Function_Parameter(@IDs))";

        // The NOT EXISTS guard keeps payment history safe even if a payment is saved after the check below.
        private const string DeletePayOrderSql =
            @"DELETE FROM Income_PayOrder
              WHERE SchoolID = @SchoolID
                AND PaidAmount <= 0
                AND PayOrderID IN (SELECT id FROM dbo.In_Function_Parameter(@IDs))
                AND NOT EXISTS (SELECT 1 FROM Income_PaymentRecord pr WHERE pr.PayOrderID = Income_PayOrder.PayOrderID)";

        /// <summary>
        /// Removes unpaid pay orders. Pay orders that have payment records (or a paid amount)
        /// are never deleted and are returned in Blocked. Every other pay order is removed
        /// independently, so one problem order cannot stop the rest.
        /// </summary>
        public static PayOrderDeleteResult DeleteBatch(int schoolId, string commaSeparatedIds)
        {
            var result = new PayOrderDeleteResult();
            string[] payOrderIds = ParseIds(commaSeparatedIds);
            result.Requested = payOrderIds.Length;
            if (payOrderIds.Length == 0 || schoolId <= 0)
                return result;

            string connStr = ConfigurationManager.ConnectionStrings["EducationConnectionString"].ConnectionString;
            string idsParam = string.Join(",", payOrderIds);

            using (SqlConnection con = new SqlConnection(connStr))
            {
                con.Open();

                var deletable = new List<int>();
                var payFor = new Dictionary<int, string>();

                using (SqlCommand cmd = new SqlCommand(
                    @"SELECT po.PayOrderID, po.PayFor, po.PaidAmount,
                             ISNULL(pr.RecCount, 0) AS RecCount,
                             ISNULL(pr.RecAmount, 0) AS RecAmount
                      FROM Income_PayOrder po
                      LEFT JOIN (SELECT r.PayOrderID, COUNT(*) AS RecCount, SUM(r.PaidAmount) AS RecAmount
                                 FROM Income_PaymentRecord r
                                 WHERE r.PayOrderID IN (SELECT id FROM dbo.In_Function_Parameter(@IDs))
                                 GROUP BY r.PayOrderID) pr ON pr.PayOrderID = po.PayOrderID
                      WHERE po.SchoolID = @SchoolID
                        AND po.PayOrderID IN (SELECT id FROM dbo.In_Function_Parameter(@IDs))", con))
                {
                    cmd.CommandTimeout = 90;
                    cmd.Parameters.AddWithValue("@SchoolID", schoolId);
                    cmd.Parameters.AddWithValue("@IDs", idsParam);
                    using (SqlDataReader dr = cmd.ExecuteReader())
                    {
                        while (dr.Read())
                        {
                            int id = Convert.ToInt32(dr["PayOrderID"]);
                            string name = dr["PayFor"] == DBNull.Value ? "" : Convert.ToString(dr["PayFor"]);
                            decimal paid = dr["PaidAmount"] == DBNull.Value ? 0m : Convert.ToDecimal(dr["PaidAmount"]);
                            int recCount = Convert.ToInt32(dr["RecCount"]);
                            decimal recAmount = Convert.ToDecimal(dr["RecAmount"]);
                            payFor[id] = name;

                            if (recCount > 0 || paid > 0)
                                result.Blocked.Add(new PayOrderBlocked
                                {
                                    PayOrderID = id,
                                    PayFor = name,
                                    RecordCount = recCount,
                                    RecordAmount = recAmount,
                                    PaidAmount = paid
                                });
                            else
                                deletable.Add(id);
                        }
                    }
                }

                result.NotFound = payOrderIds.Length - deletable.Count - result.Blocked.Count;
                if (deletable.Count == 0)
                    return result;

                // Fast path: all deletable orders in one transaction.
                if (!TryDeleteSet(con, schoolId, deletable, result.DeletedIds))
                {
                    // Something in the set failed: retry one by one so good orders still go through.
                    result.DeletedIds.Clear();
                    foreach (int id in deletable)
                    {
                        var one = new List<int>();
                        string error;
                        if (TryDeleteSet(con, schoolId, new List<int> { id }, one, out error))
                        {
                            if (one.Count > 0)
                                result.DeletedIds.Add(id);
                            else
                                result.Blocked.Add(new PayOrderBlocked { PayOrderID = id, PayFor = payFor[id] });
                        }
                        else
                        {
                            result.Failed.Add(new PayOrderFailed { PayOrderID = id, PayFor = payFor[id], Message = error });
                        }
                    }
                }
                else
                {
                    // The NOT EXISTS guard may skip an order that got a payment in the meantime.
                    var skipped = deletable.Except(result.DeletedIds).ToList();
                    foreach (int id in skipped)
                        result.Blocked.Add(new PayOrderBlocked { PayOrderID = id, PayFor = payFor[id] });
                }
            }

            return result;
        }

        private static bool TryDeleteSet(SqlConnection con, int schoolId, List<int> ids, List<int> deletedIds)
        {
            string error;
            return TryDeleteSet(con, schoolId, ids, deletedIds, out error);
        }

        private static bool TryDeleteSet(SqlConnection con, int schoolId, List<int> ids, List<int> deletedIds, out string error)
        {
            error = null;
            string idsParam = string.Join(",", ids);
            using (SqlTransaction tx = con.BeginTransaction())
            {
                try
                {
                    // Only touch side tables for orders that really have no payment record.
                    string safeIds = SelectSafeIds(con, tx, schoolId, idsParam);
                    if (safeIds.Length == 0)
                    {
                        tx.Commit();
                        return true;
                    }

                    ExecuteDelete(con, tx, schoolId, safeIds, DeleteDiscountSql);
                    ExecuteDelete(con, tx, schoolId, safeIds, DeleteAttendanceSql);
                    ExecuteDelete(con, tx, schoolId, safeIds, DeletePayOrderSql);

                    // Report which of the safe ids are really gone.
                    var gone = new List<int>();
                    using (SqlCommand cmd = new SqlCommand(
                        "SELECT id FROM dbo.In_Function_Parameter(@IDs) WHERE id NOT IN (SELECT PayOrderID FROM Income_PayOrder WHERE SchoolID = @SchoolID AND PayOrderID IN (SELECT id FROM dbo.In_Function_Parameter(@IDs)))", con, tx))
                    {
                        cmd.Parameters.AddWithValue("@SchoolID", schoolId);
                        cmd.Parameters.AddWithValue("@IDs", safeIds);
                        using (SqlDataReader dr = cmd.ExecuteReader())
                            while (dr.Read())
                                gone.Add(Convert.ToInt32(dr[0]));
                    }

                    tx.Commit();
                    deletedIds.AddRange(gone);
                    return true;
                }
                catch (SqlException ex)
                {
                    try { tx.Rollback(); } catch { }
                    error = ex.Message;
                    return false;
                }
            }
        }

        private static string SelectSafeIds(SqlConnection con, SqlTransaction tx, int schoolId, string idsParam)
        {
            var safe = new List<string>();
            using (SqlCommand cmd = new SqlCommand(
                @"SELECT po.PayOrderID FROM Income_PayOrder po
                  WHERE po.SchoolID = @SchoolID AND po.PaidAmount <= 0
                    AND po.PayOrderID IN (SELECT id FROM dbo.In_Function_Parameter(@IDs))
                    AND NOT EXISTS (SELECT 1 FROM Income_PaymentRecord r WHERE r.PayOrderID = po.PayOrderID)", con, tx))
            {
                cmd.CommandTimeout = 90;
                cmd.Parameters.AddWithValue("@SchoolID", schoolId);
                cmd.Parameters.AddWithValue("@IDs", idsParam);
                using (SqlDataReader dr = cmd.ExecuteReader())
                    while (dr.Read())
                        safe.Add(Convert.ToString(dr[0]));
            }
            return string.Join(",", safe);
        }

        public static string[] ParseIds(string commaSeparatedIds)
        {
            if (string.IsNullOrWhiteSpace(commaSeparatedIds))
                return new string[0];

            return commaSeparatedIds
                .Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(id => id.Trim())
                .Where(id => id.Length > 0 && id.All(char.IsDigit))
                .Distinct()
                .ToArray();
        }

        private static int ExecuteDelete(SqlConnection con, SqlTransaction tx, int schoolId, string idsParam, string sql)
        {
            using (SqlCommand cmd = new SqlCommand(sql, con, tx))
            {
                cmd.CommandTimeout = 90;
                cmd.Parameters.AddWithValue("@SchoolID", schoolId);
                cmd.Parameters.AddWithValue("@IDs", idsParam);
                return cmd.ExecuteNonQuery();
            }
        }
    }
}
