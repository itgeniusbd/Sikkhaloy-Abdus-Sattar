using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Sikkhaloy.Shared.Agent;
using Sikkhaloy.Shared.Auth;
using Sikkhaloy.SyncApi.Services.Agent.Llm;

namespace Sikkhaloy.SyncApi.Services.Agent;

/// <summary>
/// "Client action" tools: nothing runs on the server. open_page asks the app to open one of the user's pages (the app
/// resolves the name against its own page catalog, which holds only pages the user may open); page_steps asks the
/// app to set / choose / tick / press controls of the page that is open right now (ids come from the page context the
/// app sent with this turn). The app asks before pressing any save / send / pay button and never presses delete
/// without an explicit red confirm; the page's own handlers, permissions and save paths do the work.
/// </summary>
public sealed partial class AgentTools
{
    public const int MaxPageSteps = 15;
    private const int MaxPagePromptChars = 6000;

    private static readonly string[] UiOps = ["set", "choose", "check", "uncheck", "click", "print"];

    internal static LlmToolDef PageDefinition(string name) => name switch
    {
        AgentToolNames.OpenPage => Def(name,
            "অ্যাপের যেকোনো পেজ খোলে (শুধু যে পেজগুলো ব্যবহারকারী খুলতে পারেন)। নাম মিলিয়ে অ্যাপ নিজে পেজটি খোলে; একাধিক মিললে ব্যবহারকারীকে বাছাইয়ের বাটন দেখায়। "
            + "query তে পেজের নাম দাও (মেনুর ইংরেজি নাম জানলে সেটি, যেমন \"Income Expense Net\", \"Payment Collection\", \"Result Card\"); পেজ খোলার পর সেখানে কিছু করতে বললে then এ সেটি লেখো।",
            Obj(("query", Str("পেজের নাম / কাজের বর্ণনা, যেমন \"income expense net\", \"বকেয়া রিপোর্ট\"")),
                ("route", Str("জানা থাকলে পেজের route (যেমন find_page থেকে \"/accounts/reports/net\"); না জানলে দেবে না")),
                ("student_id", Str("শিক্ষার্থীর ID বললে (পেজ খুলে সেই ID খোঁজা হবে)")),
                ("receipt_no", Str("রসিদ নম্বর বললে (মানি রসিদ পেজ খুলবে)")),
                ("from", Str("রিপোর্টের শুরুর তারিখ yyyy-MM-dd (ঐচ্ছিক)")),
                ("to", Str("রিপোর্টের শেষ তারিখ yyyy-MM-dd (ঐচ্ছিক)")),
                ("then", Str("পেজ খোলার পর ব্যবহারকারী যা করতে বলেছেন, যেমন \"১ থেকে ৩০ সেপ্টেম্বর বাছাই করে দেখাও\" (ঐচ্ছিক)"))),
            "query"),
        AgentToolNames.PageSteps => Def(name,
            "বর্তমানে খোলা পেজে ধাপে ধাপে কাজ করে: ফিল্ডে লেখা/তারিখ (set), ড্রপডাউন বাছাই (choose), টিক (check/uncheck), বাটন চাপা (click), প্রিন্ট (print)। "
            + "শুধু 'বর্তমান পেজ' তালিকার control id ব্যবহার করবে। সংরক্ষণ/পাঠানো/পেমেন্ট বাটন শুধু ব্যবহারকারী স্পষ্ট বললে; অ্যাপ চাপার আগে জিজ্ঞেস করে। মুছে ফেলার বাটন নিজে থেকে কখনো নয়।",
            Obj(("steps", new JsonObject
            {
                ["type"] = "array",
                ["description"] = "ক্রমানুসারে ধাপ (সর্বোচ্চ ১৫)",
                ["items"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["op"] = Enum("set = লেখা/তারিখ/সংখ্যা, choose = ড্রপডাউনের অপশন, check/uncheck = টিক, click = বাটন, print = পেজের প্রিন্ট বাটন", UiOps),
                        ["control"] = Str("control id, যেমন c3 (print এর জন্য ঐচ্ছিক)"),
                        ["value"] = Str("set: লেখা বা তারিখ yyyy-MM-dd / মাস yyyy-MM; choose: অপশনের লেখা হুবহু")
                    },
                    ["required"] = new JsonArray("op")
                }
            })),
            "steps"),
        _ => throw new ArgumentOutOfRangeException(nameof(name))
    };

    /// <summary>
    /// Validates a client-action call. Returns the JSON the model sees, the action for the app (null = nothing to do)
    /// and, for page_steps that press a save / print button, the action category whose tier is charged when the user
    /// says "Yes" (AgentActionTiers.KeyForRoute; null = only the message credit).
    /// </summary>
    public async Task<(string Result, AgentClientAction? Action, string? ChargeKey)> ClientActionAsync(SessionSnapshot s, string name, string? argsJson, AgentPageContext? page, CancellationToken ct)
    {
        JsonObject args;
        try { args = JsonNode.Parse(string.IsNullOrWhiteSpace(argsJson) ? "{}" : argsJson) as JsonObject ?? new JsonObject(); }
        catch (JsonException) { args = new JsonObject(); }

        if (name == AgentToolNames.OpenPage)
        {
            var query = Clean(GetString(args, "query"));
            if (query.Length > 100) query = query[..100];
            var route = SafeRoute(GetString(args, "route"));
            if (route is not null && !await CanOpenAsync(s, route, ct))
                route = null; // the app resolves the name against the user's own pages instead
            var action = new AgentClientAction
            {
                Type = "open_page",
                Query = BanglaText.MaskPhones(query),
                Route = route,
                StudentId = SafeToken(GetString(args, "student_id"), 20),
                ReceiptNo = SafeToken(GetString(args, "receipt_no"), 30),
                From = SafeDate(GetString(args, "from")),
                To = SafeDate(GetString(args, "to"))
            };
            var then = Clean(GetString(args, "then"));
            if (then.Length > 300) then = then[..300];
            if (then.Length > 0)
                action.Steps.Add(new AgentUiStep { Op = "then", Value = BanglaText.MaskPhones(then) });
            if (action.Query.Length == 0 && action.Route is null && action.ReceiptNo is null)
                return (Error("কোন পেজ খুলতে হবে তা বোঝা যায়নি।"), null, null);
            return (JsonSerializer.Serialize(new
            {
                status = "opening",
                note = "অ্যাপ নিজে পেজটি খুঁজে খুলবে (একাধিক মিললে ব্যবহারকারী বেছে নেবেন, অনুমতি না থাকলে জানাবে)। উত্তরে সংক্ষেপে বলো 'পেজটি খুলছি'; খোলা হয়ে গেছে বলে দাবি করবে না।"
                    + (then.Length > 0 ? " পেজ খোলার পর অ্যাপ নিজে পরের নির্দেশটি পাঠাবে; এখন page_steps ডাকবে না।" : "")
            }, AgentStore.Json), action, null);
        }

        // page_steps
        if (page is null || page.Controls.Count == 0)
            return (Error("বর্তমান পেজের কোনো কন্ট্রোল জানা নেই। ব্যবহারকারীকে পেজটি খুলতে বলো বা open_page ব্যবহার করো।"), null, null);
        var byId = page.Controls.GroupBy(c => c.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var steps = new List<AgentUiStep>();
        var problems = new List<string>();
        var confirm = new List<string>();
        var chargeable = false;
        var nodes = args["steps"] as JsonArray ?? new JsonArray();
        foreach (var node in nodes.OfType<JsonObject>().Take(MaxPageSteps + 5))
        {
            var op = Clean(GetString(node, "op")).ToLowerInvariant();
            var id = Clean(GetString(node, "control"));
            var value = Clean(GetString(node, "value"));
            if (value.Length > 200) value = value[..200];
            if (!UiOps.Contains(op))
            {
                problems.Add($"অজানা ধাপ '{op}'");
                continue;
            }
            AgentPageControl? control = null;
            if (op != "print" || id.Length > 0)
            {
                if (!byId.TryGetValue(id, out control))
                {
                    problems.Add($"'{id}' নামে কোনো কন্ট্রোল এই পেজে নেই");
                    continue;
                }
                AgentPageRules.Classify(control);
                var fits = op switch
                {
                    "set" => control.Kind is "text" or "search" or "number" or "date" or "month" or "time" or "textarea",
                    "choose" => control.Kind == "select",
                    "check" or "uncheck" => control.Kind is "checkbox" or "radio",
                    "click" or "print" => control.Kind is "button" or "tab" or "checkbox" or "radio",
                    _ => false
                };
                if (!fits)
                {
                    problems.Add($"{id} ({control.Kind}) এ '{op}' করা যায় না");
                    continue;
                }
                if (op is ("click" or "print") && (control.Write || control.Danger))
                    confirm.Add((control.Danger ? "⚠ " : "") + control.Label);
                if (op is ("click" or "print") && (control.Write || control.Print || op == "print"))
                    chargeable = true;
            }
            else
            {
                chargeable = true; // print with the page's own print button
            }
            if (steps.Count >= MaxPageSteps)
            {
                problems.Add($"একবারে সর্বোচ্চ {MaxPageSteps}টি ধাপ");
                break;
            }
            steps.Add(new AgentUiStep { Op = op, Control = control?.Id ?? "", Label = control?.Label, Value = BanglaText.MaskPhones(value) });
        }
        if (steps.Count == 0)
            return (Error("কোনো বৈধ ধাপ নেই: " + string.Join("; ", problems.Take(5))), null, null);
        var chargeKey = chargeable ? AgentActionTiers.KeyForRoute(page.Route) : null;
        return (JsonSerializer.Serialize(new
        {
            status = "steps_sent",
            steps = steps.Count,
            asks_first = confirm.Count > 0 ? confirm : null,
            skipped = problems.Count > 0 ? problems.Take(5) : null,
            note = "অ্যাপ ধাপগুলো পেজে করে দেখাবে" + (confirm.Count > 0 ? "; সংরক্ষণ/পাঠানো/মুছে ফেলার বাটনের আগে ব্যবহারকারীর অনুমতি নেবে" : "")
                + "। উত্তরে সংক্ষেপে বলো কী করা হচ্ছে; হয়ে গেছে বলে দাবি করবে না।",
            action_category = chargeKey,
            credit_note = chargeKey is null ? null : "সংরক্ষণ/প্রিন্ট সফল হলে এই কাজের বাকি ক্রেডিট কাটা হবে (না হলে ফেরত)।"
        }, AgentStore.Json), new AgentClientAction { Type = "page_steps", Route = SafeRoute(page.Route), Steps = steps }, chargeKey);
    }

    /// <summary>Office: menu route (Admin: all) or a receipt implied by a parent page; teachers: their portal pages.</summary>
    private async Task<bool> CanOpenAsync(SessionSnapshot s, string route, CancellationToken ct)
    {
        if (AgentPermissionGuard.IsTeacherUser(s))
            return route.Equals("/teacher", StringComparison.OrdinalIgnoreCase) || route.StartsWith("/teacher/", StringComparison.OrdinalIgnoreCase);
        if (!AgentPermissionGuard.IsOfficeUser(s))
            return false;
        if (AgentPermissionGuard.IsAdmin(s))
            return !route.StartsWith("/authority", StringComparison.OrdinalIgnoreCase) && !route.StartsWith("/teacher", StringComparison.OrdinalIgnoreCase)
                   && !route.StartsWith("/student/", StringComparison.OrdinalIgnoreCase);
        var path = route.TrimStart('/');
        foreach (var root in PublicOfficeRoots)
        {
            if (path.Equals(root, StringComparison.OrdinalIgnoreCase) || path.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return (await _guard.MenuAsync(s, ct)).CanOpenRoute(route);
    }

    /// <summary>Same list as MainLayout.PublicOfficeRoots (pages every office user may open).</summary>
    private static readonly string[] PublicOfficeRoots = ["dashboard", "feedback", "profile", "support", "invoice", "attendance/display"];

    [GeneratedRegex(@"^/[a-z0-9][a-z0-9\-/]{0,118}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RouteRx();

    internal static string? SafeRoute(string? route)
    {
        var r = (route ?? "").Trim();
        var cut = r.IndexOfAny(['?', '#']);
        if (cut >= 0) r = r[..cut];
        if (r.Length == 0) return null;
        if (!r.StartsWith('/')) r = "/" + r;
        r = r.TrimEnd('/');
        return r.Length > 1 && !r.Contains("//") && RouteRx().IsMatch(r) ? r : null;
    }

    private static string? SafeToken(string? value, int max)
    {
        var v = BanglaText.NormalizeDigits(value ?? "").Trim();
        if (v.Length == 0 || v.Length > max) return null;
        return v.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '/') ? v : null;
    }

    private static string? SafeDate(string? value)
    {
        var v = BanglaText.NormalizeDigits(value ?? "").Trim();
        return DateTime.TryParseExact(v, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
               && d.Year is > 2000 and < 2100 ? d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : null;
    }

    /// <summary>Compact description of the open page for the system prompt (labels / options only, phones masked, capped).</summary>
    internal static string? DescribePage(AgentPageContext? page)
    {
        if (page is null || string.IsNullOrWhiteSpace(page.Route))
            return null;
        var sb = new StringBuilder();
        sb.Append("route: ").Append(SafeRoute(page.Route) ?? "?");
        if (!string.IsNullOrWhiteSpace(page.Title))
            sb.Append(" — ").Append(Short(page.Title, 80));
        sb.Append('\n');
        var heads = page.Headings.Where(h => !string.IsNullOrWhiteSpace(h)).Select(h => Short(h, 60)).Distinct().Take(4).ToList();
        if (heads.Count > 0)
            sb.Append("শিরোনাম: ").Append(string.Join(" | ", heads)).Append('\n');
        if (page.Controls.Count == 0)
        {
            sb.Append("(এই পেজে কোনো ফিল্ড/বাটন পাওয়া যায়নি)\n");
        }
        else
        {
            sb.Append("কন্ট্রোল (id | ধরন | লেবেল | বর্তমান মান | অপশন):\n");
            foreach (var c in page.Controls.Take(90))
            {
                AgentPageRules.Classify(c);
                var line = new StringBuilder();
                line.Append(Short(c.Id, 8)).Append(" | ").Append(Short(c.Kind, 10)).Append(" | ").Append(Short(c.Label, 60));
                if (!string.IsNullOrWhiteSpace(c.Value))
                    line.Append(" | = ").Append(Short(c.Value, 40));
                if (c.Options.Count > 0)
                {
                    line.Append(" | [").Append(string.Join("; ", c.Options.Take(30).Select(o => Short(o, 40))));
                    if (c.MoreOptions > 0) line.Append($"; …+{c.MoreOptions}");
                    line.Append(']');
                }
                var tags = new List<string>();
                if (c.Disabled) tags.Add("disabled");
                if (c.Danger) tags.Add("DELETE");
                else if (c.Write) tags.Add("SAVE");
                if (c.Print) tags.Add("PRINT");
                if (tags.Count > 0) line.Append(" {").Append(string.Join(",", tags)).Append('}');
                if (sb.Length + line.Length > MaxPagePromptChars)
                {
                    sb.Append("…(আরও কন্ট্রোল আছে)\n");
                    break;
                }
                sb.Append(line).Append('\n');
            }
        }
        if (page.TableRows > 0)
            sb.Append($"পেজের টেবিলে {page.TableRows}টি সারি দেখা যাচ্ছে।\n");
        return BanglaText.MaskPhones(sb.ToString());
    }

    private static string Short(string? s, int max)
    {
        var t = new string((s ?? "").Where(ch => !char.IsControl(ch)).ToArray()).Replace('|', '/').Trim();
        return t.Length > max ? t[..max] + "…" : t;
    }
}
