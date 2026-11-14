AL-FOUAD / স্কুল অ্যাপে FCM ও কলের মতো রিং — সেটআপ নোট
=====================================================

এই নোটের কাজ: AL-FOUAD (এবং পরে অন্য স্কুলের ব্র্যান্ডেড অ্যাপ) বন্ধ থাকলেও হোয়াটসঅ্যাপের মতো পুরো স্ক্রিনে কল দেখিয়ে রিং বাজানো। লাইভ সার্ভারে আমি কিছু পাবলিশ বা SQL চালাইনি। নিচের ধাপগুলো আপনাকে করতে হবে।

এখন কী আছে, কী নেই
-------------------
- AL-FOUAD একটি .NET MAUI WebView অ্যাপ (F:\SIKKHALOY-maui-webview\MauiApps\AlFouadApp, প্যাকেজ com.sikkhaloy.alfouad)। আগে এতে Firebase/FCM বা কল-স্ক্রিন ছিল না।
- জেনেরিক Hybrid Sikkhaloy, MUNA ও MSUCM অ্যাপে সাধারণ FCM নোটিফিকেশন আগে থেকেই আছে, কিন্তু পুরো স্ক্রিনে কল/লুপিং রিং নেই।
- SyncApi-তে FCM পাঠানোর কোড, api/push/fcm রেজিস্টার ও Hybrid_Push_Fcm টেবিলের খসড়া আগেই লেখা ছিল (কমিট হয়নি)। এখন ভয়েস কলের জন্য type=voice_call ডেটা পেলোড, আনরেজিস্টার এন্ডপয়েন্ট ও মাইগ্রেশন স্ক্রিপ্ট যোগ করা হয়েছে।
- সার্ভারের সার্ভিস-অ্যাকাউন্ট ফাইল (App_Data/firebase-adminsdk.json) আগে থেকেই আছে; সেটা গিটে যায় না, আমি নতুন কোনো সিক্রেট বানাইনি বা কমিট করিনি।

১) Firebase Console
-------------------
একটাই Firebase প্রজেক্ট সব স্কুল অ্যাপের জন্য (প্রজেক্ট আইডি: sikkhaloy, যা MUNA/MSUCM/Hybrid অ্যাপে ব্যবহৃত)।

1. https://console.firebase.google.com/ এ sikkhaloy প্রজেক্ট খুলুন।
2. Project settings → Your apps → Add app → Android।
3. Package name: com.sikkhaloy.alfouad (অন্য স্কুল হলে সেই অ্যাপের ApplicationId, যেমন com.sikkhaloy.nayatola)।
4. App nickname: AL-FOUAD। SHA-1/SHA-256 দিন যদি Play App Signing ব্যবহার করেন (Play Console → App integrity থেকে নিন)।
5. google-services.json ডাউনলোড করুন।
6. সেই ফাইলটি এখানে রাখুন, নাম বদলাবেন না:
   F:\SIKKHALOY-maui-webview\MauiApps\AlFouadApp\Platforms\Android\google-services.json
   উদাহরণ ফাইল: google-services.json.example — এটা দিয়ে বিল্ড/FCM চলবে না।
7. এই JSON গিটে দেবেন না (.gitignore এ যোগ করা হয়েছে)।

Cloud Messaging API (HTTP v1) চালু থাকতে হবে। সার্ভারের সার্ভিস অ্যাকাউন্ট আগেই বসানো থাকলে নতুন করে বানানো লাগবে না।

২) সার্ভার সার্ভিস অ্যাকাউন্ট (SyncApi)
--------------------------------------
ফাইল: Hybrid\src\Sikkhaloy.SyncApi\App_Data\firebase-adminsdk.json

লাইভ পাবলিশ ফোল্ডারেও একই ফাইল থাকতে হবে, যেমন IIS-এর SyncApi App_Data। appsettings.json বা appsettings.Secrets.json এ এভাবে থাকে (পাথই লিখবেন, JSON কপি করে কনফিগে পেস্ট করবেন না):

  "Firebase": {
    "ServiceAccountPath": "App_Data/firebase-adminsdk.json",
    "PublicApiBaseUrl": "https://hybridapi.sikkhaloy.com"
  }

PublicApiBaseUrl রিলেটিভ অডিও/রিংটোন পাথকে পূর্ণ URL করে। সিক্রেট নয়।

নতুন সার্ভিস অ্যাকাউন্ট লাগলে: Firebase → Project settings → Service accounts → Generate new private key। ডাউনলোড করা JSON-এর নাম firebase-adminsdk.json রেখে উপরের পাথে রাখুন। গিটে দেবেন না।

৩) SQL (লাইভে আমি চালাইনি)
--------------------------
স্ক্রিপ্ট: F:\SIKKHALOY-AI-Agent\Hybrid\Database\Hybrid_Push_Fcm_Migration.sql

Edu ডাটাবেসে তখনই চালাবেন, যখন আপনি নিজে তৈরি। একবারের বেশি চালালেও ক্ষতি নেই। টেবিলটি SchoolID + ইউজার + FCM টোকেন রাখে। অ্যাপ লগইনের পর টোকেন POST api/push/fcm এ জমা হয়।

SyncApi চালু থাকলে প্রথম টোকেন সেভের সময় টেবিল নিজেও তৈরি হতে পারে; তবু অফিসিয়াল মাইগ্রেশন হিসেবে এই SQL-ই চালান।

৪) Hybrid / SyncApi পাবলিশ
--------------------------
লাইভে আমি পাবলিশ করিনি। আপনি যখন প্রস্তুত:

1. SQL চালান (ধাপ ৩)।
2. SyncApi-তে appsettings এ Firebase পাথ ও PublicApiBaseUrl আছে কি দেখুন।
3. লাইভ App_Data/firebase-adminsdk.json আছে কি দেখুন।
4. যেভাবে সাধারণত Hybrid পাবলিশ করেন (লোকাল FolderProfile / IIS কপি) সেভাবে SyncApi + Web (push.js আগের মতোই) পাবলিশ করুন। সিক্রেট ওভাররাইট করবেন না।
5. App Pool রিসাইকেল করুন।
6. কোডে এন্ডপয়েন্ট: POST api/push/fcm (রেজিস্টার), POST api/push/fcm/unregister (লগআউটে)। ভয়েস পুশ এখন Web Push-এর সাথে FCM-ও যায়; কল হলে ডেটা মেসেজে type=voice_call থাকে (সিস্টেম নোটিফিকেশন ব্লক নয়, যাতে অ্যাপ বন্ধ থাকলেও আমাদের কল UI খোলে)।

৫) AL-FOUAD APK বিল্ড
---------------------
google-services.json না থাকলে FCM বিল্ড/রান সম্পূর্ণ হবে না। ফাইল বসানোর পর, Developer PowerShell / Visual Studio:

  cd F:\SIKKHALOY-maui-webview\MauiApps\AlFouadApp
  dotnet publish -f net10.0-android -c Release

অথবা Visual Studio থেকে Release → Android → Publish, আগের মতোই আপলোড কীস্টোর F:\Keystores\AlFouadApp\alfouad-upload.keystore (alias alfouad) দিয়ে। পাসওয়ার্ড আপনি নিজে দেবেন।

ভার্সন এখন 1.2.0 (versionCode 3)। APK সাধারণত এখানে ওঠে:
  bin\Release\net10.0-android\publish\
  অথবা Output\

নতুন APK ফোনে ইনস্টল করুন, অথবা Play-এ 1.2.0 আপলোড করুন।

অন্য স্কুলের অ্যাপ বানাতে: এই প্রজেক্ট কপি করে InstitutionConfig (নাম, রং, ওয়েবসাইট, লগইন URL), ApplicationId, আইকন/স্প্ল্যাশ বদলান, Firebase-এ সেই প্যাকেজ যোগ করে সেই অ্যাপের google-services.json বসান। FCM/কলের ফাইলগুলো (AppPush.cs, AppFirebaseService.cs, IncomingCall*.cs, NativePushBridge.cs) একই থাকবে; শুধু নেমস্পেস মিলিয়ে নিন।

৬) পরীক্ষা
----------
1. ফোনে AL-FOUAD 1.2.0 ইনস্টল করুন। প্রথমবার নোটিফিকেশন অনুমতি দিন। Android 14-এ পুরো স্ক্রিনে কল দেখানোর সেটিং খুলতে পারে — অনুমতি দিন। ব্যাটারি অপটিমাইজেশন বন্ধ করতে বললে OK দিন (Xiaomi/Vivo/Oppo-তে অটোস্টার্টও চালু রাখুন)।
2. অ্যাপ থেকে Hybrid-এ লগইন করুন (শিক্ষার্থী/অভিভাবক/শিক্ষক)। লগইনের পর অ্যাপ টোকেন সার্ভারে জমা দেয়।
3. অ্যাপ বন্ধ করুন (Recent থেকে swipe করে কিউ করুন), ফোন লক করুন।
4. অফিস থেকে সেই ইউজারকে একটি ভয়েস পুশ পাঠান (/sms/push বা যেখান থেকে ভয়েস পাঠান)।
5. আশা করা ফল: রিংটোন বাজবে, লক স্ক্রিনে কলার/প্রতিষ্ঠানের নামসহ পুরো স্ক্রিন বা হেডস-আপ নোটিফিকেশন, «গ্রহণ করুন» চাপলে ভয়েস মেসেজ চলবে, «কাটুন» চাপলে বন্ধ হবে।
6. শুধু টেক্সট পুশ গেলে সাধারণ নোটিফিকেশন হবে, কল স্ক্রিন নয়।
7. ব্রাউজার/PWA-তে আগের মতো Web Pushই যাবে (টানা রিং নয়)। WhatsApp-এর মতো রিং শুধু এই অ্যাপে।

সমস্যা হলে দেখুন: অ্যাপে google-services.json সঠিক প্যাকেজের কি, লাইভ SyncApi-তে সার্ভিস অ্যাকাউন্ট আছে কি, SQL চালানো হয়েছে কি, ইউজার লগইন করেছে কি, এবং ফোনের ব্যাটারি অপটিমাইজেশন কল আটকে রাখছে কি না।
