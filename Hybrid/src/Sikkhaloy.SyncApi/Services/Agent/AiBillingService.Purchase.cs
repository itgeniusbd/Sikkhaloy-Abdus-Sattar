using System.Globalization;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Sikkhaloy.Shared.Agent;
using Sikkhaloy.Shared.Auth;

namespace Sikkhaloy.SyncApi.Services.Agent;

/// <summary>Verified gateway payment for an AI pack (built by ShurjoPayCallbackService after verification).</summary>
public sealed record AiPaymentProof(
    string SpOrderId, string OrderId, int SchoolId, string Note, decimal Amount, decimal RecvAmount, decimal Payable,
    string Method, string TrxId, string SpCode);

/// <summary>AI billing page (/ai/billing), model choice and ShurjoPay pack purchase (reuses the SMS recharge flow).</summary>
public sealed partial class AiBillingService
{
    public const string OrderPrefix = "AIPK_";
    public const string NotePrefix = "AI_PACK|";

    internal static AiModelDto ToModelDto(AiModelRow m, AiSettings settings, decimal revenuePerCredit, IAiProviderStatus providers)
    {
        var margin = revenuePerCredit > 0 ? AiModelResolver.MarginPercent(m, settings, revenuePerCredit, ocr: false) : (decimal?)null;
        var ocrMargin = revenuePerCredit > 0 && m.SupportsVision ? AiModelResolver.MarginPercent(m, settings, revenuePerCredit, ocr: true) : (decimal?)null;
        var worst = new[] { margin, ocrMargin }.Where(x => x.HasValue).Select(x => x!.Value).DefaultIfEmpty(100m).Min();
        return new AiModelDto
        {
            ModelID = m.ModelID,
            Provider = m.Provider,
            ProviderModelId = m.ProviderModelId,
            DisplayNameBn = m.DisplayNameBn,
            DisplayNameEn = m.DisplayNameEn,
            DescriptionBn = m.DescriptionBn,
            Tier = m.Tier,
            TierLabelBn = m.TierLabelBn,
            Multiplier = m.Multiplier,
            TaskWeightsJson = m.TaskWeightsJson,
            SupportsVision = m.SupportsVision,
            SupportsAudio = m.SupportsAudio,
            CostInputPer1M = m.CostInputPer1M,
            CostOutputPer1M = m.CostOutputPer1M,
            NextCostInputPer1M = m.NextCostInputPer1M,
            NextCostOutputPer1M = m.NextCostOutputPer1M,
            NextCostFrom = m.NextCostFrom,
            CostVerifiedAt = m.CostVerifiedAt,
            Status = m.Status,
            DeprecatedAfter = m.DeprecatedAfter,
            FallbackModelID = m.FallbackModelID,
            IsEnabled = m.IsEnabled,
            SortOrder = m.SortOrder,
            ProviderConfigured = providers.IsConfigured(m.Provider),
            ProviderSupported = providers.IsSupported(m.Provider),
            MarginPercent = margin.HasValue ? Math.Round(margin.Value, 1) : null,
            OcrMarginPercent = ocrMargin.HasValue ? Math.Round(ocrMargin.Value, 1) : null,
            MarginLevel = revenuePerCredit > 0 ? AiModelResolver.MarginLevel(worst, settings) : "ok",
            CostPerTaskBdt = Math.Round(AiModelResolver.CostPerTaskBdt(m, settings, ocr: false), 4)
        };
    }

    /// <summary>Revenue per credit for margin checks: the custom purchase price per credit (fixed packs are retired).</summary>
    internal static decimal RevenuePerCredit(AiSettings settings) => AiModelResolver.RevenuePerCredit(settings);

    /// <summary>Credits per action category for this school's model (tier x multiplier, message credit included).</summary>
    internal static List<AiActionCostDto> Costs(AiQuote? answer, AiSettings settings) =>
        answer is null
            ? []
            : AgentActionTiers.All.Select(t => new AiActionCostDto
            {
                Key = t.Key,
                Label = t.LabelBn,
                Credits = AiModelResolver.Build(answer.Model, settings, t.Key).TotalCredits
            }).ToList();

    /// <summary>Price (BDT, before the gateway fee) of a custom purchase.</summary>
    internal static decimal PriceOf(int credits, AiSettings settings) => Math.Round(credits * settings.PricePerCredit, 2);

    // ------------------------------------------------------------------ page

    public async Task<AiBillingPageDto> GetPageAsync(SessionSnapshot s, bool canBuy, bool canChangeModel, CancellationToken ct)
    {
        var dto = new AiBillingPageDto { LocalMode = _local.IsLocal, CanBuy = canBuy, CanChangeModel = canChangeModel };
        if (s.SchoolID <= 0 || !await IsReadyAsync(ct))
        {
            dto.Meter = new AiMeterDto { Ready = false };
            return dto;
        }

        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await AiInvoiceSync.MarkPaidAsync(con, null, s.SchoolID, ct);
        var settings = await LoadSettingsAsync(con, null, ct);
        var models = await LoadModelsAsync(con, null, ct);
        var wallet = await GetWalletAsync(con, s.SchoolID, settings, ct);
        var packs = await LoadPacksAsync(con, null, activeOnly: true, settings, ct);
        var answer = Quote(models, settings, wallet, AiTaskKeys.Answer);
        dto.Meter = BuildMeter(wallet, settings, answer);
        dto.Packs = packs;
        dto.PricePerCredit = settings.PricePerCredit;
        dto.MinPurchaseCredits = settings.MinPurchaseCredits;
        dto.MaxPurchaseCredits = settings.MaxPurchaseCredits;
        dto.GatewayFeePerThousand = settings.GatewayFeePerThousand;
        dto.Costs = Costs(answer, settings);
        dto.SchoolModelID = wallet.DefaultModelID;
        dto.OcrModelID = wallet.OcrModelID;
        var revenue = RevenuePerCredit(settings);
        var today = AiTime.DhakaToday;
        dto.Models = models
            .Where(m => AiModelResolver.IsUsable(m, AiTaskKeys.Answer, _providers.IsReady, today))
            .Select(m => ToModelDto(m, settings, revenue, _providers))
            .ToList();

        await using (var cmd = new SqlCommand("""
SELECT TOP (50) p.PurchaseID, p.SchoolID, p.Credits, p.PriceBdt, p.GatewayFeeBdt, p.TotalBdt, p.Source, p.Status,
       p.OrderID, p.Note, p.CreatedAt, p.PaidAt, k.PackName
FROM dbo.AI_Pack_Purchase AS p
LEFT JOIN dbo.AI_Pack AS k ON k.PackID = p.PackID
WHERE p.SchoolID = @SchoolID
ORDER BY p.PurchaseID DESC
""", con))
        {
            cmd.Parameters.AddWithValue("@SchoolID", s.SchoolID);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
                dto.Purchases.Add(ReadPurchase(r));
        }

        await using (var cmd = new SqlCommand("""
SELECT TOP (100) a.CreatedAt, a.UserName, a.ToolName, a.Status, ISNULL(a.CreditsCharged, 0) AS Credits,
       m.DisplayNameBn, m.DisplayNameEn
FROM dbo.AI_Agent_Action AS a
LEFT JOIN dbo.AI_Model AS m ON m.ModelID = a.ModelID
WHERE a.SchoolID = @SchoolID AND (a.Kind = N'Write' OR ISNULL(a.CreditsCharged, 0) > 0)
ORDER BY a.ActionID DESC
""", con))
        {
            cmd.Parameters.AddWithValue("@SchoolID", s.SchoolID);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var bn = AiDb.NStr(r, "DisplayNameBn");
                dto.Usage.Add(new AiUsageRowDto
                {
                    CreatedAt = AiDb.Date(r, "CreatedAt"),
                    UserName = AiDb.Str(r, "UserName"),
                    ToolName = AiDb.Str(r, "ToolName"),
                    Status = AiDb.Str(r, "Status"),
                    ModelName = string.IsNullOrWhiteSpace(bn) ? AiDb.NStr(r, "DisplayNameEn") : bn,
                    Credits = AiDb.Int(r, "Credits")
                });
            }
        }

        dto.Notifications = await GetNotificationsAsync(s.SchoolID, unreadOnly: false, take: 20, ct);
        return dto;
    }

    internal static AiPurchaseRowDto ReadPurchase(SqlDataReader r) => new()
    {
        PurchaseID = AiDb.Int(r, "PurchaseID"),
        SchoolID = AiDb.Int(r, "SchoolID"),
        SchoolName = AiDb.Has(r, "SchoolName") ? AiDb.NStr(r, "SchoolName") : null,
        PackName = AiDb.NStr(r, "PackName"),
        Credits = AiDb.Int(r, "Credits"),
        PriceBdt = AiDb.Dec(r, "PriceBdt"),
        GatewayFeeBdt = AiDb.Dec(r, "GatewayFeeBdt"),
        TotalBdt = AiDb.Dec(r, "TotalBdt"),
        Source = AiDb.Str(r, "Source"),
        Status = AiDb.Str(r, "Status"),
        OrderID = AiDb.NStr(r, "OrderID"),
        Note = AiDb.NStr(r, "Note"),
        CreatedAt = AiDb.Date(r, "CreatedAt"),
        PaidAt = AiDb.NDate(r, "PaidAt")
    };

    // ------------------------------------------------------------------ model choice (per school)

    public async Task<AiResult> SelectModelAsync(SessionSnapshot s, AiSelectModelRequest? request, CancellationToken ct)
    {
        if (s.SchoolID <= 0 || !await IsReadyAsync(ct))
            return new AiResult { Error = "ai.notInstalled" };
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        var models = await LoadModelsAsync(con, null, ct);
        var today = AiTime.DhakaToday;
        int? modelId = request?.ModelID is > 0 ? request.ModelID : null;
        int? ocrId = request?.OcrModelID is > 0 ? request.OcrModelID : null;
        if (modelId is { } mid && !models.Any(m => m.ModelID == mid && AiModelResolver.IsUsable(m, AiTaskKeys.Answer, _providers.IsReady, today)))
            return new AiResult { Error = "ai.modelUnavailable", Message = "এই মডেলটি এখন ব্যবহারযোগ্য নয়।" };
        if (ocrId is { } oid && !models.Any(m => m.ModelID == oid && AiModelResolver.IsUsable(m, AiTaskKeys.OcrMarks, _providers.IsReady, today)))
            return new AiResult { Error = "ai.modelUnavailable", Message = "এই মডেলটি ছবি পড়তে পারে না বা এখন ব্যবহারযোগ্য নয়।" };

        await using var tx = (SqlTransaction)await con.BeginTransactionAsync(ct);
        try
        {
            var settings = await LoadSettingsAsync(con, tx, ct);
            var before = await GetWalletAsync(con, tx, s.SchoolID, settings, ct);
            await using (var cmd = new SqlCommand("""
UPDATE dbo.AI_School_Wallet SET DefaultModelID = @Model, OcrModelID = @Ocr, UpdatedAt = SYSDATETIME() WHERE SchoolID = @SchoolID
""", con, tx))
            {
                cmd.Parameters.AddWithValue("@SchoolID", s.SchoolID);
                cmd.Parameters.AddWithValue("@Model", AiDb.Db(modelId));
                cmd.Parameters.AddWithValue("@Ocr", AiDb.Db(ocrId));
                await cmd.ExecuteNonQueryAsync(ct);
            }
            await AuditAsync(con, tx, "SchoolModel", modelId, s.SchoolID,
                JsonSerializer.Serialize(new { before.DefaultModelID, before.OcrModelID }),
                JsonSerializer.Serialize(new { DefaultModelID = modelId, OcrModelID = ocrId }), false, null, s.RegistrationID, ct);
            await tx.CommitAsync(ct);
            return new AiResult { Succeeded = true, Message = "মডেল সংরক্ষণ হয়েছে।" };
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    internal static async Task AuditAsync(
        SqlConnection con, SqlTransaction? tx, string entityType, int? entityId, int? schoolId, string? oldJson, string? newJson,
        bool forced, string? reason, int registrationId, CancellationToken ct)
    {
        await using var cmd = new SqlCommand("""
INSERT INTO dbo.AI_Billing_AuditLog (EntityType, EntityID, SchoolID, OldJson, NewJson, NegativeMarginForced, Reason, RegistrationID)
VALUES (@Type, @EntityID, @SchoolID, @Old, @New, @Forced, @Reason, @RegID)
""", con, tx);
        cmd.Parameters.AddWithValue("@Type", Trim(entityType, 30));
        cmd.Parameters.AddWithValue("@EntityID", AiDb.Db(entityId));
        cmd.Parameters.AddWithValue("@SchoolID", AiDb.Db(schoolId));
        cmd.Parameters.AddWithValue("@Old", AiDb.Db(oldJson));
        cmd.Parameters.AddWithValue("@New", AiDb.Db(newJson));
        cmd.Parameters.AddWithValue("@Forced", forced);
        cmd.Parameters.AddWithValue("@Reason", AiDb.Db(reason is null ? null : Trim(reason, 300)));
        cmd.Parameters.AddWithValue("@RegID", registrationId);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    // ------------------------------------------------------------------ purchase (ShurjoPay)

    public async Task<AiBuyResult> StartPurchaseAsync(SessionSnapshot s, AiBuyRequest? request, CancellationToken ct)
    {
        if (s.SchoolID <= 0 || !await IsReadyAsync(ct))
            return new AiBuyResult { Error = "ai.notInstalled" };

        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        var settings = await LoadSettingsAsync(con, null, ct);
        AiPackDto? pack;
        if (request is { Credits: not 0 })
        {
            // custom amount (like an SMS balance top-up): whole credits between the min and max settings
            var credits = request.Credits;
            if (credits < settings.MinPurchaseCredits)
                return new AiBuyResult { Error = "ai.buyMin", Message = $"কমপক্ষে {settings.MinPurchaseCredits} ক্রেডিট কিনতে হবে।" };
            if (credits > settings.MaxPurchaseCredits)
                return new AiBuyResult { Error = "ai.buyMax", Message = $"একবারে সর্বোচ্চ {settings.MaxPurchaseCredits} ক্রেডিট কেনা যায়।" };
            var price = PriceOf(credits, settings);
            if (price <= 0)
                return new AiBuyResult { Error = "ai.buyMin", Message = "ক্রেডিটের দাম সেট করা নেই। কর্তৃপক্ষের সাথে যোগাযোগ করুন।" };
            var fee = GatewayFee(price, settings);
            pack = new AiPackDto { PackID = 0, PackName = "AI Credits", Credits = credits, PriceBdt = price, GatewayFeeBdt = fee, TotalBdt = price + fee };
        }
        else
        {
            var packs = await LoadPacksAsync(con, null, activeOnly: true, settings, ct);
            pack = packs.FirstOrDefault(p => p.PackID == (request?.PackID ?? 0));
            if (pack is null)
                return new AiBuyResult { Error = "ai.packNotFound", Message = $"কত ক্রেডিট কিনবেন লিখুন (কমপক্ষে {settings.MinPurchaseCredits})।" };
            if (pack.PriceBdt <= 0)
                return new AiBuyResult { Error = "ai.packNotFound", Message = "এই প্যাকটি অনলাইনে কেনা যায় না।" };
        }

        // Local / dev office: no live gateway and no credit (same as SMS recharge "localPay").
        if (_local.IsLocal)
            return new AiBuyResult { Succeeded = true, LocalMode = true, Message = "ai.localPay", TotalBdt = pack.TotalBdt };
        if (!_orders.IsConfigured)
            return new AiBuyResult { Error = "ai.payNotConfigured", Message = "অনলাইন পেমেন্ট কনফিগার করা নেই। কর্তৃপক্ষের সাথে যোগাযোগ করুন।" };

        int purchaseId;
        await using (var ins = new SqlCommand("""
INSERT INTO dbo.AI_Pack_Purchase (SchoolID, PackID, Credits, PriceBdt, GatewayFeeBdt, TotalBdt, Source, Status, RegistrationID)
VALUES (@SchoolID, @PackID, @Credits, @Price, @Fee, @Total, N'ShurjoPay', N'Pending', @RegID);
SELECT CAST(SCOPE_IDENTITY() AS INT);
""", con))
        {
            ins.Parameters.AddWithValue("@SchoolID", s.SchoolID);
            ins.Parameters.AddWithValue("@PackID", pack.PackID > 0 ? pack.PackID : DBNull.Value);
            ins.Parameters.AddWithValue("@Credits", pack.Credits);
            ins.Parameters.AddWithValue("@Price", pack.PriceBdt);
            ins.Parameters.AddWithValue("@Fee", pack.GatewayFeeBdt);
            ins.Parameters.AddWithValue("@Total", pack.TotalBdt);
            ins.Parameters.AddWithValue("@RegID", s.RegistrationID);
            purchaseId = Convert.ToInt32(await ins.ExecuteScalarAsync(ct));
        }

        var orderId = $"{OrderPrefix}{s.SchoolID}_{purchaseId}_{AiTime.DhakaNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture)}";
        await SetPurchaseAsync(con, purchaseId, "OrderID = @V", orderId, ct);

        var customer = await LoadCustomerAsync(con, s, ct);
        var note = $"{NotePrefix}{purchaseId}|{pack.PackID}|{s.RegistrationID}|{s.SchoolID}";
        ShurjoPayOrderClient.OrderResult order;
        try
        {
            order = await _orders.CreateOrderAsync(orderId, s.SchoolID, pack.TotalBdt, pack.PriceBdt, customer, note, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException)
        {
            order = new ShurjoPayOrderClient.OrderResult(null, null, "ShurjoPay সংযোগ ব্যর্থ।");
        }

        if (string.IsNullOrWhiteSpace(order.CheckoutUrl))
        {
            await using var fail = new SqlCommand(
                "UPDATE dbo.AI_Pack_Purchase SET Status = N'Failed', Note = @Note WHERE PurchaseID = @ID AND Status = N'Pending'", con);
            fail.Parameters.AddWithValue("@ID", purchaseId);
            fail.Parameters.AddWithValue("@Note", Trim(order.Error ?? "checkout failed", 300));
            await fail.ExecuteNonQueryAsync(ct);
            return new AiBuyResult { Error = "ai.payFail", Message = order.Error ?? "পেমেন্ট শুরু করা যায়নি।" };
        }

        if (!string.IsNullOrWhiteSpace(order.SpOrderId))
        {
            try
            {
                await SetPurchaseAsync(con, purchaseId, "SP_OrderID = @V", Trim(order.SpOrderId, 64), ct);
            }
            catch (SqlException ex) when (AiDb.IsDuplicateKey(ex))
            {
                // gateway re-used an order id: the callback still finds the purchase through the AI_PACK note
            }
        }

        return new AiBuyResult
        {
            Succeeded = true,
            CheckoutUrl = order.CheckoutUrl,
            SpOrderId = order.SpOrderId,
            TotalBdt = pack.TotalBdt
        };
    }

    private static async Task SetPurchaseAsync(SqlConnection con, int purchaseId, string assignment, string value, CancellationToken ct)
    {
        await using var cmd = new SqlCommand($"UPDATE dbo.AI_Pack_Purchase SET {assignment} WHERE PurchaseID = @ID", con);
        cmd.Parameters.AddWithValue("@ID", purchaseId);
        cmd.Parameters.AddWithValue("@V", value);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task<ShurjoPayOrderClient.OrderCustomer> LoadCustomerAsync(SqlConnection con, SessionSnapshot s, CancellationToken ct)
    {
        string name = s.SchoolName, phone = "01700000000", email = "info@school.com", address = "Dhaka";
        await using var cmd = new SqlCommand("SELECT TOP 1 SchoolName, Phone, Email, Address FROM dbo.SchoolInfo WHERE SchoolID = @SchoolID", con);
        cmd.Parameters.AddWithValue("@SchoolID", s.SchoolID);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (await r.ReadAsync(ct))
        {
            name = Pick(r["SchoolName"]?.ToString(), name);
            var firstPhone = (r["Phone"]?.ToString() ?? "")
                .Split([',', '/', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .FirstOrDefault();
            phone = Pick(firstPhone, phone);
            email = Pick(r["Email"]?.ToString(), email);
            address = Pick(r["Address"]?.ToString(), address);
        }
        return new ShurjoPayOrderClient.OrderCustomer(Trim(name, 50), phone, email, Trim(address, 200));

        static string Pick(string? value, string fallback) => string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
    }

    /// <summary>
    /// Credits a verified ShurjoPay payment exactly once: purchase row locked (UPDLOCK), amount must cover the pack
    /// price, wallet + ledger (UNIQUE (PurchaseID, EntryType)) + 'AI' invoice / receipt / payment record /
    /// online-payment log in one transaction. Re-delivered callbacks return true without crediting again.
    /// </summary>
    public async Task<bool> CompletePurchaseAsync(AiPaymentProof proof, CancellationToken ct)
    {
        var (purchaseId, noteSchool, regFromNote) = ParseNote(proof.Note, proof.OrderId);
        if (purchaseId <= 0 || !await IsReadyAsync(ct))
            return false;

        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using var tx = (SqlTransaction)await con.BeginTransactionAsync(ct);
        try
        {
            int schoolId, credits, packId;
            int? regId;
            decimal price;
            string status, orderId, packName;
            await using (var get = new SqlCommand("""
SELECT p.SchoolID, p.PackID, p.Credits, p.PriceBdt, p.Status, p.OrderID, p.RegistrationID, k.PackName
FROM dbo.AI_Pack_Purchase AS p WITH (UPDLOCK, HOLDLOCK)
LEFT JOIN dbo.AI_Pack AS k ON k.PackID = p.PackID
WHERE p.PurchaseID = @ID
""", con, tx))
            {
                get.Parameters.AddWithValue("@ID", purchaseId);
                await using var r = await get.ExecuteReaderAsync(ct);
                if (!await r.ReadAsync(ct))
                {
                    await r.DisposeAsync();
                    await tx.RollbackAsync(ct);
                    return false;
                }
                schoolId = AiDb.Int(r, "SchoolID");
                packId = AiDb.Int(r, "PackID");
                credits = AiDb.Int(r, "Credits");
                price = AiDb.Dec(r, "PriceBdt");
                status = AiDb.Str(r, "Status");
                orderId = AiDb.Str(r, "OrderID");
                regId = AiDb.NInt(r, "RegistrationID") ?? (regFromNote > 0 ? regFromNote : null);
                packName = AiDb.Str(r, "PackName"); // empty for a custom-amount purchase
            }

            if (status == "Paid")
            {
                await tx.CommitAsync(ct);
                return true;
            }
            var claimedSchool = proof.SchoolId > 0 ? proof.SchoolId : noteSchool;
            if (claimedSchool > 0 && claimedSchool != schoolId)
            {
                await tx.RollbackAsync(ct);
                return false;
            }
            if (proof.OrderId.StartsWith(OrderPrefix, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(proof.OrderId, orderId, StringComparison.OrdinalIgnoreCase))
            {
                await tx.RollbackAsync(ct);
                return false;
            }

            var paid = new[] { proof.RecvAmount, proof.Amount, proof.Payable }.Max();
            if (paid + 0.01m < price)
            {
                await using var bad = new SqlCommand(
                    "UPDATE dbo.AI_Pack_Purchase SET Status = N'Failed', Note = @Note WHERE PurchaseID = @ID", con, tx);
                bad.Parameters.AddWithValue("@ID", purchaseId);
                bad.Parameters.AddWithValue("@Note", Trim($"amount mismatch: paid {paid:F2} < price {price:F2}", 300));
                await bad.ExecuteNonQueryAsync(ct);
                await tx.CommitAsync(ct);
                return false;
            }

            await using (var dup = new SqlCommand(
                "SELECT COUNT(*) FROM dbo.AAP_Invoice_OnlinePayment WITH (UPDLOCK, HOLDLOCK) WHERE SP_OrderID = @OID", con, tx))
            {
                dup.Parameters.AddWithValue("@OID", proof.SpOrderId);
                if (Convert.ToInt32(await dup.ExecuteScalarAsync(ct)) > 0)
                {
                    await tx.RollbackAsync(ct);
                    return true;
                }
            }

            // wallet + ledger
            var settings = await LoadSettingsAsync(con, tx, ct);
            await GetWalletAsync(con, tx, schoolId, settings, ct);
            await using (var credit = new SqlCommand("""
DECLARE @after TABLE (FreeUsed INT, PaidBalance INT);
UPDATE dbo.AI_School_Wallet
SET PaidBalance = PaidBalance + @Credits, LastPackCredits = @Credits, LowNotifiedAt = NULL, ZeroNotifiedAt = NULL, UpdatedAt = SYSDATETIME()
OUTPUT inserted.FreeUsed, inserted.PaidBalance INTO @after
WHERE SchoolID = @SchoolID;
INSERT INTO dbo.AI_Credit_Ledger (SchoolID, EntryType, FreeDelta, PaidDelta, FreeUsedAfter, PaidBalanceAfter, PurchaseID, RegistrationID, Note)
SELECT @SchoolID, N'Purchase', 0, @Credits, FreeUsed, PaidBalance, @PurchaseID, @RegID, @Note FROM @after;
""", con, tx))
            {
                credit.Parameters.AddWithValue("@SchoolID", schoolId);
                credit.Parameters.AddWithValue("@Credits", credits);
                credit.Parameters.AddWithValue("@PurchaseID", purchaseId);
                credit.Parameters.AddWithValue("@RegID", AiDb.Db(regId));
                credit.Parameters.AddWithValue("@Note", Trim(orderId, 300));
                await credit.ExecuteNonQueryAsync(ct);
            }

            // platform invoice (category 'AI', seeded by AI_Agent_Seed.sql) + receipt + payment record + gateway log
            var invoiceId = 0;
            object? categoryId;
            await using (var cat = new SqlCommand("SELECT TOP 1 InvoiceCategoryID FROM dbo.AAP_Invoice_Category WHERE InvoiceCategory = N'AI'", con, tx))
                categoryId = await cat.ExecuteScalarAsync(ct);
            var now = DateTime.Now;
            if (categoryId is not null and not DBNull)
            {
                await using (var inv = new SqlCommand("""
INSERT INTO dbo.AAP_Invoice (RegistrationID, InvoiceCategoryID, SchoolID, IssuDate, EndDate, Invoice_For, TotalAmount, MonthName, Invoice_SN, Unit, UnitPrice, PaidAmount)
VALUES (@RegID, @Cat, @SchoolID, @Now, @Now, @For, @Total, @Month, dbo.Invoice_SerialNumber(@SchoolID), @Unit, @UnitPrice, @Total);
SELECT CAST(SCOPE_IDENTITY() AS INT);
""", con, tx))
                {
                    inv.Parameters.AddWithValue("@RegID", AiDb.Db(regId));
                    inv.Parameters.AddWithValue("@Cat", Convert.ToInt32(categoryId));
                    inv.Parameters.AddWithValue("@SchoolID", schoolId);
                    inv.Parameters.AddWithValue("@Now", now);
                    inv.Parameters.AddWithValue("@For", Trim(packId > 0 && packName.Length > 0
                        ? $"AI Credit Pack: {packName} ({credits} credits) ({now:d MMM yyyy})"
                        : $"AI Credits: {credits} credits ({now:d MMM yyyy})", 250));
                    inv.Parameters.AddWithValue("@Total", price);
                    inv.Parameters.AddWithValue("@Month", now.ToString("MMM yyyy", CultureInfo.InvariantCulture));
                    inv.Parameters.AddWithValue("@Unit", credits);
                    inv.Parameters.AddWithValue("@UnitPrice", credits > 0 ? Math.Round(price / credits, 4) : price);
                    invoiceId = Convert.ToInt32(await inv.ExecuteScalarAsync(ct));
                }
                await using var upd = new SqlCommand("UPDATE dbo.AAP_Invoice SET NumberOfPayment = 1, LastPaidDate = GETDATE() WHERE InvoiceID = @ID", con, tx);
                upd.Parameters.AddWithValue("@ID", invoiceId);
                await upd.ExecuteNonQueryAsync(ct);
            }

            var payer = "";
            if (regId is > 0)
            {
                await using var who = new SqlCommand("SELECT TOP 1 UserName FROM dbo.Registration WHERE RegistrationID = @ID", con, tx);
                who.Parameters.AddWithValue("@ID", regId.Value);
                payer = (await who.ExecuteScalarAsync(ct))?.ToString() ?? "";
            }

            int receiptId;
            await using (var rcp = new SqlCommand("""
INSERT INTO dbo.AAP_Invoice_Receipt (SchoolID, RegistrationID, InvoiceReceipt_SN, TotalAmount, PaidDate, PaymentBy, Collected_By, Payment_Method, PaidByUser)
VALUES (@SchoolID, @RegID, dbo.F_InvoiceReceipt_SN(), @Amt, GETDATE(), @PayBy, N'Sikkhaloy Hybrid (ShurjoPay)', @Method, @PayBy);
SELECT CAST(SCOPE_IDENTITY() AS INT);
""", con, tx))
            {
                rcp.Parameters.AddWithValue("@SchoolID", schoolId);
                rcp.Parameters.AddWithValue("@RegID", AiDb.Db(regId));
                rcp.Parameters.AddWithValue("@Amt", price);
                rcp.Parameters.AddWithValue("@PayBy", payer);
                rcp.Parameters.AddWithValue("@Method", string.IsNullOrWhiteSpace(proof.Method) ? "ShurjoPay" : proof.Method);
                receiptId = Convert.ToInt32(await rcp.ExecuteScalarAsync(ct));
            }

            if (invoiceId > 0 && receiptId > 0)
            {
                await using var pr = new SqlCommand("""
INSERT INTO dbo.AAP_Invoice_Payment_Record (InvoiceID, InvoiceReceiptID, RegistrationID, SchoolID, Amount, PaidDate)
VALUES (@InvoiceID, @ReceiptID, @RegID, @SchoolID, @Amount, GETDATE())
""", con, tx);
                pr.Parameters.AddWithValue("@InvoiceID", invoiceId);
                pr.Parameters.AddWithValue("@ReceiptID", receiptId);
                pr.Parameters.AddWithValue("@RegID", AiDb.Db(regId));
                pr.Parameters.AddWithValue("@SchoolID", schoolId);
                pr.Parameters.AddWithValue("@Amount", price);
                await pr.ExecuteNonQueryAsync(ct);
            }

            var info = string.Format(CultureInfo.InvariantCulture,
                "ReceiptID:{0} | Invoice: {1:F2} | CustomerPaid: {2:F2} | AI credits: {3} | Purchase: {4}", receiptId, price, paid, credits, purchaseId);
            await using (var log = new SqlCommand("""
INSERT INTO dbo.AAP_Invoice_OnlinePayment (SchoolID, SP_OrderID, SP_TrxID, SP_Method, Amount, SP_Code, SP_Message, PaymentDate, CreatedDate)
VALUES (@SchoolID, @OID, @Trx, @Method, @Amt, @Code, @Msg, @Now, GETDATE())
""", con, tx))
            {
                log.Parameters.AddWithValue("@SchoolID", schoolId);
                log.Parameters.AddWithValue("@OID", proof.SpOrderId);
                log.Parameters.AddWithValue("@Trx", string.IsNullOrWhiteSpace(proof.TrxId) ? orderId : proof.TrxId);
                log.Parameters.AddWithValue("@Method", string.IsNullOrWhiteSpace(proof.Method) ? "ShurjoPay" : proof.Method);
                log.Parameters.AddWithValue("@Amt", paid);
                log.Parameters.AddWithValue("@Code", proof.SpCode ?? "");
                log.Parameters.AddWithValue("@Msg", Trim(info, 500));
                log.Parameters.AddWithValue("@Now", now);
                await log.ExecuteNonQueryAsync(ct);
            }

            await using (var done = new SqlCommand("""
UPDATE dbo.AI_Pack_Purchase
SET Status = N'Paid', PaidAt = SYSDATETIME(), InvoiceID = @InvoiceID,
    SP_OrderID = CASE WHEN SP_OrderID IS NULL AND NOT EXISTS (SELECT 1 FROM dbo.AI_Pack_Purchase WHERE SP_OrderID = @OID) THEN @OID ELSE SP_OrderID END
WHERE PurchaseID = @ID
""", con, tx))
            {
                done.Parameters.AddWithValue("@ID", purchaseId);
                done.Parameters.AddWithValue("@InvoiceID", invoiceId > 0 ? invoiceId : DBNull.Value);
                done.Parameters.AddWithValue("@OID", Trim(proof.SpOrderId, 64));
                await done.ExecuteNonQueryAsync(ct);
            }

            await AddNotificationAsync(con, tx, schoolId, "Purchase", $"AI ক্রেডিট কেনা সফল: {credits} ক্রেডিট যোগ হয়েছে।", ct);
            await tx.CommitAsync(ct);
            return true;
        }
        catch (SqlException ex) when (AiDb.IsDuplicateKey(ex))
        {
            await tx.RollbackAsync(ct);
            return true; // ledger UNIQUE (PurchaseID, EntryType): already credited by a parallel callback
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    /// <summary>AI_PACK|PurchaseID|PackID|RegistrationID|SchoolID, or order id AIPK_{SchoolID}_{PurchaseID}_{time}.</summary>
    internal static (int PurchaseId, int SchoolId, int RegistrationId) ParseNote(string? note, string? orderId)
    {
        if (!string.IsNullOrWhiteSpace(note) && note.StartsWith(NotePrefix, StringComparison.OrdinalIgnoreCase))
        {
            var p = note.Split('|');
            int.TryParse(p.ElementAtOrDefault(1), out var purchase);
            int.TryParse(p.ElementAtOrDefault(3), out var reg);
            int.TryParse(p.ElementAtOrDefault(4), out var school);
            if (purchase > 0)
                return (purchase, school, reg);
        }
        if (!string.IsNullOrWhiteSpace(orderId) && orderId.StartsWith(OrderPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var p = orderId[OrderPrefix.Length..].Split('_');
            int.TryParse(p.ElementAtOrDefault(0), out var school);
            int.TryParse(p.ElementAtOrDefault(1), out var purchase);
            return (purchase, school, 0);
        }
        return (0, 0, 0);
    }
}