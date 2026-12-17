namespace Sikkhaloy.App.Services;

/// <summary>Strings of the admin Daily Hifz Report (/hifz/daily-report). Chained from <see cref="TryPortalMenu"/>.</summary>
public static partial class AppStrings
{
    private static bool TryHifzDaily(string language, string key, out string value)
    {
        var table = string.Equals(language, "bn", StringComparison.OrdinalIgnoreCase) ? HifzDailyBn : HifzDailyEn;
        return table.TryGetValue(key, out value!) || HifzDailyEn.TryGetValue(key, out value!) || TryAdmissionBulk(language, key, out value);
    }

    private static readonly Dictionary<string, string> HifzDailyEn = new(StringComparer.OrdinalIgnoreCase)
    {
        ["hifz.classCfgBtn"] = "Hifz Classes",
        ["hifz.classCfgTitle"] = "Set Hifz classes",
        ["hifz.classCfgNote"] = "Only the classes you tick appear in Hifz entry, Hifz reports and the Hifz menu of the student portal. Leave all unticked to keep the default detection by class name.",
        ["hifz.classCfgAll"] = "Select all",
        ["hifz.classCfgNone"] = "Clear all",
        ["hifz.classCfgSave"] = "Save",
        ["hifz.classCfgCancel"] = "Cancel",
        ["hifz.classCfgNoClasses"] = "No classes found for this institution.",
        ["hifz.classCfgDefault"] = "Default detection is on (no class ticked)",
        ["hifz.classCfgCount"] = "{0} class(es) selected",
        ["hifz.classConfigSaved"] = "Hifz classes saved.",
        ["hifz.classConfigNeedsScript"] = "Hifz_Class_Config.sql has not been run on the database yet. Run it first, then set the classes.",
        ["menu.Daily Hifz Report"] = "Daily Hifz Report",
        ["hifz.dailyTitle"] = "Daily Hifz Report",
        ["hifz.dailyClass"] = "Class",
        ["hifz.dailySection"] = "Section",
        ["hifz.dailyShift"] = "Shift",
        ["hifz.dailyGroup"] = "Group",
        ["hifz.dailyAllSections"] = "All sections",
        ["hifz.dailyAllClasses"] = "All classes",
        ["hifz.dailyAllShifts"] = "All shifts",
        ["hifz.dailyAllGroups"] = "All groups",
        ["hifz.dailyPrev"] = "Previous day",
        ["hifz.dailyNext"] = "Next day",
        ["hifz.dailyToday"] = "Today",
        ["hifz.dailyPickClass"] = "Select a class to see its daily Hifz report.",
        ["hifz.dailyEmpty"] = "No report to show.",
        ["hifz.dailyLoading"] = "Loading...",
        ["hifz.dailyNoStudents"] = "No active students in this selection.",
        ["hifz.dailyStudent"] = "Student",
        ["hifz.dailyTotal"] = "Students",
        ["hifz.dailyEntered"] = "With entry",
        ["hifz.dailyMissing"] = "Entry pending",
        ["hifz.dailyTeachers"] = "Entries by teacher",
        ["hifz.dailyNoEntry"] = "No entry",
        ["hifz.dailyUnknownTeacher"] = "Unknown",
        ["hifz.dailyRoleAdmin"] = "Admin",
        ["hifz.dailyRoleSub"] = "Sub-Admin",
        ["hifz.dailyNote"] = "The name under each entry is the person who first saved that student's entry for the day. One name is stored per student per day, so a later edit by someone else does not change it."
    };

    private static readonly Dictionary<string, string> HifzDailyBn = new(StringComparer.OrdinalIgnoreCase)
    {
        ["hifz.classCfgBtn"] = "হিফজ ক্লাস সেট করুন",
        ["hifz.classCfgTitle"] = "হিফজ ক্লাস নির্ধারণ",
        ["hifz.classCfgNote"] = "যে ক্লাসগুলো টিক দেবেন শুধু সেগুলোই হিফজ এন্ট্রি, হিফজ রিপোর্ট ও শিক্ষার্থী পোর্টালের হিফজ মেনুতে আসবে। কোনো ক্লাস টিক না দিলে আগের মতো ক্লাসের নাম দেখে স্বয়ংক্রিয়ভাবে বোঝা হবে।",
        ["hifz.classCfgAll"] = "সব নির্বাচন",
        ["hifz.classCfgNone"] = "সব বাদ",
        ["hifz.classCfgSave"] = "সংরক্ষণ",
        ["hifz.classCfgCancel"] = "বাতিল",
        ["hifz.classCfgNoClasses"] = "এই প্রতিষ্ঠানে কোনো ক্লাস পাওয়া যায়নি।",
        ["hifz.classCfgDefault"] = "ডিফল্ট শনাক্তকরণ চালু আছে (কোনো ক্লাস টিক নেই)",
        ["hifz.classCfgCount"] = "{0}টি ক্লাস নির্বাচিত",
        ["hifz.classConfigSaved"] = "হিফজ ক্লাস সংরক্ষণ হয়েছে।",
        ["hifz.classConfigNeedsScript"] = "ডাটাবেসে Hifz_Class_Config.sql এখনো চালানো হয়নি। আগে সেটি চালান, তারপর ক্লাস নির্ধারণ করুন।",
        ["menu.Daily Hifz Report"] = "দৈনিক হিফজ রিপোর্ট",
        ["hifz.dailyTitle"] = "দৈনিক হিফজ রিপোর্ট",
        ["hifz.dailyClass"] = "শ্রেণি",
        ["hifz.dailySection"] = "সেকশন",
        ["hifz.dailyShift"] = "শিফট",
        ["hifz.dailyGroup"] = "গ্রুপ",
        ["hifz.dailyAllSections"] = "সকল সেকশন",
        ["hifz.dailyAllClasses"] = "সকল ক্লাস",
        ["hifz.dailyAllShifts"] = "সকল শিফট",
        ["hifz.dailyAllGroups"] = "সকল গ্রুপ",
        ["hifz.dailyPrev"] = "আগের দিন",
        ["hifz.dailyNext"] = "পরের দিন",
        ["hifz.dailyToday"] = "আজ",
        ["hifz.dailyPickClass"] = "দৈনিক হিফজ রিপোর্ট দেখতে একটি শ্রেণি নির্বাচন করুন।",
        ["hifz.dailyEmpty"] = "দেখানোর মতো কোনো রিপোর্ট নেই।",
        ["hifz.dailyLoading"] = "লোড হচ্ছে...",
        ["hifz.dailyNoStudents"] = "এই নির্বাচনে কোনো সক্রিয় শিক্ষার্থী নেই।",
        ["hifz.dailyStudent"] = "শিক্ষার্থী",
        ["hifz.dailyTotal"] = "মোট শিক্ষার্থী",
        ["hifz.dailyEntered"] = "এন্ট্রি আছে",
        ["hifz.dailyMissing"] = "এন্ট্রি বাকি",
        ["hifz.dailyTeachers"] = "শিক্ষক অনুযায়ী এন্ট্রি",
        ["hifz.dailyNoEntry"] = "এন্ট্রি নেই",
        ["hifz.dailyUnknownTeacher"] = "অজানা",
        ["hifz.dailyRoleAdmin"] = "অ্যাডমিন",
        ["hifz.dailyRoleSub"] = "সাব-অ্যাডমিন",
        ["hifz.dailyNote"] = "প্রতিটি এন্ট্রির নিচের নামটি তাঁর, যিনি ওই শিক্ষার্থীর সেদিনের এন্ট্রিটি প্রথম সংরক্ষণ করেছেন। প্রতি শিক্ষার্থীর প্রতিদিনের জন্য একজনের নামই সংরক্ষিত থাকে, তাই পরে অন্য কেউ সম্পাদনা করলেও নাম বদলায় না।"
    };
}
