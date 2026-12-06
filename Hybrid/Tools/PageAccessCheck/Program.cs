using System.Reflection;
using System.Text;
using Microsoft.AspNetCore.Components;
using Microsoft.Data.SqlClient;
using Sikkhaloy.Shared.Menu;

const string ConnString = "Data Source=.; Initial Catalog=EduHybrid; Integrated Security=True; Encrypt=false; TrustServerCertificate=true; Connection Timeout=30;";

// ---- the Admin tree: every Link_Pages row, built exactly like MasterDataService.GetMenuAsync (SELECT only)
var tree = new MenuTreeDto();
var registered = new List<string>();
await using (var con = new SqlConnection(ConnString))
{
    await con.OpenAsync();
    await using var cmd = new SqlCommand("""
SELECT c.LinkCategoryID, LTRIM(RTRIM(c.Category)), c.Ascending, sc.SubCategoryID, LTRIM(RTRIM(sc.SubCategory)), ISNULL(sc.Ascending, 0), p.LinkID, LTRIM(RTRIM(p.PageTitle)), p.PageURL, ISNULL(p.Ascending, 0)
FROM dbo.Link_Pages AS p
INNER JOIN dbo.Link_Category AS c ON c.LinkCategoryID = p.LinkCategoryID
LEFT JOIN dbo.Link_SubCategory AS sc ON sc.SubCategoryID = p.SubCategoryID
ORDER BY c.Ascending, ISNULL(sc.Ascending, 0), ISNULL(p.Ascending, 0), p.LinkID
""", con);
    var cats = new Dictionary<int, MenuCategoryDto>();
    await using var r = await cmd.ExecuteReaderAsync();
    while (await r.ReadAsync())
    {
        var cid = r.GetInt32(0);
        if (!cats.TryGetValue(cid, out var cat))
            cats[cid] = cat = new MenuCategoryDto { CategoryID = cid, Name = r.IsDBNull(1) ? "" : r.GetString(1), Sort = r.IsDBNull(2) ? 0 : Convert.ToInt32(r[2]) };
        var link = new MenuLinkDto { LinkID = r.GetInt32(6), Title = r.IsDBNull(7) ? "" : r.GetString(7), PageUrl = r.IsDBNull(8) ? "" : r.GetString(8), Sort = Convert.ToInt32(r[9]) };
        HybridMenuRoutes.Apply(link);
        var hy = HybridMenuRoutes.HybridOnlyRouteOf(link.PageUrl);
        if (hy is not null && !registered.Contains(hy, StringComparer.OrdinalIgnoreCase)) registered.Add(hy);
        if (r.IsDBNull(3)) { cat.Links.Add(link); continue; }
        var sid = r.GetInt32(3);
        var sub = cat.Subs.FirstOrDefault(s => s.SubCategoryID == sid);
        if (sub is null) cat.Subs.Add(sub = new MenuSubDto { SubCategoryID = sid, Name = r.IsDBNull(4) ? "" : r.GetString(4) });
        sub.Links.Add(link);
    }
    tree.Categories = cats.Values.OrderBy(c => c.Sort).ToList();
    tree.RegisteredRoutes = registered;
}
HybridMenuRoutes.Deduplicate(tree);
var menuRoutes = new List<(string Route, string Title)>();
foreach (var c in tree.Categories)
{
    foreach (var l in c.Links) menuRoutes.Add((l.Route, l.Title));
    foreach (var s in c.Subs) foreach (var l in s.Links) menuRoutes.Add((l.Route, l.Title));
}
Console.WriteLine($"Admin tree: {menuRoutes.Count} links, {menuRoutes.Select(m => MenuTreeDto.RoutePath(m.Route)).Distinct().Count()} distinct routes");

// ---- every routable page of the app and which layout (= which guard) it sits under
var pages = new List<(string Template, string Sample, string Layout)>();
foreach (var t in typeof(Sikkhaloy.App.Pages.StudentsPage).Assembly.GetTypes())
{
    var layout = t.GetCustomAttribute<LayoutAttribute>(false)?.LayoutType.Name ?? "MainLayout";
    foreach (var a in t.GetCustomAttributes<RouteAttribute>(false))
        pages.Add((a.Template, Sample(a.Template), layout));
}
pages = [.. pages.OrderBy(p => p.Template, StringComparer.OrdinalIgnoreCase)];
Console.WriteLine($"Routable @page routes: {pages.Count}");

static string Sample(string template)
{
    var parts = template.Trim('/').Split('/').Select(seg =>
    {
        if (!seg.StartsWith('{')) return seg;
        var inner = seg.Trim('{', '}');
        var type = inner.Contains(':') ? inner[(inner.IndexOf(':') + 1)..] : "";
        return type.Contains("guid") ? "11111111-1111-1111-1111-111111111111" : type.Contains("int") || type.Contains("long") ? "123" : "x";
    });
    return string.Join('/', parts);
}

// Pages that stay Admin-only on purpose (the page itself also refuses non-Admin, or it exposes a secret).
var adminOnly = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
{
    ["accounts/create-sub-admin"] = "creates Sub-Admin logins (page checks Role == Admin)",
    ["accounts/page-access"] = "manages Page Access (page checks Role == Admin)",
    ["accounts/sub-admin-status"] = "enables/disables Sub-Admins (page checks Role == Admin)",
    ["basic-settings/website-api-key"] = "website API key (secret) - not inherited from Institution Info"
};

var inMenu = new HashSet<string>(menuRoutes.Select(m => MenuTreeDto.RoutePath(m.Route)), StringComparer.OrdinalIgnoreCase);
var hybridOnly = new HashSet<string>(HybridMenuRoutes.HybridOnlyPages.Select(p => MenuTreeDto.RoutePath(p.Route)), StringComparer.OrdinalIgnoreCase);
var rows = new List<(string Route, string Layout, string Decision, string Parent)>();
var unmapped = new List<string>();
foreach (var p in pages)
{
    var path = p.Sample;
    var template = p.Template.Trim('/');
    string decision, parent = "";
    if (!p.Layout.Equals("MainLayout", StringComparison.Ordinal))
        decision = $"own layout ({p.Layout}) - not behind the office page-access guard";
    else if (HybridMenuRoutes.IsPublicOfficePath(path))
        decision = "open to every office user";
    else if (adminOnly.TryGetValue(template, out var why))
        decision = "ADMIN-ONLY: " + why;
    else if (HybridMenuRoutes.ReceiptKindOf(path) is { } kind)
    {
        decision = "receipt: follows the pages that create/list it";
        parent = string.Join(", ", HybridMenuRoutes.ReceiptParents(kind));
    }
    else if (HybridMenuRoutes.ChildParents(path).Count > 0)
    {
        decision = "secondary page: opens when ANY parent is granted";
        parent = string.Join(", ", HybridMenuRoutes.ChildParents(path));
    }
    else if (inMenu.Contains(path))
        decision = "sidebar page: grant in Page Access";
    else if (hybridOnly.Contains(MenuTreeDto.RoutePath(path)))
        decision = "Hybrid-only sidebar page: grant in Page Access (registered by Hybrid_Pages_Register.sql)";
    else
    {
        decision = "sidebar page (legacy-title mapped; grantable only if a Link_Pages row exists)";
    }
    rows.Add((p.Template, p.Layout, decision, parent));
}

// ---- assertions (exit code 1 on failure)
var fails = 0;
void Check(bool ok, string name)
{
    Console.WriteLine((ok ? "PASS " : "FAIL ") + name);
    if (!ok) fails++;
}
MenuTreeDto SubAdmin(params string[] granted)
{
    var t = new MenuTreeDto();
    var cat = new MenuCategoryDto { CategoryID = 1, Name = "x" };
    foreach (var g in granted) cat.Links.Add(new MenuLinkDto { LinkID = 1, Title = g, Route = "/" + g });
    t.Categories = [cat];
    return t;
}
var gid = Guid.NewGuid().ToString();
Check(!SubAdmin("students/new").CanOpenRoute("students/details"), "no parent => /students/details denied");
Check(SubAdmin("students").CanOpenRoute("students/details"), "students => /students/details");
Check(SubAdmin("students").CanOpenRoute("students/details?id=010012"), "students => /students/details?id=...");
Check(SubAdmin("students").CanOpenRoute($"students/details/{gid}"), "students => /students/details/{guid}");
Check(SubAdmin("admission/print-form").CanOpenRoute("students/details"), "admission/print-form => /students/details (print form with data)");
Check(SubAdmin("admission/print-form").CanOpenRoute($"students/details/{gid}"), "admission/print-form => /students/details/{guid}");
Check(SubAdmin("students").CanOpenRoute($"students/{gid}"), "students => /students/{guid} (edit)");
Check(!SubAdmin("students").CanOpenRoute("students/new"), "students does NOT grant /students/new");
Check(!SubAdmin("students").CanOpenRoute("students/reports"), "students does NOT grant /students/reports");
Check(!SubAdmin("students").CanOpenRoute("students/details/not-a-guid"), "bad guid not matched");
Check(!SubAdmin("students").CanOpenRoute($"students/details/{gid}/extra"), "extra segment not matched");
Check(SubAdmin("admission/re-admission").CanOpenRoute("admission/re-admission/assign/55"), "re-admission => assign/{int}");
Check(!SubAdmin("admission/re-admission").CanOpenRoute("admission/re-admission/assign/abc"), "assign/{non-int} denied");
Check(SubAdmin("student-mgmt/class-change").CanOpenRoute("student-mgmt/class-change/9"), "class-change => class-change/{int}");
Check(SubAdmin("staff/employees").CanOpenRoute("staff/employees/7/edit"), "staff/employees => employees/{id}/edit");
Check(SubAdmin("attendance/leave-report").CanOpenRoute("attendance/student/leave/print/3"), "leave-report => leave print");
Check(SubAdmin("exam/result-card").CanOpenRoute("exam/result-card-bn"), "result-card => result-card-bn");
Check(SubAdmin("routine/exam").CanOpenRoute("routine/exam-bn"), "routine/exam => routine/exam-bn");
Check(SubAdmin("accounts/assign-roles").CanOpenRoute("accounts/assign-roles-multi"), "assign-roles => assign-roles-multi");
Check(!SubAdmin("accounts/roles").CanOpenRoute("accounts/assign-roles-multi"), "accounts/roles does NOT grant assign-roles-multi");
Check(!SubAdmin("students", "admission/print-form", "basic-settings/institution").CanOpenRoute("basic-settings/website-api-key"), "website-api-key stays denied for Sub-Admin");
foreach (var key in adminOnly.Keys)
    Check(!SubAdmin(HybridMenuRoutes.ChildRoutes.SelectMany(c => c.Parents).Distinct().ToArray()).CanOpenRoute(key), $"admin-only {key} is not reachable through a parent");
Check(HybridMenuRoutes.IsPublicOfficePath("dashboard") && HybridMenuRoutes.IsPublicOfficePath("invoice/receipt/5") && !HybridMenuRoutes.IsPublicOfficePath("students"), "public office roots");
// every child pattern's parents must be real @page routes
var pageTemplates = new HashSet<string>(pages.Select(p => p.Template.Trim('/')), StringComparer.OrdinalIgnoreCase);
foreach (var c in HybridMenuRoutes.ChildRoutes)
{
    var routable = pages.Any(p => HybridMenuRoutes.ChildParents(p.Sample).SequenceEqual(c.Parents));
    Check(routable, $"child pattern '{c.Pattern}' matches a real @page");
    foreach (var parent in c.Parents)
        Check(pageTemplates.Contains(parent), $"  parent '{parent}' is a real @page");
}
// every MainLayout page the tool does not know how to guard must be a sidebar page; list the legacy-mapped ones
Console.WriteLine();
Console.WriteLine("Routes by decision:");
foreach (var g in rows.GroupBy(r => r.Decision.Split(':')[0].Split('(')[0].Trim()).OrderBy(g => g.Key))
    Console.WriteLine($"  {g.Count(),4}  {g.Key}");

var reportPath = args.SkipWhile(a => a != "--report").Skip(1).FirstOrDefault();
if (reportPath is not null)
{
    var sb = new StringBuilder();
    sb.AppendLine("# Page Access: route decisions (generated by Hybrid/Tools/PageAccessCheck)");
    sb.AppendLine();
    sb.AppendLine("Sub-Admin rule: a route opens when it is an exact granted menu route, a receipt of a granted parent, or a *secondary page* of a granted parent (`HybridMenuRoutes.ChildRoutes`). Admin always passes.");
    sb.AppendLine();
    sb.AppendLine("| Route | Layout | Decision | Parent page(s) |");
    sb.AppendLine("|---|---|---|---|");
    foreach (var r in rows)
        sb.AppendLine($"| `{r.Route}` | {r.Layout} | {r.Decision} | {r.Parent} |");
    File.WriteAllText(reportPath, sb.ToString(), new UTF8Encoding(false));
    Console.WriteLine("report: " + reportPath);
}
Console.WriteLine(fails == 0 ? "ALL PASSED" : $"{fails} FAILED");
return fails == 0 ? 0 : 1;