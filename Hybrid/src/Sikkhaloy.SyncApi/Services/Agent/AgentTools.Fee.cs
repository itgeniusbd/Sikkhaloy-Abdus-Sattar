using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Sikkhaloy.Shared.Accounts;
using Sikkhaloy.Shared.Agent;
using Sikkhaloy.Shared.Auth;
using Sikkhaloy.SyncApi.Services.Agent.Llm;

namespace Sikkhaloy.SyncApi.Services.Agent;

/// <summary>
/// Validated fee-collection payload (server-resolved pay orders of one student). Execution re-reads the student's
/// dues and refuses to run if any due changed since the card was drafted, so a second confirm / stale card can never
/// collect twice. No phone numbers.
/// </summary>
public sealed class FeePayload
{
    public string StudentCode { get; set; } = "";
    public int StudentID { get; set; }
    public int StudentClassID { get; set; }
    public int AccountID { get; set; }
    public string AccountName { get; set; } = "";
    public bool SendSms { get; set; }
    /// <summary>True only when the user said whether to send the SMS (send_sms given); visual mode then sets the page's SMS option.</summary>
    public bool SmsExplicit { get; set; }
    /// <summary>The user asked for a receipt print (visual mode opens the receipt page's own print after saving).</summary>
    public bool PrintReceipt { get; set; }
    public decimal TotalPay { get; set; }
    public decimal TotalDiscount { get; set; }
    public List<FeePayloadRow> Rows { get; set; } = [];
}

public sealed class FeePayloadRow
{
    public int PayOrderID { get; set; }
    /// <summary>Due at draft time (must still match at confirm time).</summary>
    public decimal ExpectedDue { get; set; }
    /// <summary>Concession already on the pay order at draft time.</summary>
    public decimal OldDiscount { get; set; }
    /// <summary>Extra concession given now (added to <see cref="OldDiscount"/>).</summary>
    public decimal Discount { get; set; }
    public decimal Pay { get; set; }
}

/// <summary>
/// Fee / payment collection through the agent. Same data and save path as the Payment Collection page
/// (/accounts/collect): <see cref="AccountsService.GetStudentBundleAsync"/> for dues,
/// <see cref="AccountsService.SaveConcessionAsync"/> for a discount and <see cref="AccountsService.CollectAsync"/>
/// for the receipt (receipt SN sequence, Income_PaymentRecord, payment SMS). Office users only.
/// </summary>
public sealed partial class AgentTools
{
    private const int MaxFeeRows = 40;
    private const decimal MaxFeeAmount = 10_000_000m;

    private static LlmToolDef FeeDefinition(string name) => name switch
    {
        AgentToolNames.FeeDues => Def(name,
            "একজন শিক্ষার্থীর (ID দিয়ে) বকেয়া ফি-র তালিকা: payorder_id, ফি-র নাম, কিসের/কোন মাসের জন্য, বকেয়া, শেষ তারিখ; সাথে প্রতিষ্ঠানের হিসাবগুলো (Cash/Bank ইত্যাদি) ও পেমেন্ট SMS সেটিং। ফোন নম্বর দেয় না।",
            Obj(("student_id", Str("শিক্ষার্থীর ID, যেমন 12 বা 2024012"))),
            "student_id"),
        AgentToolNames.DraftFeeCollect => Def(name,
            "ফি/বেতন আদায়ের (টাকা জমা) প্রিভিউ ও নিশ্চিতকরণ কার্ড তৈরি করে: কোন বকেয়া, ছাড়, কত টাকা, কোন হিসাবে, SMS যাবে কি না। আংশিক পেমেন্ট চলে (পুরনো বকেয়া আগে)। নিশ্চিত না করা পর্যন্ত কিছু সংরক্ষণ হয় না; নিশ্চিত করলে রসিদ নম্বর ও রসিদের লিংক আসে।",
            Obj(("student_id", Str("শিক্ষার্থীর ID")),
                ("payorder_ids", IntArr("fee_dues থেকে যে বকেয়াগুলো নেবেন (ঐচ্ছিক)")),
                ("fee_hint", Str("কোন ফি/মাস, যেমন \"December\", \"ডিসেম্বর\", \"Tuition\", \"Exam\" (ঐচ্ছিক; payorder_ids না দিলে এটি দিয়ে মেলানো হবে; কিছুই না দিলে সব বকেয়া)")),
                ("amount", Num("মোট কত টাকা নেওয়া হচ্ছে (ঐচ্ছিক; না দিলে বাছাই করা বকেয়ার পুরোটা, ছাড় বাদে)")),
                ("discount", Num("মোট ছাড় টাকা (ঐচ্ছিক)")),
                ("account", Str("কোন হিসাবে জমা হবে, যেমন Cash, Bank, bKash (ঐচ্ছিক; না দিলে ডিফল্ট হিসাব)")),
                ("send_sms", Bool("অভিভাবককে পেমেন্ট SMS যাবে কি না (ঐচ্ছিক; ব্যবহারকারী নিজে না বললে দেবেন না, তখন প্রতিষ্ঠানের পেমেন্ট SMS সেটিং অনুযায়ী)")),
                ("print_receipt", Bool("ব্যবহারকারী রসিদ প্রিন্ট করতে বললে true (ঐচ্ছিক; পেজে দেখিয়ে করার সময় জমার পর পেজের প্রিন্ট খোলে)"))),
            "student_id"),
        _ => RoutineDefinition(name)
    };

    private static JsonObject Num(string d) => new() { ["type"] = "number", ["description"] = d };
    private static JsonObject Bool(string d) => new() { ["type"] = "boolean", ["description"] = d };

    // ------------------------------------------------------------------ helpers

    private static string StudentCodeArg(JsonObject args) =>
        Clean(BanglaText.NormalizeDigits(GetString(args, "student_id"))).Trim().TrimStart('#');

    /// <summary>Due rows in the same groups the collect page shows (current year, other years, inventory), oldest first.</summary>
    private static List<DueRowDto> AllDues(FeeStudentBundleDto bundle) =>
        bundle.CurrentDues.Concat(bundle.OtherDues).Concat(bundle.InventoryDues)
            .Where(x => x.Due > 0)
            .OrderBy(x => x.EndDate).ThenBy(x => x.PayOrderID)
            .ToList();

    private static string FeeLabel(DueRowDto r)
    {
        var label = string.IsNullOrWhiteSpace(r.PayFor) ? r.Role : $"{r.Role} - {r.PayFor}";
        return r.CurrentYear || string.IsNullOrWhiteSpace(r.YearName) ? label : $"{label} ({r.YearName})";
    }

    internal static decimal? GetDecimal(JsonObject o, string name)
    {
        if (o[name] is not JsonValue v)
            return null;
        if (v.TryGetValue<decimal>(out var d))
            return d;
        if (v.TryGetValue<double>(out var dbl) && !double.IsNaN(dbl) && !double.IsInfinity(dbl))
            return (decimal)dbl;
        if (v.TryGetValue<long>(out var l))
            return l;
        if (v.TryGetValue<string>(out var s))
        {
            var t = BanglaText.NormalizeDigits(s).Replace(",", "").Replace("৳", "").Trim();
            var m = Regex.Match(t, @"-?\d+(\.\d+)?");
            if (m.Success && decimal.TryParse(m.Value, NumberStyles.Number, CultureInfo.InvariantCulture, out var p))
                return p;
        }
        return null;
    }

    internal static bool? GetBool(JsonObject o, string name)
    {
        if (o[name] is not JsonValue v)
            return null;
        if (v.TryGetValue<bool>(out var b))
            return b;
        if (v.TryGetValue<string>(out var s))
        {
            var t = s.Trim().ToLowerInvariant();
            if (t is "true" or "yes" or "on" or "1" or "হ্যাঁ" or "চালু")
                return true;
            if (t is "false" or "no" or "off" or "0" or "না" or "বন্ধ")
                return false;
        }
        return null;
    }

    private static readonly (string En, string Abbr, string[] Bn)[] Months =
    [
        ("january", "jan", ["জানুয়ারি", "জানুয়ারী", "জানুয়ারি", "জানুয়ারী"]),
        ("february", "feb", ["ফেব্রুয়ারি", "ফেব্রুয়ারী", "ফেব্রুয়ারি", "ফেব্রুয়ারী"]),
        ("march", "mar", ["মার্চ"]),
        ("april", "apr", ["এপ্রিল"]),
        ("may", "may", ["মে"]),
        ("june", "jun", ["জুন"]),
        ("july", "jul", ["জুলাই"]),
        ("august", "aug", ["আগস্ট", "আগষ্ট"]),
        ("september", "sep", ["সেপ্টেম্বর"]),
        ("october", "oct", ["অক্টোবর"]),
        ("november", "nov", ["নভেম্বর"]),
        ("december", "dec", ["ডিসেম্বর"])
    ];

    private static readonly HashSet<string> FeeStopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "fee", "fees", "ফি", "er", "এর", "ের", "মাস", "মাসের", "month", "months", "mash", "maser", "taka", "টাকা", "and", "ও", "আর", "of", "the"
    };

    /// <summary>Rows whose fee name / pay-for / year matches every meaningful word of the hint (months in Bengali or English).</summary>
    private static List<DueRowDto> MatchFeeHint(List<DueRowDto> rows, string hint)
    {
        var words = Regex.Split(BanglaText.NormalizeDigits(hint).ToLowerInvariant(), @"[\s,;/+\-]+")
            .Select(w => w.Trim('.', '(', ')', '"', '\''))
            .Where(w => w.Length > 0 && !FeeStopWords.Contains(w))
            .Distinct()
            .ToList();
        HashSet<int>? result = null;
        foreach (var word in words)
        {
            var patterns = new List<Regex>();
            var month = Months.FirstOrDefault(m => m.En == word || m.Abbr == word || m.Bn.Contains(word)
                                                   || (word.Length >= 3 && m.En.StartsWith(word, StringComparison.Ordinal)));
            if (month.En is not null)
            {
                patterns.Add(new Regex($@"\b({month.En}|{month.Abbr})\b", RegexOptions.IgnoreCase));
                foreach (var bn in month.Bn)
                    patterns.Add(new Regex(Regex.Escape(bn)));
            }
            else
            {
                patterns.Add(new Regex(Regex.Escape(word), RegexOptions.IgnoreCase));
            }
            var hits = rows.Where(r => patterns.Any(p => p.IsMatch(r.Role ?? "") || p.IsMatch(r.PayFor ?? "") || p.IsMatch(r.YearName ?? "")))
                .Select(r => r.PayOrderID).ToHashSet();
            if (hits.Count == 0)
                continue; // soft word (e.g. "বেতন") that names no row: ignore it
            result = result is null ? hits : result.Intersect(hits).ToHashSet();
        }
        return result is null ? [] : rows.Where(r => result.Contains(r.PayOrderID)).ToList();
    }

    private static readonly (string Word, string[] Targets)[] AccountSynonyms =
    [
        ("ক্যাশ", ["cash"]), ("নগদ", ["nagad", "cash"]), ("হাতে", ["cash"]), ("cash", ["cash", "ক্যাশ", "নগদ"]),
        ("ব্যাংক", ["bank"]), ("ব্যাঙ্ক", ["bank"]), ("bank", ["bank", "ব্যাংক"]),
        ("বিকাশ", ["bkash", "b-kash"]), ("bkash", ["bkash", "b-kash", "বিকাশ"]),
        ("রকেট", ["rocket"]), ("nagad", ["nagad", "নগদ"])
    ];

    private static (CashAccountDto? Account, string? Error) PickAccount(IReadOnlyList<CashAccountDto> accounts, string wanted)
    {
        if (accounts.Count == 0)
            return (null, "এই প্রতিষ্ঠানে কোনো হিসাব (Account) নেই। আগে Accounts থেকে একটি Cash হিসাব তৈরি করুন।");
        var w = wanted.Trim().ToLowerInvariant();
        if (w.Length == 0)
            return (accounts.FirstOrDefault(a => a.IsDefault) ?? accounts[0], null);
        var exact = accounts.Where(a => string.Equals(a.AccountName.Trim(), wanted.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
        if (exact.Count == 1)
            return (exact[0], null);
        var targets = new List<string> { w };
        foreach (var (word, t) in AccountSynonyms)
        {
            if (w.Contains(word, StringComparison.OrdinalIgnoreCase))
                targets.AddRange(t);
        }
        foreach (var target in targets.Distinct())
        {
            var hits = accounts.Where(a => a.AccountName.Contains(target, StringComparison.OrdinalIgnoreCase)).ToList();
            if (hits.Count == 1)
                return (hits[0], null);
            if (hits.Count > 1)
                return (hits.FirstOrDefault(a => a.IsDefault) ?? hits[0], null);
        }
        return (null, $"\"{wanted}\" নামে কোনো হিসাব পাওয়া যায়নি। হিসাবগুলো: {string.Join(", ", accounts.Select(a => a.AccountName))}।");
    }

    // ------------------------------------------------------------------ fee_dues (read)

    private async Task<string> FeeDuesAsync(SessionSnapshot s, JsonObject args, CancellationToken ct)
    {
        var code = StudentCodeArg(args);
        if (code.Length == 0)
            return Error("শিক্ষার্থীর ID দরকার।");
        var bundle = await _accounts.GetStudentBundleAsync(s, code, ct);
        if (bundle.Student is not { } st)
            return Error($"ID {code} এ কোনো শিক্ষার্থী পাওয়া যায়নি।");
        var dues = AllDues(bundle);
        var accounts = await _accounts.ListCashAccountsAsync(s, ct);
        var sms = await _paymentSms.GetSettingAsync(s, ct);
        return JsonSerializer.Serialize(new
        {
            student = new
            {
                id = st.ID,
                name = st.Name,
                @class = st.ClassName,
                section = st.Section,
                roll = st.RollNo,
                year = st.EducationYear,
                status = st.Status
            },
            total_due = dues.Sum(x => x.Due),
            due_rows = dues.Count,
            // per head (খাত): months of the same fee together, for a short spoken answer
            by_head = dues.GroupBy(r => r.Role).Select(g => new
            {
                fee = g.Key,
                due = g.Sum(x => x.Due),
                count = g.Count(),
                months = g.Select(x => x.PayFor).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().Take(24)
            }),
            // the monthly fee as charged on the latest monthly pay order (heuristic: the head with the most rows (2+), else none)
            monthly_fee = dues.GroupBy(r => r.Role).Where(g => g.Count() >= 2).OrderByDescending(g => g.Count()).Select(g => (decimal?)g.OrderByDescending(x => x.EndDate).First().Amount).FirstOrDefault(),
            dues = dues.Take(60).Select(r => new
            {
                payorder_id = r.PayOrderID,
                fee = r.Role,
                pay_for = r.PayFor,
                year = r.YearName,
                amount = r.Amount,
                late_fee = r.LateFee,
                discount = r.Discount + r.LateFeeDiscount,
                paid = r.PaidAmount,
                due = r.Due,
                end_date = r.EndDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                overdue = r.Overdue
            }),
            accounts = accounts.Select(a => new { id = a.AccountID, name = a.AccountName, is_default = a.IsDefault }),
            payment_sms_on = sms.Active
        }, AgentStore.Json);
    }

    // ------------------------------------------------------------------ draft_fee_collect

    private async Task<DraftOutcome> DraftFeeCollectAsync(SessionSnapshot s, JsonObject args, CancellationToken ct)
    {
        var code = StudentCodeArg(args);
        if (code.Length == 0)
            return Fail("কোন শিক্ষার্থীর টাকা জমা হবে, তার ID বলুন।");
        var bundle = await _accounts.GetStudentBundleAsync(s, code, ct);
        if (bundle.Student is not { } st)
            return Fail($"ID {code} এ কোনো শিক্ষার্থী পাওয়া যায়নি।");
        var all = AllDues(bundle);
        if (all.Count == 0)
            return Fail($"{st.Name} (ID {st.ID}) এর কোনো বকেয়া নেই।");

        // 1) which dues
        List<DueRowDto> picked;
        var ids = GetInts(args, "payorder_ids").Where(x => x > 0).Distinct().ToList();
        var hint = Clean(GetString(args, "fee_hint"));
        if (ids.Count > 0)
        {
            picked = all.Where(r => ids.Contains(r.PayOrderID)).ToList();
            if (picked.Count != ids.Count)
                return Fail("কিছু payorder_id এই শিক্ষার্থীর বকেয়ায় নেই (হয়তো আগেই জমা হয়েছে)। fee_dues থেকে আবার দেখে নিন।");
        }
        else if (hint.Length > 0)
        {
            picked = MatchFeeHint(all, hint);
            if (picked.Count == 0)
                return Fail($"\"{hint}\" এর সাথে মেলে এমন বকেয়া পাওয়া যায়নি। বকেয়াগুলো: " +
                            string.Join("; ", all.Take(12).Select(r => $"{FeeLabel(r)} = {Money(r.Due)}")) + "।");
        }
        else
        {
            picked = all;
        }
        if (picked.Count > MaxFeeRows)
            return Fail($"একবারে সর্বোচ্চ {MaxFeeRows}টি বকেয়া নেওয়া যায়; এখানে {picked.Count}টি। মাস/ফি উল্লেখ করে ভাগ করে নিন।");

        // 2) discount (oldest first, never more than the page allows)
        var discount = Math.Round(GetDecimal(args, "discount") ?? 0, 2);
        var amountArg = GetDecimal(args, "amount");
        if (discount < 0 || amountArg is < 0)
            return Fail("টাকা বা ছাড় ঋণাত্মক হতে পারে না।");
        if (discount > MaxFeeAmount || amountArg > MaxFeeAmount)
            return Fail("টাকার পরিমাণ অস্বাভাবিক বড়।");
        var rowDisc = new Dictionary<int, decimal>();
        var left = discount;
        foreach (var r in picked)
        {
            var cap = Math.Max(0, Math.Min(r.Due, Math.Min(r.Amount - r.Discount, r.Amount + r.StoredLateFee - r.Discount - r.LateFeeDiscount - r.PaidAmount)));
            var d = Math.Min(cap, left);
            rowDisc[r.PayOrderID] = d;
            left -= d;
        }
        if (left > 0)
            return Fail($"ছাড় বেশি হয়ে গেছে: বাছাই করা ফি-তে সর্বোচ্চ {Money(discount - left)} টাকা ছাড় দেওয়া যায়।");

        // 3) amount (partial payment allowed, oldest first)
        var totalDue = picked.Sum(r => r.Due);
        var totalNet = totalDue - discount;
        var amount = Math.Round(amountArg ?? totalNet, 2);
        if (amount > totalNet)
            return Fail($"বাছাই করা বকেয়া {(discount > 0 ? "(ছাড়ের পরে) " : "")}{Money(totalNet)} টাকা; {Money(amount)} টাকা নেওয়া যাবে না। " +
                        "বেশি নিতে চাইলে আরও ফি/মাস যোগ করুন (fee_dues দেখুন)।");
        if (amount <= 0 && discount <= 0)
            return Fail("কত টাকা জমা হবে বলুন।");
        var rows = new List<(DueRowDto Row, decimal Disc, decimal Pay)>();
        var payLeft = amount;
        foreach (var r in picked)
        {
            var net = r.Due - rowDisc[r.PayOrderID];
            var pay = Math.Min(net, payLeft);
            payLeft -= pay;
            if (pay > 0 || rowDisc[r.PayOrderID] > 0)
                rows.Add((r, rowDisc[r.PayOrderID], pay));
        }

        // 4) account + SMS
        var accounts = await _accounts.ListCashAccountsAsync(s, ct);
        var (account, accountError) = PickAccount(accounts, Clean(GetString(args, "account")));
        if (account is null)
            return Fail(accountError ?? "হিসাব পাওয়া যায়নি।");
        var smsSetting = await _paymentSms.GetSettingAsync(s, ct);
        var smsArg = GetBool(args, "send_sms");
        var sendSms = (smsArg ?? smsSetting.Active) && amount > 0;
        var printReceipt = GetBool(args, "print_receipt") == true && amount > 0;

        var payload = new FeePayload
        {
            StudentCode = st.ID,
            StudentID = st.StudentID,
            StudentClassID = st.StudentClassID,
            AccountID = account.AccountID,
            AccountName = account.AccountName,
            SendSms = sendSms,
            SmsExplicit = smsArg is not null,
            PrintReceipt = printReceipt,
            TotalPay = amount,
            TotalDiscount = discount,
            Rows = rows.Select(x => new FeePayloadRow
            {
                PayOrderID = x.Row.PayOrderID,
                ExpectedDue = x.Row.Due,
                OldDiscount = x.Row.Discount,
                Discount = x.Disc,
                Pay = x.Pay
            }).ToList()
        };

        var remaining = rows.Sum(x => x.Row.Due - x.Disc - x.Pay);
        var preview = new AgentFeePreview
        {
            StudentCode = st.ID,
            StudentName = st.Name,
            ClassName = string.Join(" ", new[] { st.ClassName, st.Section }.Where(x => !string.IsNullOrWhiteSpace(x))),
            RollNo = st.RollNo ?? "",
            TotalDue = rows.Sum(x => x.Row.Due),
            TotalDiscount = discount,
            TotalPay = amount,
            Remaining = remaining,
            StudentTotalDue = all.Sum(x => x.Due),
            AccountName = account.AccountName,
            SendSms = sendSms,
            SmsSetting = smsSetting.Active,
            PrintReceipt = printReceipt,
            Rows = rows.Select(x => new AgentFeeRow
            {
                Fee = x.Row.Role,
                PayFor = x.Row.PayFor,
                YearName = x.Row.CurrentYear ? "" : x.Row.YearName ?? "",
                EndDate = x.Row.EndDate,
                Overdue = x.Row.Overdue,
                Due = x.Row.Due,
                Discount = x.Disc,
                Pay = x.Pay,
                Remaining = x.Row.Due - x.Disc - x.Pay
            }).ToList()
        };

        var card = new AgentConfirmCard
        {
            ToolName = AgentToolNames.DraftFeeCollect,
            Kind = AgentToolNames.KindOf(AgentToolNames.DraftFeeCollect),
            Title = $"{st.Name} (ID {st.ID})",
            Fee = preview
        };
        if (!string.IsNullOrWhiteSpace(st.Status) && !string.Equals(st.Status, "Active", StringComparison.OrdinalIgnoreCase))
            card.Warnings.Add($"শিক্ষার্থীর অবস্থা: {st.Status}।");
        if (remaining > 0)
            card.Warnings.Add($"আংশিক পেমেন্ট: এই ফি-গুলোতে আরও {Money(remaining)} টাকা বকেয়া থাকবে।");
        if (rows.Any(x => x.Row.Overdue && x.Row.LateFee > 0))
            card.Warnings.Add("মেয়াদ পেরোনো ফি-তে বিলম্ব ফি (late fee) যোগ আছে।");
        if (discount > 0)
            card.Warnings.Add("ছাড় আগে সংরক্ষণ হবে, তারপর টাকা জমা হবে (Payment Collection পেজের মতো)।");
        if (amount <= 0)
            card.Warnings.Add("শুধু ছাড় সংরক্ষণ হবে; কোনো টাকা জমা বা রসিদ হবে না।");
        if (sendSms && smsSetting.Balance <= 0)
            card.Warnings.Add("SMS ব্যালেন্স নেই; টাকা জমা হবে কিন্তু SMS যাবে না।");
        if (amount > 0 && sendSms != smsSetting.Active)
            card.Warnings.Add(sendSms
                ? "প্রতিষ্ঠানের পেমেন্ট SMS সেটিং বন্ধ, তবে এই রসিদের SMS যাবে (সেটিং বদলাবে না)।"
                : "প্রতিষ্ঠানের পেমেন্ট SMS সেটিং চালু, তবে এই রসিদের SMS যাবে না (সেটিং বদলাবে না)।");

        var sb = new StringBuilder();
        sb.Append($"ID {st.ID} {st.Name}: ");
        sb.Append(string.Join("; ", rows.Select(x => $"{FeeLabel(x.Row)} বকেয়া {Money(x.Row.Due)}" +
                                                       (x.Disc > 0 ? $", ছাড় {Money(x.Disc)}" : "") + $", জমা {Money(x.Pay)}")));
        sb.Append($"। মোট জমা {Money(amount)}, হিসাব {account.AccountName}, SMS {(sendSms ? "যাবে" : "যাবে না")}।");
        card.Summary = sb.ToString();

        return new DraftOutcome
        {
            Ok = true,
            PayloadJson = JsonSerializer.Serialize(payload, AgentStore.Json),
            ArgsJson = JsonSerializer.Serialize(new
            {
                student_id = st.ID,
                payorder_ids = rows.Select(x => x.Row.PayOrderID).ToList(),
                amount,
                discount,
                account = account.AccountName,
                send_sms = smsArg,
                print_receipt = printReceipt ? true : (bool?)null
            }, AgentStore.Json),
            Card = card
        };
    }

    // ------------------------------------------------------------------ execute (after confirm)

    private async Task<ExecOutcome> ExecuteFeeCollectAsync(SessionSnapshot s, string payloadJson, CancellationToken ct)
    {
        var p = JsonSerializer.Deserialize<FeePayload>(payloadJson, AgentStore.Json) ?? new FeePayload();
        if (p.StudentID <= 0 || p.Rows.Count == 0)
            return new ExecOutcome { Error = "খসড়াটি অসম্পূর্ণ।" };

        // re-read the dues: refuse if anything changed since the card (stale card / double confirm / paid elsewhere)
        var bundle = await _accounts.GetStudentBundleAsync(s, p.StudentCode, ct);
        if (bundle.Student is not { } st || st.StudentID != p.StudentID)
            return new ExecOutcome { Error = "শিক্ষার্থী পাওয়া যায়নি।" };
        var current = AllDues(bundle).ToDictionary(x => x.PayOrderID);
        foreach (var row in p.Rows)
        {
            if (!current.TryGetValue(row.PayOrderID, out var cur) || cur.Due != row.ExpectedDue || cur.Discount != row.OldDiscount)
                return new ExecOutcome { Error = "কার্ড তৈরির পর বকেয়া বদলে গেছে (হয়তো টাকা আগেই জমা হয়েছে)। কিছুই সংরক্ষণ হয়নি; নতুন করে বলুন।" };
            if (row.Discount < 0 || row.Pay < 0 || row.Discount + row.Pay > cur.Due)
                return new ExecOutcome { Error = "টাকার হিসাব মেলেনি। কিছুই সংরক্ষণ হয়নি।" };
        }
        var accounts = await _accounts.ListCashAccountsAsync(s, ct);
        if (accounts.All(a => a.AccountID != p.AccountID))
            return new ExecOutcome { Error = "হিসাবটি (Account) আর পাওয়া যাচ্ছে না।" };

        // 1) concession first (same as the page), remembering how to undo it if the payment fails
        var discounted = p.Rows.Where(r => r.Discount > 0).ToList();
        List<ConcessionItem> undo = [];
        if (discounted.Count > 0)
        {
            var items = discounted.Select(r =>
            {
                var cur = current[r.PayOrderID];
                return new ConcessionItem
                {
                    PayOrderID = r.PayOrderID,
                    Discount = cur.Discount + r.Discount,
                    LateFee = cur.Overdue ? cur.LateFee : cur.StoredLateFee,
                    LateFeeDiscount = cur.LateFeeDiscount,
                    SetLateFee = true
                };
            }).ToList();
            undo = discounted.Select(r =>
            {
                var cur = current[r.PayOrderID];
                return new ConcessionItem
                {
                    PayOrderID = r.PayOrderID,
                    Discount = cur.Discount,
                    LateFee = cur.Overdue ? cur.LateFee : cur.StoredLateFee,
                    LateFeeDiscount = cur.LateFeeDiscount,
                    SetLateFee = true
                };
            }).ToList();
            var conc = await _accounts.SaveConcessionAsync(s, new SaveConcessionRequest { Items = items, Reason = "Concession (AI)" }, ct);
            if (!conc.Succeeded)
                return new ExecOutcome { Error = conc.Error == "acc.overConcession" ? "ছাড় বকেয়ার চেয়ে বেশি হয়ে যাচ্ছে। কিছুই সংরক্ষণ হয়নি।" : "ছাড় সংরক্ষণ করা যায়নি। কিছুই সংরক্ষণ হয়নি।" };
        }

        var payItems = p.Rows.Where(r => r.Pay > 0).Select(r => new CollectPaymentItem { PayOrderID = r.PayOrderID, PaidAmount = r.Pay }).ToList();
        if (payItems.Count == 0)
        {
            return new ExecOutcome
            {
                Ok = true,
                Message = $"{st.Name} (ID {st.ID}) এর {Money(p.TotalDiscount)} টাকা ছাড় সংরক্ষণ হয়েছে।",
                ResultJson = JsonSerializer.Serialize(new { discount = p.TotalDiscount, receipt_no = (string?)null }, AgentStore.Json)
            };
        }

        // 2) the payment itself through the collect page's service (receipt SN, payment records, SMS)
        AccountsResult res;
        try
        {
            res = await _accounts.CollectAsync(s, new CollectPaymentRequest
            {
                StudentID = st.StudentID,
                StudentClassID = st.StudentClassID,
                EducationYearID = s.EducationYearID,
                AccountID = p.AccountID,
                PaidDate = null,
                SendSms = p.SendSms,
                StudentCode = st.ID,
                Items = payItems
            }, ct);
        }
        catch
        {
            if (undo.Count > 0)
                await TryUndoConcessionAsync(s, undo, ct);
            throw;
        }
        if (!res.Succeeded || string.IsNullOrWhiteSpace(res.ReceiptNo))
        {
            var undone = undo.Count == 0 || await TryUndoConcessionAsync(s, undo, ct);
            var why = res.Error switch
            {
                "acc.overDue" => "টাকা বকেয়ার চেয়ে বেশি",
                "acc.needPay" => "হিসাব বাছাই হয়নি",
                "acc.needRows" => "কোনো ফি বাছাই হয়নি",
                _ => res.Error ?? "অজানা সমস্যা"
            };
            return new ExecOutcome
            {
                Error = $"টাকা জমা হয়নি ({why})।" + (undo.Count > 0 && !undone ? " ছাড়টি সংরক্ষণ হয়ে গেছে; Payment Collection পেজে দেখে নিন।" : "")
            };
        }

        var receiptNo = res.ReceiptNo!.Trim();
        var route = "/accounts/receipt/" + Uri.EscapeDataString(receiptNo);
        return new ExecOutcome
        {
            Ok = true,
            Message = $"{st.Name} (ID {st.ID}) এর {Money(p.TotalPay)} টাকা {p.AccountName} হিসাবে জমা হয়েছে। রসিদ নং {receiptNo}।" +
                      (p.TotalDiscount > 0 ? $" ছাড় {Money(p.TotalDiscount)} টাকা।" : "") +
                      (p.SendSms ? " অভিভাবককে পেমেন্ট SMS পাঠানো হয়েছে (ব্যালেন্স থাকলে)।" : ""),
            ResultJson = JsonSerializer.Serialize(new { receipt_no = receiptNo, total = p.TotalPay, discount = p.TotalDiscount, sms = p.SendSms }, AgentStore.Json),
            Links = [new AgentLinkDto { Title = $"রসিদ #{receiptNo}", Route = route }]
        };
    }

    private async Task<bool> TryUndoConcessionAsync(SessionSnapshot s, List<ConcessionItem> undo, CancellationToken ct)
    {
        try
        {
            var r = await _accounts.SaveConcessionAsync(s, new SaveConcessionRequest { Items = undo, Reason = "Concession undo (AI payment failed)" }, CancellationToken.None);
            return r.Succeeded;
        }
        catch
        {
            return false;
        }
    }
}
