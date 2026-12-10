namespace Sikkhaloy.App.Services;

/// <summary>Sikkhaloy Tutor SSO launch strings. Chained from <see cref="TryHeaderUi"/>.</summary>
public static partial class AppStrings
{
    private static bool TryTutorLaunch(string language, string key, out string value)
    {
        var table = string.Equals(language, "bn", StringComparison.OrdinalIgnoreCase) ? TutorLaunchBn : TutorLaunchEn;
        return table.TryGetValue(key, out value!) || TutorLaunchEn.TryGetValue(key, out value!) || TryPortalMenu(language, key, out value);
    }

    private static readonly Dictionary<string, string> TutorLaunchEn = new(StringComparer.OrdinalIgnoreCase)
    {
        ["stu.findTutor"] = "Find Tutor",
        ["tutor.opening"] = "Opening…",
        ["tutor.sessionExpired"] = "Your session has ended. Please log in again.",
        ["tutor.notConfigured"] = "Sikkhaloy Tutor is not connected yet (SSO secret is missing).",
        ["tutor.phoneMissing"] = "Your profile has no valid mobile number. Add a number and try again.",
        ["tutor.forbidden"] = "This account cannot sign in to Sikkhaloy Tutor.",
        ["tutor.failed"] = "Could not open Sikkhaloy Tutor. Please try again shortly.",
        ["tutor.offline"] = "Could not reach the server. Check your internet and try again.",
        ["tutor.promo"] = "Join Sikkhaloy Tutor in one tap — your name, photo and school details go with you",
        ["tutor.title"] = "Sikkhaloy Tutor",
        ["tutor.studentCaption"] = "Find a tutor online and take a free demo class",
        ["tutor.teacherCaption"] = "Teach online and earn",
        ["tutor.institutionTitle"] = "Hire teachers — Sikkhaloy Tutor",
        ["tutor.institutionCaption"] = "Search teachers with your school name, logo and address",
    };

    private static readonly Dictionary<string, string> TutorLaunchBn = new(StringComparer.OrdinalIgnoreCase)
    {
        ["stu.findTutor"] = "টিউটর খুঁজুন",
        ["tutor.opening"] = "খোলা হচ্ছে…",
        ["tutor.sessionExpired"] = "লগইনের মেয়াদ শেষ। আবার লগইন করুন।",
        ["tutor.notConfigured"] = "শিক্ষালয় টিউটর এখনো সংযুক্ত করা হয়নি (SSO secret সেট নেই)।",
        ["tutor.phoneMissing"] = "আপনার প্রোফাইলে সঠিক মোবাইল নম্বর নেই। নম্বর যোগ করে আবার চেষ্টা করুন।",
        ["tutor.forbidden"] = "এই অ্যাকাউন্ট দিয়ে শিক্ষালয় টিউটরে লগইন করা যায় না।",
        ["tutor.failed"] = "শিক্ষালয় টিউটর খোলা যায়নি। একটু পরে আবার চেষ্টা করুন।",
        ["tutor.offline"] = "সার্ভারের সাথে সংযোগ হয়নি। ইন্টারনেট দেখে আবার চেষ্টা করুন।",
        ["tutor.promo"] = "শিক্ষালয় টিউটরে এক ক্লিকে যুক্ত হোন — নাম, ছবি ও স্কুলের তথ্য নিজে থেকেই যাবে",
        ["tutor.title"] = "শিক্ষালয় টিউটর",
        ["tutor.studentCaption"] = "অনলাইনে টিউটর খুঁজুন, ফ্রি ডেমো ক্লাস নিন",
        ["tutor.teacherCaption"] = "অনলাইনে ক্লাস নিয়ে আয় করুন",
        ["tutor.institutionTitle"] = "শিক্ষক নিয়োগ — শিক্ষালয় টিউটর",
        ["tutor.institutionCaption"] = "প্রতিষ্ঠানের নাম, লোগো ও ঠিকানা দিয়ে টিচার খুঁজুন",
    };
}