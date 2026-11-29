namespace Sikkhaloy.SyncApi.Services.Agent;

/// <summary>Bengali text for agent error keys (the panel shows the key's text; the key stays machine-readable).</summary>
public static class AgentMessages
{
    private static readonly Dictionary<string, string> Bn = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ai.forbidden"] = "AI সহকারী শুধু প্রতিষ্ঠানের অফিস ব্যবহারকারীদের (Admin / Sub-Admin) জন্য।",
        ["ai.notInstalled"] = "AI সহকারী এখনো চালু করা হয়নি (ডাটাবেস সেটআপ বাকি)।",
        ["ai.disabled"] = "AI সহকারী এখন বন্ধ আছে।",
        ["ai.schoolDisabled"] = "আপনার প্রতিষ্ঠানের জন্য AI সহকারী বন্ধ আছে।",
        ["ai.notConfigured"] = "AI কনফিগার করা হয়নি (সার্ভারে AI কী নেই)। কর্তৃপক্ষের সাথে যোগাযোগ করুন।",
        ["ai.noModel"] = "এখন কোনো AI মডেল চালু নেই। কর্তৃপক্ষের সাথে যোগাযোগ করুন।",
        ["ai.noBalance"] = "AI ক্রেডিট শেষ। চালিয়ে যেতে একটি AI প্যাক কিনুন।",
        ["ai.needMessage"] = "কিছু লিখুন।",
        ["ai.tooLong"] = "বার্তাটি অনেক বড়, সংক্ষেপে লিখুন।",
        ["ai.rateMinute"] = "খুব দ্রুত অনেক বার্তা পাঠানো হয়েছে। এক মিনিট পরে আবার চেষ্টা করুন।",
        ["ai.rateDay"] = "আজকের AI বার্তার সীমা শেষ। আগামীকাল আবার চেষ্টা করুন।",
        ["ai.dailyDraftLimit"] = "আজকের খসড়া তৈরির সীমা শেষ।",
        ["ai.dailyWriteLimit"] = "আজ AI দিয়ে সংরক্ষণ/পাঠানোর সীমা শেষ।",
        ["ai.dailyRecipientLimit"] = "আজকের SMS প্রাপক সীমা শেষ।",
        ["ai.providerError"] = "AI সার্ভিস এখন সাড়া দিচ্ছে না। কিছুক্ষণ পরে আবার চেষ্টা করুন। কোনো ক্রেডিট কাটা হয়নি।",
        ["ai.actionNotFound"] = "কার্ডটি পাওয়া যায়নি।",
        ["ai.actionNotPending"] = "এই কার্ডটি আর সক্রিয় নেই।",
        ["ai.actionExpired"] = "কার্ডের মেয়াদ শেষ হয়েছে। আবার খসড়া তৈরি করুন।",
        ["ai.badToken"] = "নিশ্চিতকরণ কোড সঠিক নয়।",
        ["ai.sessionChanged"] = "শিক্ষাবর্ষ পরিবর্তন হয়েছে। আবার খসড়া তৈরি করুন।",
        ["ai.tampered"] = "কার্ডের তথ্য মিলছে না। আবার খসড়া তৈরি করুন।",
        ["ai.toolForbidden"] = "এই কাজের অনুমতি আপনার নেই।",
        ["ai.badTool"] = "অজানা কাজ।",
        ["ai.alreadyCharged"] = "এই কাজের ক্রেডিট আগেই কাটা হয়েছে।",
        ["ai.noWallet"] = "AI ওয়ালেট পাওয়া যায়নি।",
        ["ai.ocrNoImage"] = "একটি ছবি বা PDF দিন।",
        ["ai.ocrBadImage"] = "ছবি/ফাইলটি পড়া যায়নি। JPG/PNG/WEBP ছবি বা PDF দিন।",
        ["ai.ocrTooLarge"] = "ছবি/ফাইলটি অনেক বড়। ছোট (৪ MB এর কম) ছবি দিন।",
        ["ai.ocrTooMany"] = "একবারে সর্বোচ্চ ১০টি ছবি/ফাইল দেওয়া যায়।",
        ["ai.ocrTotalTooLarge"] = "সব ছবি মিলিয়ে অনেক বড় হয়ে গেছে। কম ছবি দিন বা কয়েকবারে পাঠান।",
        ["ai.ocrDailyLimit"] = "আজকের ছবি পড়ার সীমা শেষ। আগামীকাল আবার চেষ্টা করুন অথবা লিখে দিন।",
        ["ai.failed"] = "কাজটি সম্পন্ন হয়নি। ক্রেডিট ফেরত দেওয়া হয়েছে।",
        ["ai.visualUnsupported"] = "এই কাজটি পেজে দেখিয়ে করা যায় না; সরাসরি নিশ্চিত করুন।"
    };

    public static string Text(string? key) =>
        key is not null && Bn.TryGetValue(key, out var text) ? text : key ?? "";
}