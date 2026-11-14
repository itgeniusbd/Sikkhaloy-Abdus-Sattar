namespace MissionEducationApp;

public static class InstitutionConfig
{
	public const string AppName = "মিশন শিক্ষা পরিবার";
	public const string AppNameEn = "MISSION EDUCATION FAMILY";
	public const string Motto = "Education for a Better Tomorrow";
	public const string HomeUrl = "https://hybrid.sikkhaloy.com/";
	public const string LoginUrl = "https://hybrid.sikkhaloy.com/login";
	public const string BrandDark = "#7A0E1E";
	public const string BrandGold = "#F8C810";
	public const string BrandGreen = "#049B4F";
	public const string Cream = "#FDF3DC";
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

	public static readonly Branch[] Branches =
	[
		new(
			"ঢাকা মিশন স্কুল, নিমসার শাখা।",
			"নিমসার বাজার, বুড়িচং, কুমিল্লা।",
			"01848366880"),
		new(
			"মিশন পাবলিক স্কুল, চান্দিনা শাখা।",
			"মহারং, চান্দিনা, কুমিল্লা।",
			"01848366885"),
		new(
			"মিশন পাবলিক স্কুল, ক্যাম্পাস ২।",
			"ছায়কোট, বকশি বাড়ি মোড়, চান্দিনা, কুমিল্লা।",
			"01848366880"),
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

public sealed class Branch
{
	public Branch(string name, string address, string phone)
	{
		Name = name;
		Address = address;
		Phone = phone;
	}

	public string Name { get; }
	public string Address { get; }
	public string Phone { get; }
	public string Tel => "tel:" + Phone;
}
