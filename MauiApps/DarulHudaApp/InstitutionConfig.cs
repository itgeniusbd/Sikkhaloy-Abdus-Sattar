namespace DarulHudaApp;

public static class InstitutionConfig
{
	/// <summary>Name used in the in-app header, about and contact pages, and as a notification fallback.</summary>
	public const string AppName = "দারুল হুদা মাদরাসা";
	/// <summary>Launcher / home-screen label (same as AppName).</summary>
	public const string AppNameShort = "দারুল হুদা মাদরাসা";
	public const string AppNameEn = "DARUL HUDA MADRASAH";
	public const string Motto = "লালমনিরহাট সদর";
	public const string SchoolId = "1224";
	public const string HeadName = "মুফতি আব্দুর রজ্জাক";
	public const string Phone = "01711962740";
	public const string Email = "abrazzaque1118@gmail.com";
	public const string Address = "এলজিইডি রোড, লালমনিরহাট সদর";
	public const string Established = "২০২২ ইং";
	public const string EstablishedYear = "২০২২";
	public const string HomeUrl = "https://hybrid.sikkhaloy.com/";
	public const string LoginUrl = "https://hybrid.sikkhaloy.com/login";

	/// <summary>Solid header, tab bar and status bar colour, taken from the logo ring.</summary>
	// Light theme (white + very light green, deep green accents), from the login-page reference.
	public const string BrandDark = "#1E7D3A";
	public const string BrandDarker = "#17652F";
	public const string BrandGreen = "#4FA968";
	public const string BrandSoft = "#E3F2E8";
	public const string PageBg = "#F3FAF5";
	public const string Cream = "#F3FAF5";
	public const string CardBorder = "#DCEBE1";
	public const string TextDark = "#1B3A26";
	public const string TextMuted = "#6B7F72";

	public const string TrustLine = "প্রতিষ্ঠাকাল : ২০২২ ইং  ·  লালমনিরহাট সদর";
	public const string AboutLead = "দারুল হুদা মাদরাসা লালমনিরহাট সদরের এলজিইডি রোডে অবস্থিত একটি দ্বীনি শিক্ষাপ্রতিষ্ঠান। প্রতিষ্ঠানটি ";
	public const string AboutMid = " সালে প্রতিষ্ঠিত হয়। ";
	public const string AboutTail = "এখানে জেনারেল ও ইসলামিক শিক্ষার সমন্বয়ে যুগোপযোগী শিক্ষা প্রদান করা হয়। কুরআন ও হাদীসের আলোকে নৈতিক চরিত্র গঠনের পাশাপাশি শিক্ষার্থীদের আধুনিক জ্ঞানে দক্ষ করে গড়ে তোলা হয়। সুশৃঙ্খল পরিবেশে একজন আদর্শ মানুষ হিসেবে গড়ে তোলাই আমাদের লক্ষ্য।";
	public const string Pledge = "দ্বীনি শিক্ষা ও নৈতিক চরিত্র গঠনে আমরা প্রতিশ্রুতিবদ্ধ।";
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
