namespace Sikkhaloy.Shared.Authority;

/// <summary>
/// Authority menu slugs (/authority/{slug}) and the dbo.Authority_Link_Pages.PageURL each one is granted by
/// in Page Access (/authority/page-access). Pages that came from the old site keep their old URL so the
/// existing grants keep working; pages that only exist in the new app use their own route as PageURL
/// (registered by Database/Authority_Pages_Register.sql). The main Authority account always has every page.
/// Menu entries not listed here (dashboard, institutions, accounts) are open to every authority login.
/// </summary>
public static class AuthorityPageCatalog
{
    public const string AiBilling = "ai-billing";
    public const string Messages = "messages";
    public const string ResetData = "reset-data";
    public const string SignupInstitution = "signup-institution";
    public const string SchoolLinks = "school-links";
    public const string SchoolLinksUrl = "/authority/school-links";

    public const string AiBillingUrl = "/authority/ai-billing";
    public const string MessagesUrl = "/authority/messages";

    public static readonly IReadOnlyDictionary<string, string> PageUrls = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        [SignupInstitution] = "~/Authority/SignUp_Institution.aspx",
        ["user-info"] = "~/Authority/Institutions/UserInfo.aspx",
        ["testimonial"] = "~/Authority/Institutions/Testimonial.aspx",
        [ResetData] = "~/Authority/Institutions/Reset_Institution_Data.aspx",
        ["attendance-signup"] = "~/Authority/Institutions/Device/InstitutionRegister.aspx",
        ["sms-setting"] = "~/Authority/SmsSetting.aspx",
        ["client-sms"] = "~/Authority/Bulk_Client_SMS.aspx",
        [Messages] = MessagesUrl,
        ["link-category"] = "~/Authority/Page_Link/Category.aspx",
        ["create-role"] = "~/Authority/Create_Delete_Role.aspx",
        ["add-reference"] = "~/Authority/Reference/Add_Reference.aspx",
        ["referral-commission"] = "~/Authority/Reference/Referral_Commission_Report.aspx",
        ["signup-sub"] = "~/Authority/Basic/Signup_Sub_Authority.aspx",
        ["page-access"] = "~/Authority/Basic/Page_Access.aspx",
        ["progress-report"] = "~/Authority/Institutions/Progress_Report.aspx",
        ["payment-collection"] = "~/Authority/Institutions/Payment_Collection_Report.aspx",
        ["manage-institution"] = "~/Authority/Free_SMS.aspx",
        ["create-invoice"] = "~/Authority/Invoice/Create_Monthly_Payment.aspx",
        ["paid-invoice"] = "~/Authority/Invoice/Paid_Invoice.aspx",
        ["print-invoice"] = "~/Authority/Invoice/Print_Invoice.aspx",
        ["online-payment-report"] = "~/Authority/Invoice/Online_Payment_Report.aspx",
        [AiBilling] = AiBillingUrl,
        [SchoolLinks] = SchoolLinksUrl,
    };

    private static readonly Dictionary<string, string> SlugByUrl =
        PageUrls.ToDictionary(x => Normalize(x.Value), x => x.Key, StringComparer.OrdinalIgnoreCase);

    /// <summary>True for the main Authority account (role "Authority"); Sub-Authority logins return false.</summary>
    public static bool IsMainAuthority(string? role) =>
        string.Equals(role, "Authority", StringComparison.OrdinalIgnoreCase);

    public static bool IsControlled(string? slug) =>
        !string.IsNullOrWhiteSpace(slug) && PageUrls.ContainsKey(slug);

    public static string? SlugForUrl(string? pageUrl) =>
        SlugByUrl.TryGetValue(Normalize(pageUrl), out var slug) ? slug : null;

    private static string Normalize(string? url)
    {
        var value = (url ?? "").Trim().Replace('\\', '/');
        if (value.StartsWith('~'))
            value = value[1..];
        if (!value.StartsWith('/'))
            value = "/" + value;
        return value.TrimEnd('/');
    }
}

/// <summary>Pages the signed-in authority login may open (GET api/sync/authority/my-pages).</summary>
public sealed class AuthorityMyPagesDto
{
    public bool IsMain { get; set; }
    public List<string> Slugs { get; set; } = [];
}
