namespace Sikkhaloy.Shared.Menu;

/// <summary>Receipt types guarded by parent-page permission (client route guard + SyncApi).</summary>
public static class ReceiptKind
{
    public const string Money = "money";
    public const string Expense = "expense";
    public const string Others = "others";
    public const string Committee = "committee";
    public const string InventoryPurchase = "inventory-purchase";
    public const string InventorySale = "inventory-sale";
}

public sealed class MenuTreeDto
{
    public List<MenuCategoryDto> Categories { get; set; } = [];

    /// <summary>
    /// Hybrid-only routes (<see cref="HybridMenuRoutes.HybridOnlyPages"/>) that have their own dbo.Link_Pages row
    /// (Hybrid\Database\Hybrid_Pages_Register.sql). Such a page is only in the tree when it is granted (Admin: always),
    /// it is never added implicitly by <see cref="HybridMenuRoutes.Deduplicate"/>. Filled by the server; kept in the
    /// desktop's cached menu so the offline tree follows the same rule. Empty (old server / script not run) = the
    /// old implicit rules (inventory for everyone, AI billing with SMS Recharge, ...).
    /// </summary>
    public List<string> RegisteredRoutes { get; set; } = [];

    /// <summary>
    /// Routes the Authority hid for this school (Authority > School links): not in the tree, and closed for every user
    /// including the Admin (see <see cref="IsHiddenRoute"/>). Kept in the desktop's cached menu, so it applies offline too.
    /// </summary>
    public List<string> HiddenRoutes { get; set; } = [];

    /// <summary>
    /// True when the Authority assigned the Hifz module for this school (default-hidden links are shown).
    /// Used by the student profile tab and /student/hifz, which are not Link_Pages rows.
    /// </summary>
    public bool HifzAssigned { get; set; }

    /// <summary>True when the page (or a secondary page whose every parent page) is hidden for this school.</summary>
    public bool IsHiddenRoute(string? route)
    {
        var want = RoutePath(route);
        if (want.Length == 0 || HiddenRoutes is null || HiddenRoutes.Count == 0)
            return false;
        bool Hidden(string r) => HiddenRoutes.Any(h => string.Equals(RoutePath(h), RoutePath(r), StringComparison.OrdinalIgnoreCase));
        if (Hidden(want))
            return true;
        var parents = HybridMenuRoutes.ChildParents(want);
        return parents.Count > 0 && parents.All(Hidden);
    }

    /// <summary>True when <paramref name="route"/> is a registered Hybrid-only page (see <see cref="RegisteredRoutes"/>).</summary>
    public bool IsRegistered(string? route)
    {
        var want = RoutePath(route);
        if (want.Length == 0 || RegisteredRoutes is null)
            return false;
        foreach (var item in RegisteredRoutes)
        {
            if (string.Equals(RoutePath(item), want, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public bool ContainsRoute(string? route)
    {
        // Query string / fragment never change which page opens: "students?class=5" is the "students" page
        // (dashboard class links, accounts summary links, pay-order redirects) - compare the path only.
        var want = RoutePath(route);
        if (string.IsNullOrWhiteSpace(want))
            return false;
        foreach (var category in Categories ?? [])
        {
            foreach (var link in category.Links ?? [])
            {
                if (RouteMatches(link.Route, want))
                    return true;
            }
            foreach (var sub in category.Subs ?? [])
            {
                foreach (var link in sub.Links ?? [])
                {
                    if (RouteMatches(link.Route, want))
                        return true;
                }
            }
        }
        return false;
    }

    /// <summary>
    /// Exact menu route, a secondary page opened from a granted parent page (see HybridMenuRoutes.ChildRoutes), or a receipt page implied by a parent permission:
    /// any page that creates or lists that receipt type grants opening/printing it.
    /// </summary>
    public bool CanOpenRoute(string? route)
    {
        if (ContainsRoute(route))
            return true;
        var kind = HybridMenuRoutes.ReceiptKindOf(route);
        if (kind is not null && HasReceiptParent(kind))
            return true;
        foreach (var parent in HybridMenuRoutes.ChildParents(route))
        {
            if (ContainsRoute(parent))
                return true;
        }
        return false;
    }

    /// <summary>True when the user holds any parent page for this receipt type (see <see cref="ReceiptKind"/>).</summary>
    public bool HasReceiptParent(string kind)
    {
        foreach (var parent in HybridMenuRoutes.ReceiptParents(kind))
        {
            if (ContainsRoute(parent))
                return true;
        }
        return false;
    }

    private static bool RouteMatches(string? linkRoute, string want)
    {
        // Exact route only — parent /students must NOT grant /students/new (per-page access).
        var have = RoutePath(linkRoute);
        if (string.IsNullOrWhiteSpace(have))
            return false;
        return have.Equals(want, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Route path only: no leading/trailing slash, query string or fragment.</summary>
    public static string RoutePath(string? route)
    {
        var path = (route ?? "").Trim();
        var cut = path.IndexOfAny(['?', '#']);
        if (cut >= 0)
            path = path[..cut];
        return path.Trim().Trim('/');
    }
}

public sealed class MenuCategoryDto
{
    public int CategoryID { get; set; }
    public string Name { get; set; } = "";
    public int Sort { get; set; }
    public List<MenuSubDto> Subs { get; set; } = [];
    public List<MenuLinkDto> Links { get; set; } = [];
}

public sealed class MenuSubDto
{
    public int SubCategoryID { get; set; }
    public string Name { get; set; } = "";
    public int Sort { get; set; }
    public List<MenuLinkDto> Links { get; set; } = [];
}

public sealed class MenuLinkDto
{
    public int LinkID { get; set; }
    public string Title { get; set; } = "";
    public string PageUrl { get; set; } = "";
    public int Sort { get; set; }
    public string Route { get; set; } = "";
    public bool Ready { get; set; }
}

public static class HybridMenuRoutes
{
    // ---- Receipt access: receipt page/API allowed when the user holds any page that creates or lists it ----

    private static readonly string[] MoneyReceiptParents =
    [
        "accounts/collect",                 // Payment Collection (creates)
        "accounts/collect-by-date",         // Payment Collection By Date (creates)
        "accounts/concession",              // Fee Concession (print after paid)
        "accounts/receipt-check",           // Money Receipt Check
        "accounts/unpaid-receipt",          // Unpaid Money Receipt
        "accounts/reports/income",          // Income Report (receipt link)
        "accounts/reports/paid"             // Student Paid Details (lists receipt no)
    ];

    private static readonly string[] ExpenseReceiptParents =
    [
        "accounts/expense",                 // Expense (creates, receipt column)
        "accounts/expense-edit",            // Edit Expense
        "accounts/reports/expense-report",  // Expense Report (receipt link)
        "accounts/reports/income"           // Income Report (expense receipt link)
    ];

    private static readonly string[] OthersReceiptParents =
    [
        "accounts/others"                   // Others Income (creates, receipt column)
    ];

    private static readonly string[] CommitteeReceiptParents =
    [
        "committee/collect",                // Collect Donation (creates)
        "committee/donation-add",           // Add Donation (creates)
        "committee/payments",               // Payment Record (receipt link)
        "committee/unpaid",                 // Unpaid Receipt
        "accounts/reports/income"           // Income Report (lists committee receipt no)
    ];

    private static readonly string[] InventoryPurchaseReceiptParents =
    [
        "inventory/purchase",               // Purchase (creates)
        "inventory/purchase-report",        // Purchase Report (receipt link)
        "inventory/suppliers"               // Supplier Pay (purchase receipt link)
    ];

    private static readonly string[] InventorySaleReceiptParents =
    [
        "inventory/sale",                   // Sale (creates)
        "inventory/sale-report"             // Sale Report (receipt link)
    ];

    private sealed record ReceiptRule(string Kind, string Prefix, bool NumericTail, string[] Parents);

    private static readonly ReceiptRule[] ReceiptRules =
    [
        new(ReceiptKind.Money, "accounts/receipt/", false, MoneyReceiptParents),
        new(ReceiptKind.Money, "accounts/receipt-by-date/", false, MoneyReceiptParents),
        new(ReceiptKind.Expense, "accounts/expense/", true, ExpenseReceiptParents),
        new(ReceiptKind.Others, "accounts/others/", true, OthersReceiptParents),
        new(ReceiptKind.Committee, "committee/receipt/", true, CommitteeReceiptParents),
        new(ReceiptKind.InventoryPurchase, "inventory/receipt/purchase/", true, InventoryPurchaseReceiptParents),
        new(ReceiptKind.InventorySale, "inventory/receipt/sale/", true, InventorySaleReceiptParents)
    ];

    /// <summary>Receipt type of a client route (e.g. "accounts/others/6489" -> Others), or null if not a receipt page.</summary>
    public static string? ReceiptKindOf(string? route)
    {
        var path = (route ?? "").Trim().TrimStart('/');
        var cut = path.IndexOfAny(['?', '#']);
        if (cut >= 0)
            path = path[..cut];
        foreach (var rule in ReceiptRules)
        {
            if (path.Length <= rule.Prefix.Length || !path.StartsWith(rule.Prefix, StringComparison.OrdinalIgnoreCase))
                continue;
            var tail = path[rule.Prefix.Length..];
            if (tail.Contains('/'))
                continue;
            if (rule.NumericTail && !tail.All(char.IsAsciiDigit))
                continue;
            return rule.Kind;
        }
        return null;
    }

    /// <summary>Menu routes that grant a receipt type.</summary>
    public static IReadOnlyList<string> ReceiptParents(string kind)
    {
        foreach (var rule in ReceiptRules)
        {
            if (string.Equals(rule.Kind, kind, StringComparison.OrdinalIgnoreCase))
                return rule.Parents;
        }
        return [];
    }

    // ---- Secondary (child) routes: opened from a button/link inside a parent page ----

    /// <summary>
    /// A page that is not a sidebar/Page Access row of its own but is reached from a button or link inside one or more
    /// parent pages (details, edit-by-id, print, assign...). Holding ANY parent page opens it. Pattern segments:
    /// literal, {int} (digits), {guid}. Institution scoping stays server-side (the pages only call endpoints that
    /// filter by the session's school).
    /// </summary>
    public sealed record ChildRoute(string Pattern, IReadOnlyList<string> Parents);

    /// <summary>
    /// Secondary routes that follow their parent page. Deliberately NOT here (stay exact Page Access):
    /// basic-settings/website-api-key (secret), create-sub-admin, page-access and sub-admin-status (granted like any
    /// other sidebar page; the page and API allow Admin, or a Sub-Admin who was given that page), and routes that are
    /// themselves sidebar pages (staff/employees/deactivated, committee/donor-login, sms/templates, exam/cumulative, ...).
    /// </summary>
    public static readonly IReadOnlyList<ChildRoute> ChildRoutes =
    [
        // Student details (list "Details" button, print-form "Print with data") and edit-by-id (student name links).
        new("students/details", ["students", "admission/print-form"]),
        new("students/details/{guid}", ["students", "admission/print-form"]),
        new("students/{guid}", ["students", "student-mgmt/edit"]),
        new("admission/re-admission/assign/{int}", ["admission/re-admission"]),
        new("student-mgmt/class-change/{int}", ["student-mgmt/class-change"]),
        new("staff/employees/{int}/edit", ["staff/employees", "staff/employees/deactivated", "staff/employees/new", "staff/teachers/new"]),
        new("attendance/student/leave/print/{int}", ["attendance/student/leave", "attendance/leave-report"]),
        new("exam/cumulative-result-card", ["exam/cumulative-result", "exam/cumulative-merit"]),
        new("exam/result-card-bn", ["exam/result-card", "exam/merit-madrasa"]),
        new("routine/exam-bn", ["routine/exam"]),
        new("committee/donation-templates", ["committee/donations", "committee/donation-pay-order"]),
        // Same work as the parent; the parent's "multi class" button opens this page (also grantable on its own).
        new("accounts/assign-roles-multi", ["accounts/assign-roles"])
    ];

    /// <summary>Parent menu routes that open this secondary route (empty when it is not a secondary route).</summary>
    public static IReadOnlyList<string> ChildParents(string? route)
    {
        var path = MenuTreeDto.RoutePath(route);
        if (path.Length == 0)
            return [];
        var segs = path.Split('/');
        foreach (var rule in ChildRoutes)
        {
            if (ChildMatches(rule.Pattern.Split('/'), segs))
                return rule.Parents;
        }
        return [];
    }

    private static bool ChildMatches(string[] pattern, string[] segs)
    {
        if (pattern.Length != segs.Length)
            return false;
        for (var i = 0; i < pattern.Length; i++)
        {
            var want = pattern[i];
            var have = segs[i];
            if (want == "{int}")
            {
                if (have.Length == 0 || !have.All(char.IsAsciiDigit))
                    return false;
            }
            else if (want == "{guid}")
            {
                if (!Guid.TryParse(have, out _))
                    return false;
            }
            else if (!want.Equals(have, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>
    /// Pages every logged-in office user may open regardless of page-access permission (not menu items).
    /// </summary>
    public static readonly string[] PublicOfficeRoots =
    [
        "dashboard",           // home after login
        "feedback",            // header bell / sidebar: complaints & suggestions inbox
        "profile",             // profile/update-info, profile/password (header profile menu)
        "support",             // sidebar "Need Help? Contact Support Team / Contact Now"
        "invoice",             // school bill: invoice, invoice/due, invoice/paid, invoice/receipt/{id}
        "attendance/display",  // attendance display screen
        "payment/callback",    // online payment return (redirects to API callback)
        "payment/cancel",      // online payment cancelled
        "payment-result"       // online payment result
    ];

    public static bool IsPublicOfficePath(string? path)
    {
        var p = MenuTreeDto.RoutePath(path);
        if (p.Length == 0)
            return true;
        foreach (var root in PublicOfficeRoots)
        {
            if (p.Equals(root, StringComparison.OrdinalIgnoreCase)
                || p.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
    // ---- Hybrid-only pages (no legacy .aspx menu row) ----

    /// <summary>A Hybrid-only sidebar page and where it is registered in dbo.Link_Pages (Manage Page Access).</summary>
    public sealed record HybridOnlyPage(string Route, string Title, string Category, string SubCategory);

    /// <summary>
    /// Every Hybrid-only sidebar page. Hybrid\Database\Hybrid_Pages_Register.sql registers the same list (keep both
    /// in step). Before a page is registered it is added implicitly (Deduplicate / Ensure*); once registered it
    /// follows page access like any other page (Sub-Admin: only when granted).
    /// </summary>
    public static readonly IReadOnlyList<HybridOnlyPage> HybridOnlyPages =
    [
        // Face + GPS attendance admin pages (Hybrid\Database\Face_Attendance_Pages_Register.sql), grouped as Attendances > Face Attendance.
        // Registered = page access like any other page.
        new("/attendance/face-settings", "Face Attendance Settings", "Attendances", FaceAttendanceSub),
        new("/attendance/face-enroll", "Face Enrollment", "Attendances", FaceAttendanceSub),
        new("/attendance/face-devices", "Face Gate Devices", "Attendances", FaceAttendanceSub),
        new("/attendance/face-review", "Face Attendance Review", "Attendances", FaceAttendanceSub),
        // QR card attendance (Hybrid\Database\Qr_Attendance_Pages_Register.sql), in the same sub category.
        new("/attendance/qr-scan", "QR Attendance Scan", "Attendances", FaceAttendanceSub),
        new("/attendance/qr-settings", "QR Attendance Settings", "Attendances", FaceAttendanceSub),
        new("/attendance/qr-cards", "QR ID Cards", "Attendances", FaceAttendanceSub),
        // Attendance devices that push punches straight to the server (Hybrid\Database\Device_Push_Pages_Register.sql), flat under Attendances.
        new("/attendance/device-push", "Device Push Setup", "Attendances", ""),
        new("/inventory/items", "Item Add", "Inventory", ""),
        new("/inventory/suppliers", "Supplier", "Inventory", ""),
        new("/inventory/purchase", "Purchase", "Inventory", ""),
        new("/inventory/purchase-report", "Purchase Report", "Inventory", ""),
        new("/inventory/sale", "Sale", "Inventory", ""),
        new("/inventory/sale-report", "Sale Report", "Inventory", ""),
        new("/inventory/stock", "Stock Report", "Inventory", ""),
        new("/ai/billing", "AI Balance & Packs", "SMS", ""),
        new("/students/reports", "Student Reports", "Student Management", ""),
        new("/student-mgmt/homework", "Homework", "Student Management", ""),
        new("/student-mgmt/ranking", "Homework Ranking", "Student Management", ""),
        new("/student-mgmt/daily-amal", "Daily Amal Report", "Student Management", ""),
        new("/student-info/guardian-contact", "Guardian Contact", "Student Information", ""),
        new("/attendance/guideline", "Punch Guideline", "Attendances", "Student"),
        new("/accounts/sync-conflicts", "Sync Conflicts", "Accounts", "Income"),
        new("/accounts/reports/user-summary", "Income Expense Summary by user", "Accounts", "All Session Report"),
        new("/sms/push", "Push Notification", "SMS", ""),
        // Hifz module (Hybrid\Database\Hifz_Pages_Register.sql). Default-hidden; Authority assigns per school.
        new("/hifz/entry", "Daily Entry", "Hifz", ""),
        new("/hifz/progress", "Progress & Reports", "Hifz", ""),
        new("/hifz/daily-report", "Daily Hifz Report", "Hifz", "")
    ];

    /// <summary>
    /// The Hybrid-only route a Link_Pages.PageURL stands for, or null. Accepts "/inventory/items", "inventory/items",
    /// "~/inventory/items" and a full URL ("https://hybrid.sikkhaloy.com/inventory/items" - what the register script
    /// stores, so the same row also opens the Hybrid page from the old V2 menu).
    /// </summary>
    public static string? HybridOnlyRouteOf(string? pageUrl)
    {
        var path = (pageUrl ?? "").Trim().Replace('\\', '/');
        if (path.StartsWith('~'))
            path = path[1..];
        var scheme = path.IndexOf("://", StringComparison.Ordinal);
        if (scheme >= 0)
        {
            var slash = path.IndexOf('/', scheme + 3);
            path = slash >= 0 ? path[slash..] : "";
        }
        path = MenuTreeDto.RoutePath(path);
        if (path.Length == 0)
            return null;
        foreach (var page in HybridOnlyPages)
        {
            if (string.Equals(page.Route.Trim('/'), path, StringComparison.OrdinalIgnoreCase))
                return page.Route;
        }
        return null;
    }

    public static void Apply(MenuLinkDto link)
    {
        var url = (link.PageUrl ?? "").Replace("~", "", StringComparison.Ordinal).Trim();
        var lower = url.ToLowerInvariant();

        // A registered Hybrid-only page (Hybrid_Pages_Register.sql) or an injected link: its PageURL is the route.
        var hybridOnly = HybridOnlyRouteOf(link.PageUrl);
        if (hybridOnly is not null)
        {
            link.Route = hybridOnly;
            link.Ready = true;
            return;
        }

        // Hybrid-only page injected by EnsureAttendanceGuideline (LinkID -9301). The app re-runs Apply on the
        // stored menu, so without this rule that link turned into "/coming-soon/-9301" and a second copy was added.
        if (lower.Contains("attendance/guideline"))
        {
            link.Route = AttendanceGuidelineRoute;
            link.Ready = true;
            return;
        }

        // Legacy ranking path / injected LinkID before Student Management move (cached menus).
        if (link.LinkID == HomeworkRankingLinkId
            || lower.TrimStart('/') is "students/ranking" or "student-mgmt/ranking")
        {
            link.Route = HomeworkRankingRoute;
            link.PageUrl = HomeworkRankingRoute;
            link.Title = string.IsNullOrWhiteSpace(link.Title) ? "Homework Ranking" : link.Title;
            link.Ready = true;
            return;
        }

        if (link.LinkID == DailyAmalReportLinkId
            || lower.TrimStart('/') is "student-mgmt/daily-amal")
        {
            link.Route = DailyAmalReportRoute;
            link.PageUrl = DailyAmalReportRoute;
            link.Title = string.IsNullOrWhiteSpace(link.Title) ? "Daily Amal Report" : link.Title;
            link.Ready = true;
            return;
        }

        if (lower.TrimStart('/') == "sms/push")
        {
            link.Route = PushNotificationRoute;
            link.Ready = true;
            return;
        }

        if (lower.TrimStart('/') == "ai/billing")
        {
            link.Route = AiBillingRoute;
            link.Ready = true;
            return;
        }

        if (lower.Contains("student-info/guardian-contact"))
        {
            link.Route = GuardianContactRoute;
            link.Ready = true;
            return;
        }

        if (lower.Contains("create_sub_admin.aspx") || lower.Contains("signup_subadmin.aspx"))
        {
            link.Route = "/basic-settings/create-sub-admin";
            link.Ready = true;
            return;
        }

        if (lower.Contains("manage_sub_admin_access.aspx"))
        {
            link.Route = "/basic-settings/page-access";
            link.Ready = true;
            return;
        }

        if (lower.Contains("active_deactivate_sub_admin.aspx"))
        {
            link.Route = "/basic-settings/sub-admin-status";
            link.Ready = true;
            return;
        }

        if (lower.Contains("specify_group_section_shift_for_classes.aspx"))
        {
            link.Route = "/basic-settings/specify-join";
            link.Ready = true;
            return;
        }

        if (lower.Contains("create_group_section_shift_for_class.aspx"))
        {
            link.Route = "/basic-settings/class-structure";
            link.Ready = true;
            return;
        }

        if (lower.Contains("create_edit_delete_subjects.aspx"))
        {
            link.Route = "/basic-settings/subjects";
            link.Ready = true;
            return;
        }

        var title = (link.Title ?? "").Trim();
        if (lower.Contains("assigning_subject_in_classes.aspx")
            || title.Equals("Assign subjects in class", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Assign Subject In Class", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Assigning in Class", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/basic-settings/assign-subjects";
            link.Ready = true;
            return;
        }

        if (lower.Contains("institution_info.aspx")
            || title.Equals("Institution Information", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Institution Info", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/basic-settings/institution";
            link.Ready = true;
            return;
        }

        if (lower.Contains("acadamic_calender.aspx")
            || lower.Contains("academic_calendar.aspx")
            || lower.Contains("add_holidays.aspx")
            || title.Equals("Academic Calendar", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/basic-settings/academic-calendar";
            link.Ready = true;
            return;
        }

        if (lower.Contains("education_year.aspx")
            || title.Equals("Create Session", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Session Year", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/basic-settings/session";
            link.Ready = true;
            return;
        }

        if (lower.Contains("create_teacher.aspx")
            || title.Equals("Add Teacher", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Signup Teacher", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/staff/teachers/new";
            link.Ready = true;
            return;
        }

        if (lower.Contains("staff_info.aspx")
            || title.Equals("Add Staff", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Add Staff Info", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/staff/employees/new";
            link.Ready = true;
            return;
        }

        if (lower.Contains("deactivated_employee_list.aspx")
            || title.Equals("Deactivated Employee List", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/staff/employees/deactivated";
            link.Ready = true;
            return;
        }

        if (lower.Contains("employee_list.aspx")
            || title.Equals("Employee List", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/staff/employees";
            link.Ready = true;
            return;
        }

        if (lower.Contains("active_deactivate_teacher.aspx")
            || title.Equals("Active/Deactivate Teacher", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Manage Teacher", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/staff/teachers/access";
            link.Ready = true;
            return;
        }

        if (lower.Contains("teacher_allocated_subjects.aspx")
            || title.Equals("Teacher Subject Assign", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Subjects Allocated For Teacher", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/staff/teachers/subjects";
            link.Ready = true;
            return;
        }

        if (lower.Contains("employee/id_cards.aspx")
            || lower.Contains("/id_cards.aspx")
            || title.Equals("Employee ID Card", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Employee ID Cards", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/staff/id-cards";
            link.Ready = true;
            return;
        }

        if (lower.Contains("employee_allowance.aspx")
            || title.Equals("Allowance", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/staff/salary/allowance";
            link.Ready = true;
            return;
        }

        if (lower.Contains("employee_deduction.aspx")
            || title.Equals("Deduction", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/staff/salary/deduction";
            link.Ready = true;
            return;
        }

        if (lower.Contains("employee_bonus_and_fine.aspx")
            || title.Equals("Bonus & Fine", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Bonus and Fine", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/staff/salary/bonus-fine";
            link.Ready = true;
            return;
        }

        if (lower.Contains("payorder_monthly.aspx")
            || lower.Contains("setemployee_with_payordername.aspx")
            || title.Equals("Pay Order Monthly", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Employee Monthly Payorder", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/staff/salary/payorder";
            link.Ready = true;
            return;
        }

        if (lower.Contains("salary_sheet.aspx")
            || title.Equals("Salary Sheet", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/staff/salary/sheet";
            link.Ready = true;
            return;
        }

        if (lower.Contains("salary_payment.aspx")
            || title.Equals("Salary Payment", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/staff/salary/payment";
            link.Ready = true;
            return;
        }

        if (lower.Contains("salary_paiddue_report.aspx")
            || title.Equals("Paid & Due Salary", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Salary Paid Due Report", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/staff/salary/paid-due";
            link.Ready = true;
            return;
        }

        if (lower.Contains("create_student_username_password.aspx")
            || title.Equals("Signup / Userid", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Student Login Management", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/student-info/signup";
            link.Ready = true;
            return;
        }

        if (lower.Contains("blocked_unblocked_student_temporarily.aspx")
            || title.Equals("Blocked,Unblocked,Delete", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Blocked Unblocked Student", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/student-info/accounts";
            link.Ready = true;
            return;
        }

        if (lower.Contains("find_students.aspx")
            || lower.Contains("students_list.aspx")
            || lower.Contains("total_student_list.aspx")
            || title.Equals("Student List", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Class Based Student List", StringComparison.OrdinalIgnoreCase)
            || title.Equals("All Student List", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/students";
            link.Ready = true;
            link.Title = "Student List";
            return;
        }

        if (lower.Contains("all_id_cards.aspx")
            || lower.Contains("student_id_cards.aspx")
            || title.Equals("Student ID Cards", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/student-info/id-cards";
            link.Ready = true;
            return;
        }

        if (lower.Contains("change_student_rollno_group_section_shift.aspx")
            || title.Equals("Change Roll No,Group,Section,Shift", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Change Roll No/Group/Section/Shift", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/student-info/placement";
            link.Ready = true;
            return;
        }

        if (lower.Contains("change_student_subjects.aspx")
            || title.Equals("Change Subject", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Change Student's Subjects", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/student-info/subjects";
            link.Ready = true;
            return;
        }

        if (lower.Contains("character_certificate.aspx")
            || title.Equals("All Certificate", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Character Certificate", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/student-info/certificates";
            link.Ready = true;
            return;
        }

        if (lower.Contains("list_of_students.aspx")
            || lower.Contains("change_class_and_subjects.aspx")
            || title.Equals("Class Change In Current Session", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Class Change, In Current Session", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Class Change", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Change Class", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/student-mgmt/class-change";
            link.Ready = true;
            return;
        }

        if (lower.Contains("change_section_shift_group.aspx")
            || title.Equals("Change Section,Shift,Group", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Change Section/Shift/Group", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/student-mgmt/group-section-shift";
            link.Ready = true;
            return;
        }

        if (lower.Contains("studentsubjects.aspx")
            || title.Equals("Update Subjects", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Student Subjects", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/student-mgmt/subjects";
            link.Ready = true;
            return;
        }

        if (lower.Contains("find_student.aspx")
            || lower.Contains("edit_student_information.aspx")
            || title.Equals("Edit Information", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Edit Student Info", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/student-mgmt/edit";
            link.Ready = true;
            return;
        }

        if (lower.Contains("reject_student_from_school.aspx")
            || lower.Contains("print_tc.aspx")
            || title.Equals("T.C", StringComparison.OrdinalIgnoreCase)
            || title.Equals("TC", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Transfer Certificate", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/student-mgmt/tc";
            link.Ready = true;
            return;
        }

        if (title.Equals("Homework", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Home Work", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Subject Homework", StringComparison.OrdinalIgnoreCase)
            || title.Equals("হোমওয়ার্ক", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/student-mgmt/homework";
            link.Ready = true;
            return;
        }

        if (lower.Contains("classbasednotice.aspx")
            || title.Equals("HW/Notice", StringComparison.OrdinalIgnoreCase)
            || title.Equals("HW / Notice", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Class Based Notice", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Notice", StringComparison.OrdinalIgnoreCase)
            || title.Equals("General Notice", StringComparison.OrdinalIgnoreCase)
            || title.Equals("নোটিশ", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/student-mgmt/notice";
            link.Ready = true;
            return;
        }

        if (lower.Contains("admission_new_student.aspx"))
        {
            link.Route = "/students/new";
            link.Ready = true;
            return;
        }

        if (lower.Contains("re_admission/students.aspx")
            || title.Equals("Single Re-Admission", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/admission/re-admission";
            link.Ready = true;
            return;
        }

        if (lower.Contains("multiple_re_admission.aspx")
            || title.Equals("Multiple Re-Admission", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/admission/multiple-re-admission";
            link.Ready = true;
            return;
        }

        if (lower.Contains("online_admission_form.aspx")
            || title.Equals("Print Admission Form", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/admission/print-form";
            link.Ready = true;
            return;
        }

        if (lower.Contains("schedule_assignstudent.aspx")
            || (lower.Contains("attendances/") && title.Equals("RFID Number Input", StringComparison.OrdinalIgnoreCase)))
        {
            link.Route = "/attendance/student/rfid";
            link.Ready = true;
            return;
        }

        if (lower.Contains("students_attendance.aspx")
            || (title.Equals("Manual Attendance", StringComparison.OrdinalIgnoreCase)
                && !lower.Contains("employee")))
        {
            link.Route = "/attendance/student/manual";
            link.Ready = true;
            return;
        }

        if (lower.Contains("attendance_records.aspx")
            || title.Equals("Attendance Records", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/attendance/student/records";
            link.Ready = true;
            return;
        }

        if (lower.Contains("leave_for_student.aspx")
            || (title.Equals("Leave", StringComparison.OrdinalIgnoreCase) && lower.Contains("attendances/")))
        {
            link.Route = "/attendance/student/leave";
            link.Ready = true;
            return;
        }

        if (lower.Contains("attendance_fine_generate.aspx")
            || title.Equals("Attendance Fine Generate", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/attendance/student/fine";
            link.Ready = true;
            return;
        }

        if (lower.Contains("employee/attendance_schedule.aspx")
            || (lower.Contains("employee/") && title.Equals("RFID Number Input", StringComparison.OrdinalIgnoreCase)))
        {
            link.Route = "/attendance/employee/rfid";
            link.Ready = true;
            return;
        }

        if (lower.Contains("employee_leave.aspx")
            || (lower.Contains("employee/") && title.Equals("Leave", StringComparison.OrdinalIgnoreCase)))
        {
            link.Route = "/attendance/employee/leave";
            link.Ready = true;
            return;
        }

        if (lower.Contains("employee_attendance_record.aspx")
            || title.Equals("Attendance Record", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/attendance/employee/records";
            link.Ready = true;
            return;
        }

        if (lower.Contains("employee_attendance.aspx")
            || (lower.Contains("employee/") && title.Equals("Manual Attendance", StringComparison.OrdinalIgnoreCase)))
        {
            link.Route = "/attendance/employee/manual";
            link.Ready = true;
            return;
        }

        if (lower.Contains("absence_fee_manage.aspx")
            || title.Equals("Create Attendance Schedule", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Attendance Schedule", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/attendance/schedule";
            link.Ready = true;
            return;
        }

        if (lower.Contains("attendance_settings.aspx")
            || title.Equals("Attendance Settings", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/attendance/settings";
            link.Ready = true;
            return;
        }

        if (lower.Contains("leave_report.aspx")
            || title.Equals("Leave Report", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/attendance/leave-report";
            link.Ready = true;
            return;
        }

        if (lower.Contains("create_payment_roles.aspx")
            || title.Equals("Add Payment Roles", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Add Payment Role", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/accounts/roles";
            link.Ready = true;
            return;
        }

        if (lower.Contains("assign_pay_role_multi_class.aspx")
            || title.Equals("Assign Pay Role Multi Class", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Assign Payment Role By Multi Class", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/accounts/assign-roles-multi";
            link.Ready = true;
            return;
        }

        if (lower.Contains("assign_payment_roles.aspx")
            || title.Equals("Assign Payment Roles", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/accounts/assign-roles";
            link.Ready = true;
            return;
        }

        if (lower.Contains("remove_pay_order.aspx")
            || title.Equals("Remove Pay order", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Remove Pay Order", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/accounts/remove-pay-order";
            link.Ready = true;
            return;
        }

        if (lower.Contains("pay_order.aspx")
            || title.Equals("Pay Order", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/accounts/pay-order";
            link.Ready = true;
            return;
        }

        if (lower.Contains("change_payorder_date.aspx")
            || title.Equals("Change Pay order Date", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Change Payorder Date", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/accounts/change-date";
            link.Ready = true;
            return;
        }

        if (lower.Contains("payment_check_by_money_receipt.aspx")
            || title.Equals("Money Receipt Check", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/accounts/receipt-check";
            link.Ready = true;
            return;
        }

        if (lower.Contains("deposit_withdraw.aspx")
            || title.Equals("Account Management", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/accounts/cash";
            link.Ready = true;
            return;
        }

        if (lower.Contains("unpaid_money_receipt.aspx")
            || title.Equals("Unpaid Money Receipt", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/accounts/unpaid-receipt";
            link.Ready = true;
            return;
        }

        if (lower.Contains("payment_collection_by_date.aspx")
            || title.Equals("Payment Collection By Date", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/accounts/collect-by-date";
            link.Ready = true;
            return;
        }

        if (lower.Contains("payment_collection.aspx")
            || title.Equals("Payment Collection", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/accounts/collect";
            link.Ready = true;
            return;
        }

        if (lower.Contains("payment_concession_all.aspx")
            || title.Equals("Fee Concession", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/accounts/concession";
            link.Ready = true;
            return;
        }

        if (lower.Contains("others_payment.aspx")
            || title.Equals("Others Income", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Other Income", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/accounts/others";
            link.Ready = true;
            return;
        }

        if (lower.Contains("edit_expense.aspx")
            || title.Equals("Edit Expense", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/accounts/expense-edit";
            link.Ready = true;
            return;
        }

        if (lower.Contains("/expense/expense.aspx")
            || title.Equals("Expense", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Expenditure", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/accounts/expense";
            link.Ready = true;
            return;
        }

        if (lower.Contains("userwise_account_report.aspx")
            || title.Equals("Income Expense Summary by user", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/accounts/reports/user-summary";
            link.Ready = true;
            return;
        }

        if (lower.Contains("final_reports.aspx")
            || title.Equals("Accounts Summary", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/accounts/reports/summary";
            link.Ready = true;
            return;
        }

        if (lower.Contains("payment_category_wise_report.aspx")
            || title.Equals("Month Based Report", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/accounts/reports/month";
            link.Ready = true;
            return;
        }

        if (lower.Contains("reports/income.aspx")
            || title.Equals("Income Report", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Income Details", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/accounts/reports/income";
            link.Ready = true;
            return;
        }

        if (lower.Contains("reports/expense.aspx")
            || title.Equals("Expense Report", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Expense Details", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/accounts/reports/expense-report";
            link.Ready = true;
            return;
        }

        if (lower.Contains("present_due.aspx")
            || title.Equals("Current Due", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Current Dues", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/accounts/reports/current-due";
            link.Ready = true;
            return;
        }

        if (lower.Contains("reports/net.aspx")
            || title.Equals("Income Expense Net", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Income & Expense Details", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/accounts/reports/net";
            link.Ready = true;
            return;
        }

        if (lower.Contains("sessionpayorderreport.aspx")
            || title.Equals("Class Based Report", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Class based payorder report", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/accounts/reports/session/class";
            link.Ready = true;
            return;
        }

        if (title.Equals("Session Based Report", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/accounts/reports/session";
            link.Ready = true;
            return;
        }

        if ((lower.Contains("payorderreport.aspx") && !lower.Contains("sessionpayorder"))
            || title.Equals("Payorder Report", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/accounts/reports/payorder";
            link.Ready = true;
            return;
        }

        if (lower.Contains("session_paid_report.aspx")
            || title.Equals("Paid Report", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Session based Paid", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/accounts/reports/session/paid";
            link.Ready = true;
            return;
        }

        if (lower.Contains("session_due_report.aspx")
            || title.Equals("Due Report", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Session based Due", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/accounts/reports/session/due";
            link.Ready = true;
            return;
        }

        if (lower.Contains("paidreport.aspx")
            || title.Equals("Student Paid Details", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/accounts/reports/paid";
            link.Ready = true;
            return;
        }

        if (lower.Contains("useraccount.aspx")
            || title.Equals("My Accounts", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Accounts details by user", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/accounts/reports/my-accounts";
            link.Ready = true;
            return;
        }

        if (lower.Contains("accountdetails.aspx")
            || title.Equals("Account Details", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Account Summary", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/accounts/reports/account-details";
            link.Ready = true;
            return;
        }

        if (lower.Contains("account_log.aspx")
            || title.Equals("Accounts Log", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/accounts/reports/log";
            link.Ready = true;
            return;
        }

        if (lower.Contains("session_stu_report.aspx")
            || title.Equals("Student Based Report", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Student based payorder", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/accounts/reports/session/students";
            link.Ready = true;
            return;
        }

        if (lower.Contains("concession_report.aspx")
            || title.Equals("Concession Report", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Concession report", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/accounts/reports/session/concession";
            link.Ready = true;
            return;
        }

        if (lower.Contains("paid_and_due_report.aspx")
            || title.Equals("Paid & Due Report", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Paid And Due Report", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/accounts/reports/session/paid-due";
            link.Ready = true;
            return;
        }

        if (lower.Contains("create_edit_delete_exam_role.aspx")
            || title.Equals("Add Sub-Exam", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Sub-Exam Name", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/exam/sub-exams";
            link.Ready = true;
            return;
        }

        if (lower.Contains("create_edit_delete_exam.aspx")
            || title.Equals("Add Exam", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Exam Name", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/exam/names";
            link.Ready = true;
            return;
        }

        if (lower.Contains("create_edit_delete_grading_system.aspx")
            || title.Equals("Grading System", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/exam/grading";
            link.Ready = true;
            return;
        }

        if (lower.Contains("passmark_change.aspx")
            || title.Equals("Change Pass Marks", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Pass Marks Change", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/exam/pass-marks";
            link.Ready = true;
            return;
        }

        if (lower.Contains("marks_distribution.aspx")
            || title.Equals("Marks Distribution", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Exam Marks Distribution", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/exam/distribution";
            link.Ready = true;
            return;
        }

        if (lower.Contains("marks_collect_paper.aspx")
            || title.Equals("Marks Collect Paper", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/exam/collect-paper";
            link.Ready = true;
            return;
        }

        if (lower.Contains("input_exam_marks.aspx")
            || title.Equals("Input Exam Marks", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/exam/input";
            link.Ready = true;
            return;
        }

        if (lower.Contains("input_markcheck.aspx")
            || title.Equals("Inputted Marks Check", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Inputted Exam Marks Check", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/exam/marks-check";
            link.Ready = true;
            return;
        }

        if (lower.Contains("exam_publish_settings.aspx")
            || title.Equals("Exam Control", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/exam/control";
            link.Ready = true;
            return;
        }

        if (lower.Contains("cumulative_setting.aspx")
            || title.Equals("Publish Cumulative Result", StringComparison.OrdinalIgnoreCase)
            || (title.Equals("Publish Result", StringComparison.OrdinalIgnoreCase) && lower.Contains("cumulative")))
        {
            link.Route = "/exam/cumulative-publish";
            link.Ready = true;
            return;
        }

        if (lower.Contains("cumulative_result.aspx")
            || title.Equals("Cumulative Result Card", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/exam/cumulative-result";
            link.Ready = true;
            return;
        }

        if (lower.Contains("cumulative_position.aspx")
            || title.Equals("Cumulative Merit Position", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Cumulative Position", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/exam/cumulative-merit";
            link.Ready = true;
            return;
        }

        if (title.Equals("Cumulative Exam", StringComparison.OrdinalIgnoreCase)
            && !lower.Contains("exam_publish_settings.aspx")
            && !lower.Contains("/student/"))
        {
            link.Route = "/exam/cumulative";
            link.Ready = true;
            return;
        }

        if (lower.Contains("publish_result.aspx")
            || title.Equals("Publish Result", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/exam/publish";
            link.Ready = true;
            return;
        }

        if (lower.Contains("individual_result_for_class.aspx")
            || title.Equals("Result Card", StringComparison.OrdinalIgnoreCase)
            || title.Equals("English Result Card", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/exam/result-card";
            link.Ready = true;
            return;
        }

        if (lower.Contains("examposition_subject.aspx")
            || title.Equals("Merit List of Subject", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Subject Merit List", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/exam/merit-subject";
            link.Ready = true;
            return;
        }

        if (lower.Contains("examposition.aspx")
            || title.Equals("Merit List", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Exam Position", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/exam/merit";
            link.Ready = true;
            return;
        }

        if (lower.Contains("allclasstopmeritbangla.aspx")
            || title.Equals("All Class Top Merit", StringComparison.OrdinalIgnoreCase)
            || title.Contains("সেরাদের তালিকা", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/exam/merit-top";
            link.Title = "All Class Top Merit";
            link.Ready = true;
            return;
        }

        if (lower.Contains("banglaresult.aspx")
            || lower.Contains("exmampositionbangla.aspx")
            || title.Contains("result card (bangla)", StringComparison.OrdinalIgnoreCase)
            || title.Contains("merit list (madrasa)", StringComparison.OrdinalIgnoreCase)
            || title.Equals("বাংলা রেজাল্ট কার্ড", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/exam/merit-madrasa";
            link.Title = "Merit List (Madrasa)";
            link.Ready = true;
            return;
        }

        if (lower.Contains("analytical_smart_result.aspx")
            || title.Equals("Analytical Result", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Analytical Smart Result", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/exam/analytical";
            link.Ready = true;
            return;
        }

        if (lower.Contains("delete_exam_and_result.aspx")
            || title.Equals("Delete Result", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Delete Exam & Result", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/exam/delete-result";
            link.Ready = true;
            return;
        }

        if (lower.Contains("seatplan")
            || title.Equals("Seat Plan", StringComparison.OrdinalIgnoreCase)
            || title.Equals("সিট প্ল্যান", StringComparison.OrdinalIgnoreCase)
            || title.Equals("আসন বিন্যাস", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/exam/seat-plan";
            link.Ready = true;
            return;
        }

        if (lower.Contains("admit_card")
            || lower.Contains("admitcard")
            || title.Equals("Admit Card", StringComparison.OrdinalIgnoreCase)
            || title.Equals("অ্যাডমিট কার্ড", StringComparison.OrdinalIgnoreCase)
            || title.Equals("প্রবেশপত্র", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/exam/admit-card";
            link.Ready = true;
            return;
        }

        if (title.Equals("Exam Setting", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/exam/setting";
            link.Ready = true;
            return;
        }

        if (lower.Contains("send_sms.aspx") && !lower.Contains("others")
            || title.Equals("Send SMS", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/sms/send";
            link.Ready = true;
            return;
        }

        if (lower.Contains("sms_template.aspx")
            || title.Equals("SMS Template Management", StringComparison.OrdinalIgnoreCase)
            || title.Equals("SMS Template", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/sms/templates";
            link.Ready = true;
            return;
        }

        if (lower.Contains("send_sms_to_others.aspx")
            || title.Equals("Send SMS From Contact List", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Send SMS to Others", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/sms/contacts";
            link.Ready = true;
            return;
        }

        if (lower.Contains("sent_sms_records.aspx")
            || title.Equals("SMS Sent Records", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Sent SMS Records", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/sms/records";
            link.Ready = true;
            return;
        }

        if (lower.Contains("sms_recharge.aspx")
            || title.Equals("SMS Recharge", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/sms/recharge";
            link.Ready = true;
            return;
        }

        if (lower.Contains("create_routines_for_classes.aspx")
            || title.Equals("Create Routine", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/routine/create";
            link.Ready = true;
            return;
        }

        if (lower.Contains("assign_teacher_and_subject")
            || title.Equals("Assign Routine", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Assign Teacher", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/routine/assign";
            link.Ready = true;
            return;
        }

        if (lower.Contains("modify_routine.aspx")
            || title.Equals("Edit Routine", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Modify Routine", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/routine/edit";
            link.Ready = true;
            return;
        }

        if (lower.Contains("class_routine.aspx")
            || title.Equals("Class Routine", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/routine/class";
            link.Ready = true;
            return;
        }

        if (lower.Contains("exam_routine_bangla.aspx")
            || title.Contains("পরীক্ষার রুটিন", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Exam Routine Bangla", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/routine/exam";
            link.Ready = true;
            return;
        }

        if (lower.Contains("exam_routine.aspx")
            || title.Equals("Exam Routine", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/routine/exam";
            link.Ready = true;
            return;
        }

        if (lower.Contains("memberadd.aspx")
            || title.Equals("Add Member", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/committee/members";
            link.Ready = true;
            return;
        }

        if (lower.Contains("donationcategory.aspx")
            || title.Equals("Add Donation Category", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Donation Category", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/committee/categories";
            link.Ready = true;
            return;
        }

        if (lower.Contains("donationadd.aspx")
            || title.Equals("Add Donation", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/committee/donation-add";
            link.Ready = true;
            return;
        }

        if (lower.Contains("donations.aspx")
            || title.Equals("Donations", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/committee/donations";
            link.Ready = true;
            return;
        }

        if (lower.Contains("create_donor_username_password.aspx")
            || title.Equals("Donor Login Management", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/committee/donor-login";
            link.Ready = true;
            return;
        }

        if (lower.Contains("donor_present_due.aspx")
            || title.Equals("Donor Present Due List", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/committee/donor-due";
            link.Ready = true;
            return;
        }

        if (lower.Contains("donationbulkedit.aspx")
            || title.Equals("Bulk Pay Order Edit", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/committee/donation-bulk-edit";
            link.Ready = true;
            return;
        }

        if (lower.Contains("donationpayorder.aspx")
            || title.Equals("Bulk Pay Order", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/committee/donation-pay-order";
            link.Ready = true;
            return;
        }

        if (lower.Contains("donationcollect.aspx")
            || title.Equals("Collect Donation", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Donation Collect", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/committee/collect";
            link.Ready = true;
            return;
        }

        if (lower.Contains("paymentrecord.aspx")
            || title.Equals("Payment Record", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/committee/payments";
            link.Ready = true;
            return;
        }

        if (lower.Contains("unpaidreceipt.aspx")
            || title.Equals("Unpaid Receipt", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Unpaid Money Receipt", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/committee/unpaid";
            link.Ready = true;
            return;
        }

        if (lower.Contains("due_invoice.aspx")
            || title.Equals("Due Invoice", StringComparison.OrdinalIgnoreCase)
            || title.Equals("SIKKHALOY INVOICE", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/invoice/due";
            link.Ready = true;
            return;
        }

        if (lower.Contains("invoice_list.aspx")
            || lower.Contains("paid_receipt.aspx")
            || title.Equals("Paid Invoice", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Paid Invoice List", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/invoice/paid";
            link.Ready = true;
            return;
        }

        if (lower.Contains("inventory/suppliers")
            || lower.Contains("inventory/supplier-pay")
            || title.Equals("Supplier", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Suppliers", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Supplier Payment", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Supplier Payments", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/inventory/suppliers";
            link.Ready = true;
            return;
        }

        if (lower.Contains("inventory/items")
            || title.Equals("Item Add", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Add Item", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/inventory/items";
            link.Ready = true;
            return;
        }

        if (lower.Contains("inventory/purchase-report")
            || title.Equals("Purchase Report", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/inventory/purchase-report";
            link.Ready = true;
            return;
        }

        if (lower.Contains("inventory/purchase")
            || title.Equals("Purchase", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/inventory/purchase";
            link.Ready = true;
            return;
        }

        if (lower.Contains("inventory/sale-report")
            || title.Equals("Sale Report", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/inventory/sale-report";
            link.Ready = true;
            return;
        }

        if (lower.Contains("inventory/sale")
            || title.Equals("Sale", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/inventory/sale";
            link.Ready = true;
            return;
        }

        if (lower.Contains("inventory/stock")
            || title.Equals("Stock Report", StringComparison.OrdinalIgnoreCase))
        {
            link.Route = "/inventory/stock";
            link.Ready = true;
            return;
        }

        link.Route = $"/coming-soon/{link.LinkID}";
        link.Ready = false;
    }

    public static void Deduplicate(MenuTreeDto tree)
    {
        tree.Categories ??= [];
        foreach (var category in tree.Categories)
        {
            category.Links ??= [];
            category.Subs ??= [];
            category.Links.RemoveAll(IsTemporarilyHidden);
            EnsureInputExamMarks(category.Links);
            Deduplicate(category.Links);
            PutAssignBeforeSession(category.Links);
            category.Subs.RemoveAll(IsTemporarilyHiddenSub);
            foreach (var sub in category.Subs)
            {
                sub.Links ??= [];
                sub.Links.RemoveAll(IsTemporarilyHidden);
                EnsureInputExamMarks(sub.Links);
                Deduplicate(sub.Links);
                PutAssignBeforeSession(sub.Links);
            }

            category.Subs.RemoveAll(sub => sub.Links.Count == 0);
        }

        EnsureInventory(tree);
        EnsureAttendanceGuideline(tree);
        EnsureGuardianContact(tree);
        EnsureAiBilling(tree);
        EnsureStudentReports(tree);
        EnsureSubjectHomework(tree);
        EnsureHomeworkRanking(tree);
        EnsureDailyAmalReport(tree);
        EnsureUserAccountsSummary(tree);
        EnsureSyncConflicts(tree);
        EnsurePushNotification(tree);
        GroupFaceAttendance(tree);
        OrderTailCategories(tree);
    }

    /// <summary>Name of the sub category (menu group) that holds the face attendance pages inside "Attendances".</summary>
    public const string FaceAttendanceSub = "Face Attendance";
    private const int FaceAttendanceSubId = -9801;

    private static readonly string[] FaceAttendanceRoutes =
    [
        "/attendance/face-settings",
        "/attendance/face-enroll",
        "/attendance/face-devices",
        "/attendance/face-review",
        "/attendance/qr-scan",
        "/attendance/qr-settings",
        "/attendance/qr-cards"
    ];

    /// <summary>
    /// Groups the 4 face attendance admin pages into one sub category "Face Attendance" of the category they are in
    /// (Attendances), like "Student" and "Employee". The register script puts them there in the database; this does
    /// the same in code, so the sidebar looks right before the script has run (the pages are flat in Attendances) and
    /// on a cached menu. Pages already in that sub category are left alone; nothing is added that was not in the tree.
    /// </summary>
    private static void GroupFaceAttendance(MenuTreeDto tree)
    {
        bool IsFace(MenuLinkDto link) => FaceAttendanceRoutes.Any(route => RouteIs(link, route));

        var home = tree.Categories.FirstOrDefault(category =>
            (category.Links ?? []).Any(IsFace)
            || (category.Subs ?? []).Any(sub => !NameIs(sub.Name, FaceAttendanceSub) && (sub.Links ?? []).Any(IsFace)));
        if (home is null)
            return;

        var moved = new List<MenuLinkDto>();
        foreach (var links in (home.Subs ?? []).Where(sub => !NameIs(sub.Name, FaceAttendanceSub)).Select(sub => sub.Links).Prepend(home.Links))
        {
            moved.AddRange(links.Where(IsFace));
            links.RemoveAll(link => IsFace(link));
        }
        home.Subs.RemoveAll(sub => sub.Links.Count == 0);

        var group = home.Subs.FirstOrDefault(sub => NameIs(sub.Name, FaceAttendanceSub));
        if (group is null)
        {
            group = new MenuSubDto
            {
                SubCategoryID = FaceAttendanceSubId,
                Name = FaceAttendanceSub,
                Sort = home.Subs.Count == 0 ? 1 : home.Subs.Max(sub => sub.Sort) + 1
            };
            home.Subs.Add(group);
        }

        foreach (var link in moved)
        {
            if (!group.Links.Any(existing => RouteIs(existing, link.Route)))
                group.Links.Add(link);
        }

        var order = FaceAttendanceRoutes.ToList();
        group.Links = group.Links
            .OrderBy(link => order.FindIndex(route => RouteIs(link, route)))
            .ToList();
    }

    public const string InventoryCategory = "Inventory";
    public const string InvoiceCategory = "SIKKHALOY INVOICE";

    /// <summary>
    /// Fixed bottom of the sidebar, whatever Link_Category.Ascending says (same for Admin / Sub-Admin, Web / desktop,
    /// fresh or cached menu): ... Committee, Inventory, [Complaints &amp; suggestions - static link in SidebarMenu],
    /// SIKKHALOY INVOICE. Inventory goes right after Committee (else after Routines, else just before the invoice
    /// group); the invoice group is always last.
    /// </summary>
    private static void OrderTailCategories(MenuTreeDto tree)
    {
        var cats = tree.Categories;
        var invoice = cats.FirstOrDefault(c => NameIs(c.Name, InvoiceCategory));
        if (invoice is not null)
        {
            cats.Remove(invoice);
            cats.Add(invoice);
        }

        var inventory = cats.FirstOrDefault(c => NameIs(c.Name, InventoryCategory));
        if (inventory is null)
            return;
        cats.Remove(inventory);
        var at = cats.FindIndex(c => NameIs(c.Name, "Committee"));
        if (at < 0)
            at = cats.FindIndex(c => NameIs(c.Name, "Routines"));
        if (at >= 0)
            cats.Insert(at + 1, inventory);
        else if (invoice is not null)
            cats.Insert(cats.IndexOf(invoice), inventory);
        else
            cats.Add(inventory);
    }

    /// <summary>Groups the sidebar draws below the static "Complaints &amp; suggestions" link (the invoice group).</summary>
    public static bool IsBelowFeedback(MenuCategoryDto category) => NameIs(category.Name, InvoiceCategory);

    public const string UserAccountsSummaryRoute = "/accounts/reports/user-summary";
    private const int UserAccountsSummaryLinkId = -9701;

    /// <summary>
    /// Hybrid page "Income Expense Summary by user" (V2 UserWise_Account_Report.aspx, only linked from Accounts Summary /
    /// Income Expense Net there, no Link_Pages row): added right after "Accounts Summary" (Accounts › All Session Report)
    /// for every user who sees Accounts Summary, so the same people get it, sub-admins pass MainLayout's per-page check
    /// and the AI assistant can open it.
    /// </summary>
    public const string SyncConflictsRoute = "/accounts/sync-conflicts";
    private const int SyncConflictsLinkId = -9702;

    /// <summary>
    /// Hybrid-only page "Sync Conflicts": offline receipts the server refused (e.g. already paid online). Right after
    /// Payment Collection (else Collect by date, else Accounts Summary), so collectors and accounts users holding one
    /// of those pages see it; being in the tree lets them pass MainLayout's per-page check.
    /// </summary>
    private static void EnsureSyncConflicts(MenuTreeDto tree)
    {
        var lists = tree.Categories
            .SelectMany(c => (c.Subs ?? []).Select(s => s.Links ?? []).Prepend(c.Links ?? []))
            .ToList();
        if (tree.IsRegistered(SyncConflictsRoute)
            || lists.Any(links => links.Any(link => RouteIs(link, SyncConflictsRoute))))
            return;
        foreach (var anchor in new[] { "/accounts/collect", "/accounts/collect-by-date", "/accounts/reports/summary" })
        {
            var target = lists.FirstOrDefault(links => links.Any(link => RouteIs(link, anchor)));
            if (target is null)
                continue;
            var at = target.FindIndex(link => RouteIs(link, anchor));
            target.Insert(at + 1, Link(SyncConflictsLinkId, "Sync Conflicts", SyncConflictsRoute));
            return;
        }
    }

    private static void EnsureUserAccountsSummary(MenuTreeDto tree)
    {
        var lists = tree.Categories
            .SelectMany(c => (c.Subs ?? []).Select(s => s.Links ?? []).Prepend(c.Links ?? []))
            .ToList();
        if (tree.IsRegistered(UserAccountsSummaryRoute)
            || lists.Any(links => links.Any(link => RouteIs(link, UserAccountsSummaryRoute))))
            return;
        var target = lists.FirstOrDefault(links => links.Any(link => RouteIs(link, "/accounts/reports/summary")));
        if (target is null)
            return;
        var at = target.FindIndex(link => RouteIs(link, "/accounts/reports/summary"));
        target.Insert(at + 1, Link(UserAccountsSummaryLinkId, "Income Expense Summary by user", UserAccountsSummaryRoute));
    }

    public const string StudentReportsRoute = "/students/reports";
    private const int StudentReportsLinkId = -9601;
    public const string SubjectHomeworkRoute = "/student-mgmt/homework";
    private const int SubjectHomeworkLinkId = -9604;
    public const string HomeworkRankingRoute = "/student-mgmt/ranking";
    private const string HomeworkRankingLegacyRoute = "/students/ranking";
    private const int HomeworkRankingLinkId = -9602;
    public const string DailyAmalReportRoute = "/student-mgmt/daily-amal";
    private const int DailyAmalReportLinkId = -9603;

    /// <summary>
    /// Hybrid-only page "Student Reports" (শিক্ষার্থীর রিপোর্ট, dbo.Student_Fault; before only a tab on the student
    /// details page): the LAST item of the "Student Management" menu group for every user who sees that group
    /// (else after "Student List"). Being in the tree lets sub-admins pass MainLayout's per-page check and the
    /// AI assistant find / open the page.
    /// </summary>
    private static void EnsureStudentReports(MenuTreeDto tree)
    {
        var lists = tree.Categories
            .SelectMany(c => (c.Subs ?? []).Select(s => s.Links ?? []).Prepend(c.Links ?? []))
            .ToList();
        if (tree.IsRegistered(StudentReportsRoute)
            || lists.Any(links => links.Any(link => RouteIs(link, StudentReportsRoute))))
            return;

        var link = Link(StudentReportsLinkId, "Student Reports", StudentReportsRoute);
        List<MenuLinkDto>? target = null;
        var cat = tree.Categories.FirstOrDefault(c => NameIs(c.Name, "Student Management"));
        if (cat is not null)
        {
            target = cat.Links is { Count: > 0 }
                ? cat.Links
                : (cat.Subs ?? []).LastOrDefault(s => s.Links is { Count: > 0 })?.Links;
        }
        target ??= tree.Categories
            .SelectMany(c => c.Subs ?? [])
            .FirstOrDefault(s => NameIs(s.Name, "Student Management") && s.Links is { Count: > 0 })?.Links;
        target ??= lists.FirstOrDefault(links => links.Any(x =>
            (x.Route ?? "").Trim().StartsWith("/student-mgmt/", StringComparison.OrdinalIgnoreCase)));
        if (target is not null)
        {
            target.Add(link);
            return;
        }

        var list = lists.FirstOrDefault(links => links.Any(x => RouteIs(x, "/students")));
        if (list is null)
            return;
        list.Insert(list.FindIndex(x => RouteIs(x, "/students")) + 1, link);
    }

    private static void EnsureSubjectHomework(MenuTreeDto tree)
    {
        var lists = tree.Categories
            .SelectMany(c => (c.Subs ?? []).Select(s => s.Links ?? []).Prepend(c.Links ?? []))
            .ToList();
        // Old combined menu title -> notice-only label ("Notice"), whether or not the separate Homework link exists.
        foreach (var links in lists)
        {
            foreach (var row in links.Where(x => RouteIs(x, "/student-mgmt/notice")))
            {
                if (string.Equals(row.Title?.Trim(), "HW/Notice", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(row.Title?.Trim(), "HW / Notice", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(row.Title?.Trim(), "হোমওয়ার্ক/নোটিশ", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(row.Title?.Trim(), "হোমওয়ার্ক / নোটিশ", StringComparison.OrdinalIgnoreCase))
                    row.Title = "Notice";
            }
        }
        if (tree.IsRegistered(SubjectHomeworkRoute)
            || lists.Any(links => links.Any(link => RouteIs(link, SubjectHomeworkRoute))))
            return;
        var link = Link(SubjectHomeworkLinkId, "Homework", SubjectHomeworkRoute);
        var target = lists.FirstOrDefault(links => links.Any(x => RouteIs(x, "/student-mgmt/notice")));
        if (target is null)
            return;
        var at = target.FindIndex(x => RouteIs(x, "/student-mgmt/notice"));
        target.Insert(at + 1, link);
    }

    private static void EnsureHomeworkRanking(MenuTreeDto tree)
    {
        var lists = tree.Categories
            .SelectMany(c => (c.Subs ?? []).Select(s => s.Links ?? []).Prepend(c.Links ?? []))
            .ToList();

        // Upgrade cached legacy /students/ranking rows, then keep a single ranking link.
        foreach (var links in lists)
        {
            foreach (var row in links.Where(IsHomeworkRankingLink))
            {
                row.Title = "Homework Ranking";
                row.Route = HomeworkRankingRoute;
                row.PageUrl = HomeworkRankingRoute;
                row.Ready = true;
            }

            var keep = true;
            for (var i = 0; i < links.Count;)
            {
                if (!IsHomeworkRankingLink(links[i]))
                {
                    i++;
                    continue;
                }

                if (keep)
                {
                    keep = false;
                    i++;
                    continue;
                }

                links.RemoveAt(i);
            }
        }

        if (tree.IsRegistered(HomeworkRankingRoute)
            || lists.Any(links => links.Any(IsHomeworkRankingLink)))
            return;
        var link = Link(HomeworkRankingLinkId, "Homework Ranking", HomeworkRankingRoute);
        var target = lists.FirstOrDefault(links => links.Any(x => RouteIs(x, SubjectHomeworkRoute) || RouteIs(x, StudentReportsRoute) || RouteIs(x, "/student-mgmt/notice")));
        if (target is null)
            return;
        var at = target.FindIndex(x => RouteIs(x, SubjectHomeworkRoute));
        if (at < 0)
            at = target.FindIndex(x => RouteIs(x, StudentReportsRoute));
        if (at < 0)
            at = target.FindIndex(x => RouteIs(x, "/student-mgmt/notice"));
        target.Insert(at + 1, link);
    }

    private static bool IsHomeworkRankingLink(MenuLinkDto link) =>
        RouteIs(link, HomeworkRankingRoute)
        || RouteIs(link, HomeworkRankingLegacyRoute)
        || link.LinkID == HomeworkRankingLinkId
        || string.Equals((link.Title ?? "").Trim(), "Homework Ranking", StringComparison.OrdinalIgnoreCase);

    private static void EnsureDailyAmalReport(MenuTreeDto tree)
    {
        var lists = tree.Categories
            .SelectMany(c => (c.Subs ?? []).Select(s => s.Links ?? []).Prepend(c.Links ?? []))
            .ToList();
        if (tree.IsRegistered(DailyAmalReportRoute)
            || lists.Any(links => links.Any(link => RouteIs(link, DailyAmalReportRoute))))
            return;
        var link = Link(DailyAmalReportLinkId, "Daily Amal Report", DailyAmalReportRoute);
        var target = lists.FirstOrDefault(links => links.Any(x => RouteIs(x, HomeworkRankingRoute) || RouteIs(x, "/student-mgmt/notice")));
        if (target is null)
            return;
        var at = target.FindIndex(x => RouteIs(x, HomeworkRankingRoute));
        if (at < 0)
            at = target.FindIndex(x => RouteIs(x, "/student-mgmt/notice"));
        target.Insert(at + 1, link);
    }

    public const string PushNotificationRoute = "/sms/push";
    private const int PushNotificationLinkId = -9503;

    /// <summary>
    /// Hybrid-only page "Push Notification" (free Web Push to guardians / teachers, /sms/push): right after "Send SMS"
    /// for every user who can send SMS, until it is registered in Link_Pages (Hybrid_Pages_Register.sql).
    /// </summary>
    private static void EnsurePushNotification(MenuTreeDto tree)
    {
        var lists = tree.Categories
            .SelectMany(c => (c.Subs ?? []).Select(s => s.Links ?? []).Prepend(c.Links ?? []))
            .ToList();
        if (tree.IsRegistered(PushNotificationRoute)
            || lists.Any(links => links.Any(link => RouteIs(link, PushNotificationRoute))))
            return;
        var target = lists.FirstOrDefault(links => links.Any(link => RouteIs(link, "/sms/send")));
        if (target is null)
            return;
        var at = target.FindIndex(link => RouteIs(link, "/sms/send"));
        target.Insert(at + 1, Link(PushNotificationLinkId, "Push Notification", PushNotificationRoute));
    }

    private const string AiBillingRoute = "/ai/billing";

    /// <summary>
    /// Hybrid-only page "AI Balance &amp; Packs" (LinkID -9501): added right after "SMS Recharge" for every user who
    /// can recharge SMS, so the same people can buy AI credit packs (and sub-admins pass the per-page check).
    /// </summary>
    private static void EnsureAiBilling(MenuTreeDto tree)
    {
        var lists = tree.Categories
            .SelectMany(c => (c.Subs ?? []).Select(s => s.Links ?? []).Prepend(c.Links ?? []))
            .ToList();
        if (tree.IsRegistered(AiBillingRoute)
            || lists.Any(links => links.Any(link => RouteIs(link, AiBillingRoute))))
            return;
        var target = lists.FirstOrDefault(links => links.Any(link => RouteIs(link, "/sms/recharge")));
        if (target is null)
            return;
        var at = target.FindIndex(link => RouteIs(link, "/sms/recharge"));
        target.Insert(at + 1, Link(-9501, "AI Balance & Packs", AiBillingRoute));
    }

    private const string GuardianContactRoute = "/student-info/guardian-contact";

    /// <summary>
    /// Hybrid-only page "Guardian Contact" (অভিভাবকের সাথে যোগাযোগ, no legacy .aspx menu row): added right
    /// after "Student List" for every user who sees the student list (else after "Send SMS"), so it
    /// follows the existing per-page access and lets sub-admins pass MainLayout's page check.
    /// </summary>
    private static void EnsureGuardianContact(MenuTreeDto tree)
    {
        var lists = tree.Categories
            .SelectMany(c => (c.Subs ?? []).Select(s => s.Links ?? []).Prepend(c.Links ?? []))
            .ToList();
        if (tree.IsRegistered(GuardianContactRoute)
            || lists.Any(links => links.Any(link => RouteIs(link, GuardianContactRoute))))
            return;

        foreach (var anchor in new[] { "/students", "/sms/send" })
        {
            var target = lists.FirstOrDefault(links => links.Any(link => RouteIs(link, anchor)));
            if (target is null)
                continue;
            var at = target.FindIndex(link => RouteIs(link, anchor));
            target.Insert(at + 1, Link(-9401, "Guardian Contact", GuardianContactRoute));
            return;
        }
    }

    private const string AttendanceGuidelineRoute = "/attendance/guideline";
    private const int AttendanceGuidelineLinkId = -9301;

    /// <summary>
    /// Hybrid-only page (no legacy .aspx menu row): add "Punch Guideline" right after the student
    /// attendance links (Attendances > Student) for every user who already sees those links.
    /// Being in the tree also lets sub-admins pass MainLayout's per-page access check.
    /// </summary>
    private static void EnsureAttendanceGuideline(MenuTreeDto tree)
    {
        var lists = tree.Categories
            .SelectMany(c => (c.Subs ?? []).Select(s => s.Links ?? []).Prepend(c.Links ?? []))
            .ToList();
        // drop a stale copy of this injected link that lost its route (old "/coming-soon/-9301" duplicate)
        foreach (var links in lists)
            links.RemoveAll(link => link.LinkID == AttendanceGuidelineLinkId && !RouteIs(link, AttendanceGuidelineRoute));
        if (tree.IsRegistered(AttendanceGuidelineRoute)
            || lists.Any(links => links.Any(link => RouteIs(link, AttendanceGuidelineRoute))))
            return;

        var target = lists.FirstOrDefault(links => links.Any(IsStudentAttendanceLink));
        if (target is null)
            return;

        var at = target.FindLastIndex(IsStudentAttendanceLink);
        target.Insert(at + 1, Link(AttendanceGuidelineLinkId, "Punch Guideline", AttendanceGuidelineRoute));
    }

    private static bool IsStudentAttendanceLink(MenuLinkDto link) =>
        (link.Route ?? "").Trim().StartsWith("/attendance/student/", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Inventory group (placed by OrderTailCategories). Pages not registered in Link_Pages yet are added for everyone (old
    /// rule); registered ones come only from the user's page access (Admin: all), so a Sub-Admin without any granted
    /// inventory page gets no Inventory group at all.
    /// </summary>
    private static void EnsureInventory(MenuTreeDto tree)
    {
        MenuLinkDto[] wanted =
        [
            Link(-9201, "Item Add", "/inventory/items"),
            Link(-9208, "Supplier", "/inventory/suppliers"),
            Link(-9202, "Purchase", "/inventory/purchase"),
            Link(-9203, "Purchase Report", "/inventory/purchase-report"),
            Link(-9204, "Sale", "/inventory/sale"),
            Link(-9205, "Sale Report", "/inventory/sale-report"),
            Link(-9206, "Stock Report", "/inventory/stock")
        ];

        var cat = tree.Categories.FirstOrDefault(c => NameIs(c.Name, "Inventory"));
        var implicitLinks = wanted.Where(link => !tree.IsRegistered(link.Route)).ToList();
        if (cat is null)
        {
            if (implicitLinks.Count == 0)
                return;
            cat = new MenuCategoryDto
            {
                CategoryID = -9200,
                Name = "Inventory",
                Sort = 85,
                Links = []
            };
            tree.Categories.Add(cat);
        }

        // position: OrderTailCategories (after Committee, before SIKKHALOY INVOICE), not Link_Category.Ascending

        cat.Links ??= [];
        foreach (var link in implicitLinks)
        {
            if (cat.Links.Any(x => SameInvLink(x, link)))
                continue;
            cat.Links.Add(link);
        }

        var leftover = cat.Links.ToList();
        cat.Links.Clear();
        foreach (var link in wanted)
        {
            var found = leftover.FirstOrDefault(x => SameInvLink(x, link));
            if (found is null) continue;
            cat.Links.Add(found);
            leftover.Remove(found);
        }
        leftover.RemoveAll(IsTemporarilyHidden);
        cat.Links.AddRange(leftover);
        if (cat.Links.Count == 0 && (cat.Subs ?? []).All(sub => (sub.Links ?? []).Count == 0))
            tree.Categories.Remove(cat);
    }

    private static bool SameInvLink(MenuLinkDto existing, MenuLinkDto wanted) =>
        string.Equals((existing.Route ?? existing.PageUrl ?? "").Trim(), wanted.Route, StringComparison.OrdinalIgnoreCase)
        || string.Equals((existing.Title ?? "").Trim(), wanted.Title, StringComparison.OrdinalIgnoreCase);

    private static bool NameIs(string? value, string name) =>
        string.Equals((value ?? "").Trim(), name, StringComparison.OrdinalIgnoreCase);

    private static MenuLinkDto Link(int id, string title, string route) => new()
    {
        LinkID = id,
        Title = title,
        PageUrl = route,
        Route = route,
        Ready = true,
        Sort = id
    };

    private static void EnsureInputExamMarks(List<MenuLinkDto> links)
    {
        if (links.Any(link => RouteIs(link, "/exam/input")))
            return;

        var collectAt = links.FindIndex(link => RouteIs(link, "/exam/collect-paper"));
        var checkAt = links.FindIndex(link => RouteIs(link, "/exam/marks-check"));
        if (collectAt < 0 && checkAt < 0)
            return;

        var insertAt = collectAt >= 0 ? collectAt + 1 : checkAt;
        links.Insert(insertAt, new MenuLinkDto
        {
            Title = "Input Exam Marks",
            PageUrl = "Exam/Input_Exam_Marks.aspx",
            Route = "/exam/input",
            Ready = true,
            Sort = insertAt
        });
    }

    private static bool RouteIs(MenuLinkDto link, string route) =>
        (link.Route ?? "").Trim().Equals(route, StringComparison.OrdinalIgnoreCase);

    private static void PutAssignBeforeSession(List<MenuLinkDto> links)
    {
        var assignAt = links.FindIndex(link => RouteIs(link, "/basic-settings/assign-subjects"));
        var sessionAt = links.FindIndex(link => RouteIs(link, "/basic-settings/session"));
        if (assignAt < 0 || sessionAt < 0 || assignAt < sessionAt)
            return;

        var assign = links[assignAt];
        links.RemoveAt(assignAt);
        sessionAt = links.FindIndex(link => RouteIs(link, "/basic-settings/session"));
        if (sessionAt < 0)
            links.Add(assign);
        else
            links.Insert(sessionAt, assign);
    }

    private static readonly HashSet<string> HiddenSubs = new(StringComparer.OrdinalIgnoreCase)
    {
        "Weekly Exam",
        "Input Marks",
        "Edit Marks",
        "Results"
    };

    private static readonly HashSet<string> HiddenTitles = new(StringComparer.OrdinalIgnoreCase)
    {
        "Weekly Exam",
        "Input Marks",
        "Edit Marks",
        "Inventory Log",
        "Supplier Payment",
        "Supplier Payments"
    };

    private static bool IsTemporarilyHiddenSub(MenuSubDto sub) =>
        HiddenSubs.Contains((sub.Name ?? "").Trim());

    private static bool IsTemporarilyHidden(MenuLinkDto link)
    {
        if (HiddenTitles.Contains((link.Title ?? "").Trim()))
            return true;
        var route = (link.Route ?? link.PageUrl ?? "").Replace('\\', '/');
        return route.Contains("/inventory/log", StringComparison.OrdinalIgnoreCase)
            || route.Contains("/inventory/supplier-pay", StringComparison.OrdinalIgnoreCase);
    }

    private static void Deduplicate(List<MenuLinkDto> links)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < links.Count;)
        {
            var route = (links[i].Route ?? "").Trim();
            if (route.Length == 0 || seen.Add(route))
            {
                i++;
                continue;
            }

            links.RemoveAt(i);
        }
    }
}
