using System.Text;
using System.Text.RegularExpressions;

namespace Sikkhaloy.SyncApi.Services.Agent;

/// <summary>Small Bengali text helpers for the agent (digits, phone masking, intent hints).</summary>
public static partial class BanglaText
{
    /// <summary>Bengali digits (০-৯) to ASCII digits.</summary>
    public static string NormalizeDigits(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return text ?? "";
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text)
            sb.Append(ch is >= '\u09E6' and <= '\u09EF' ? (char)('0' + (ch - '\u09E6')) : ch);
        return sb.ToString();
    }

    /// <summary>
    /// Replaces anything that looks like a phone number with a placeholder so phone numbers never reach the LLM
    /// (works on Bengali and ASCII digits, with optional +88 / 88 prefix and spaces or dashes).
    /// </summary>
    public static string MaskPhones(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return text ?? "";
        var normalized = NormalizeDigits(text);
        return PhoneRegex().Replace(normalized, "[ফোন নম্বর গোপন]");
    }

    public static bool ContainsPhone(string? text) =>
        !string.IsNullOrEmpty(text) && PhoneRegex().IsMatch(NormalizeDigits(text));

    /// <summary>True when the message is about creating a notice, homework or SMS (clarifying turns are free).</summary>
    public static bool LooksLikeActionIntent(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;
        var t = text.ToLowerInvariant();
        foreach (var word in ActionWords)
        {
            if (t.Contains(word, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static readonly string[] ActionWords =
    [
        "notice", "homework", "home work", "sms", "message", "draft",
        "নোটিশ", "নোটিস", "বিজ্ঞপ্তি", "হোমওয়ার্ক", "হোম ওয়ার্ক", "বাড়ির কাজ", "বাড়ীর কাজ", "বাড়ির কাজ",
        "এসএমএস", "মেসেজ", "ম্যাসেজ", "বার্তা", "খুদে বার্তা", "পাঠাও", "পাঠান", "জানিয়ে দাও", "জানিয়ে দিন"
    ];

    [GeneratedRegex(@"(?<!\d)(?:\+?\s*88[\s-]*)?0?1[3-9](?:[\s-]*\d){8}(?!\d)")]
    private static partial Regex PhoneRegex();
}