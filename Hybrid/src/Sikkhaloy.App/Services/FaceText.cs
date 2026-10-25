namespace Sikkhaloy.App.Services;

/// <summary>Bangla texts for the error keys returned by api/face.</summary>
public static class FaceText
{
    public static string ErrorText(string? code) => code switch
    {
        null or "" => "",
        "auth.forbidden" => "এই পাতা দেখার অনুমতি নেই",
        "auth.expired" => "সেশন শেষ হয়েছে, আবার লগইন করুন",
        "face.noSchema" => "ডাটাবেস প্রস্তুত নয় (Face_Attendance_Migration.sql চালাতে হবে)",
        "face.dbError" => "সার্ভারে সমস্যা হয়েছে, আবার চেষ্টা করুন",
        "face.badRequest" => "তথ্য ঠিক নেই",
        "face.photoCount" => "১ থেকে ৬টি ছবি দিতে হবে",
        "face.badThreshold" => "মুখ মেলানোর সীমা ০.৩০ থেকে ০.৭০ এর মধ্যে হতে হবে",
        "face.badRadius" => "ব্যাসার্ধ ১০ থেকে ২০০০ মিটারের মধ্যে হতে হবে",
        "face.badLocation" => "অক্ষাংশ/দ্রাঘিমাংশ ঠিক নেই",
        "face.personNotFound" => "ব্যক্তিকে পাওয়া যায়নি",
        "face.needConsent" => "সম্মতির ঘরে টিক দিতে হবে",
        "face.deviceNotFound" => "ডিভাইস পাওয়া যায়নি",
        "face.badImage" => "ছবিটি ঠিক নেই (JPEG/PNG, সর্বোচ্চ আকার ছাড়িয়ে গেছে)",
        "face.badDescriptor" => "মুখের তথ্য ঠিক নেই, আবার ছবি তুলুন",
        "face.needName" => "ডিভাইসের একটি নাম দিন",
        "face.noGeofence" => "আগে প্রতিষ্ঠানের লোকেশন সেট করুন",
        "face.noPhoto" => "প্রোফাইল ছবি নেই",
        "face.notEnrolled" => "আপনার ফেস এখনো নথিভুক্ত হয়নি, অফিসে যোগাযোগ করুন",
        "face.notTeacher" => "শুধু শিক্ষকের লগইনে এই হাজিরা চলে",
        "face.phoneOff" => "ফোনে ফেস হাজিরা চালু নেই",
        "face.photoTooBig" => "ছবির আকার অনেক বড়",
        "face.tooManyDevices" => "সর্বোচ্চ ৫০টি সক্রিয় ডিভাইস রাখা যায়",
        "face.notAvailable" => "সার্ভারে এই সুবিধা এখনো নেই (SyncApi আপডেট করতে হবে)",
        "face.reviewNotFound" => "এই হাজিরার রেকর্ড পাওয়া যায়নি",
        "face.reviewDone" => "এটি আগেই অনুমোদন বা বাতিল করা হয়েছে",
        "face.reviewCannotApply" => "অনুমোদন করা গেল না",
        "face.badReply" => "সার্ভারের উত্তর বোঝা যায়নি",
        _ => code
    };
}
