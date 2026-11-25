namespace MuhammadiyaCadetApp;

public static class InstitutionConfig
{
	/// <summary>Full official name used in the in-app header and public pages.</summary>
	public const string AppName = "মুহাম্মাদিয়া শামসুল উলূম ক্যাডেট মাদরাসা";
	/// <summary>Launcher / home-screen label (existing Play Store short name).</summary>
	public const string AppNameShort = "MSUCM";
	public const string AppNameEn = "MUHAMMADIYA SHAMSUL ULOOM CADET MADRASHA";
	public const string AppNameOfficial = "মুহাম্মাদিয়া শামসুল উলূম ক্যাডেট মাদরাসা";
	public const string Motto = "কাঠি, গোপালগঞ্জ";
	public const string SchoolId = "1311";
	public const string HeadName = "মুফতি রুহুল আমিন";
	public const string Phone = "01631633831";
	public const string Email = "ruhulaminbdrahmani@gmail.com";
	public const string Address = "কাঠি বাজার সংলগ্ন, কাঠি-তেলিগাতি সড়ক, গোপালগঞ্জ";
	/// <summary>Founding year is not in the current institution records used here; the trust pill shows place only.</summary>
	public const string Established = "";
	public const string HomeUrl = "https://hybrid.sikkhaloy.com/";
	public const string LoginUrl = "https://hybrid.sikkhaloy.com/login";

	/// <summary>Solid header, tab bar and status bar colour from the app's navy brand.</summary>
	public const string BrandDark = "#0B3D91";
	public const string BrandDarker = "#082C6B";
	public const string BrandGold = "#1E88E5";
	public const string BrandGreen = "#1565C0";
	public const string Cream = "#F0F5FC";

	public const string TrustLine = "কাঠি বাজার · গোপালগঞ্জ";
	public const string AboutLead = "মুহাম্মাদিয়া শামসুল উলূম ক্যাডেট মাদরাসা গোপালগঞ্জের কাঠি বাজার সংলগ্ন, কাঠি-তেলিগাতি সড়কে অবস্থিত একটি দ্বীনি শিক্ষাপ্রতিষ্ঠান।";
	public const string AboutMid = "";
	public const string AboutTail = "।";
	public const string Pledge = "দ্বীনি শিক্ষা, ক্যাডেট শৃঙ্খলা ও নৈতিক চরিত্র গঠনে আমরা প্রতিশ্রুতিবদ্ধ।";
	public const string ApiBaseUrl = "https://hybridapi.sikkhaloy.com";

	/// <summary>
	/// Hosts that open inside the app. Payment gateways stay in-app so the payment can return to the portal session.
	/// </summary>
	public static readonly string[] AllowedHostSuffixes =
	[
		"sikkhaloy.com",
		"sslcommerz.com", "bka.sh", "bkash.com", "mynagad.com", "nagad.com.bd",
		"shurjopayment.com", "aamarpay.com", "portwallet.com",
	];

	public static bool IsTrustedHost(string? host) =>
		!string.IsNullOrEmpty(host)
		&& (host.Equals("sikkhaloy.com", StringComparison.OrdinalIgnoreCase)
			|| host.EndsWith(".sikkhaloy.com", StringComparison.OrdinalIgnoreCase));

	public static bool IsTrustedUrl(string? url) =>
		Uri.TryCreate(url, UriKind.Absolute, out var u)
		&& string.Equals(u.Scheme, "https", StringComparison.OrdinalIgnoreCase)
		&& IsTrustedHost(u.Host);

	public static string? AbsoluteMediaUrl(string? url)
	{
		if (string.IsNullOrWhiteSpace(url)) return null;
		url = url.Trim();
		if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
			return url;
		return ApiBaseUrl.TrimEnd('/') + "/" + url.TrimStart('/');
	}

	public static bool IsHybridUrl(string? url) =>
		Uri.TryCreate(url, UriKind.Absolute, out var u)
		&& u.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)
		&& u.Host.Equals("hybrid.sikkhaloy.com", StringComparison.OrdinalIgnoreCase);

	public static bool IsAllowedHost(string? host)
	{
		if (string.IsNullOrEmpty(host))
			return false;

		foreach (var s in AllowedHostSuffixes)
		{
			if (host.Equals(s, StringComparison.OrdinalIgnoreCase)
				|| host.EndsWith("." + s, StringComparison.OrdinalIgnoreCase))
				return true;
		}
		return false;
	}
}
