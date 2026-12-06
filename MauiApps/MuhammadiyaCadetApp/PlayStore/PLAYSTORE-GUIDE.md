# মুহাম্মাদিয়া শামসুল উলূম ক্যাডেট মাদরাসা (MSUCM) — Google Play-তে দেওয়ার ধাপে ধাপে গাইড

অ্যাপ: **MSUCM** | প্যাকেজ: `com.sikkhaloy.muhammadiyacadet` | সংস্করণ: **1.1.6 (versionCode 8)** | স্কুল আইডি 1311
সব ফাইল এই ফোল্ডারে: `F:\SIKKHALOY-maui-webview\MauiApps\MuhammadiyaCadetApp\PlayStore\`

> নিয়ম: পাসওয়ার্ড, কিস্টোর, google-services.json কখনো চ্যাটে বা গিটে দেবেন না। পাসওয়ার্ড শুধু নিজে কিবোর্ডে টাইপ করবেন।

---

## ধাপ ০ — আগে যা লাগবে
- [ ] Google Play Developer অ্যাকাউন্ট (একবার ২৫ ডলার ফি)। অ্যাকাউন্টটি যদি **ব্যক্তিগত (Personal)** হয় এবং ২০২৩-এর নভেম্বরের পরে খোলা হয়, তাহলে প্রোডাকশনে যাওয়ার আগে **১২ জন টেস্টার নিয়ে ১৪ দিনের Closed testing** চালাতে হবে (ধাপ ৮ দেখুন)। আপনার অ্যাকাউন্ট পুরোনো Personal হলে সরাসরি Production-এ জমা দিতে পারবেন।
- [ ] আপলোড কিস্টোর আছে: `F:\Keystores\MuhammadiyaCadetApp\muhammadiyacadet.keystore` (alias `muhammadiyacadet`)। **এই ফাইল ও পাসওয়ার্ডের ব্যাকআপ আলাদা জায়গায় রাখুন।** হারালে আপডেট দেওয়া কঠিন হয়ে যায়।
- [ ] `Platforms\Android\google-services.json` আছে (Firebase push-এর জন্য; ফাইলটা কমিট করা নেই, ঠিক আছে)।
- [ ] প্রাইভেসি পলিসি পেজ হোস্ট করা (ধাপ ১)।
- [ ] রিভিউয়ারের জন্য একটা **ডেমো লগইন** (ইউজারনেম + পাসওয়ার্ড) — আপনি নিজে বানাবেন।

## সংস্করণ নিয়ে সিদ্ধান্ত
প্রজেক্টের বর্তমান সংস্করণ **1.1.6 / versionCode 8**। PlayStore ফোল্ডারে আগেও AAB/APK ছিল, তাই Play Console-এ আগে কিছু আপলোড হয়ে থাকতে পারে।
> যদি Play-এ ইতিমধ্যে কোড 8 বা তার বেশি আপলোড করা থাকে, আমাকে জানান — 1.1.7 / code 9 করে দেব। না থাকলে 1.1.6 ই দিলেই হবে।

---

## ধাপ ১ — প্রাইভেসি পলিসি হোস্ট করুন (সবার আগে)
1. ফাইল: `PlayStore\MuhammadiyaCadetPrivacy.html` (বাংলা + English, অ্যাকাউন্ট মুছে ফেলার অংশসহ)।
2. এটা কপি করে `F:\SIKKHALOY-maui-webview\SIKKHALOY V2\Home\MuhammadiyaCadetPrivacy.html` এ রাখুন (অন্য অ্যাপের পেজগুলোও ওখানে আছে), তারপর আপনার নিয়মে sikkhaloy.com-এ আপলোড করুন। একই ফাইল `PlayStore\upload-to-sikkhaloy.com\Home\`-এও আপডেট করা আছে।
3. ব্রাউজারে খুলে দেখুন কাজ করছে কিনা: `https://sikkhaloy.com/Home/MuhammadiyaCadetPrivacy.html` (আপলোডের আগে 404 আসতে পারে)।
4. আমি কিছু ডিপ্লয় করিনি — এটা আপনার হাতে।

---

## ধাপ ২ — সাইন করা AAB বানান
PowerShell-এ এই এক লাইন চালান। পাসওয়ার্ড চাইলে নিজে টাইপ করুন (স্ক্রিনে দেখাবে না):

```
powershell -NoProfile -ExecutionPolicy Bypass -File "F:\SIKKHALOY-maui-webview\MauiApps\MuhammadiyaCadetApp\PlayStore\MuhammadiyaCadet-Build-Release.ps1"
```

- এই স্ক্রিপ্ট একসাথে **APK (টেস্টের জন্য)** ও **AAB (Play-র জন্য)** দুটোই বানায়; দুইবার বিল্ড হয়, তাই ১০–১৫ মিনিট লাগতে পারে।
- আউটপুট (প্রজেক্ট ফোল্ডারের ভেতরেই):
  - `Output\MSUCM-v1.1.6-play.aab`  ← **এটাই Play-তে আপলোড হবে**
  - `Output\MSUCM-v1.1.6.apk`  ← ফোনে টেস্ট
  - একই দুটো ফাইল `PlayStore\Output\`-এও কপি হয়।
- স্ক্রিপ্ট প্রজেক্ট থেকে সংস্করণ পড়ে (`1.1.6`), টার্গেট ফ্রেমওয়ার্ক `net10.0-android` যাচাই করে, APK-তে 16 KB page alignment (`zipalign -c -P 16`) দেখে, SHA256 দেখায়, আর শেষে `dotnet build-server shutdown` চালায়।
- পুরোপুরি নিশ্চিত হতে Play-তে আপলোডের পর App bundle explorer-এ "Memory page size" = **Supports 16 KB** কিনা দেখুন।
- শুধু টেস্ট APK লাগলে: `PlayStore\MuhammadiyaCadet-Build-SignedApk.ps1` (একই পদ্ধতি)।
- ফোনে টেস্ট: আগে APK ইনস্টল করে লগইন, নোটিফিকেশন, কল-স্ক্রিন একবার দেখে নিন, তারপর AAB আপলোড করুন। ফোনে আগে অন্য সাইন করা APK থাকলে Play ভার্সন বসাতে সেটা আনইনস্টল করতে হতে পারে (ডেটা মুছে যাবে — সেটা আপনি নিজে করবেন)।

---

## ধাপ ৩ — Play Console-এ অ্যাপ তৈরি (আগে না থাকলে)
Play Console → **Create app**
- App name: `MSUCM - মুহাম্মাদিয়া ক্যাডেট`
- Default language: **Bangla (bn-BD)**
- App or game: **App** | Free or paid: **Free**
- Declarations: Developer Program Policies ও US export laws — দুটোতে টিক দিন → **Create app**

আগে অ্যাপ তৈরি করা থাকলে এই ধাপ বাদ দিয়ে ধাপ ৪-এ যান।

---

## ধাপ ৪ — Store listing (Grow → Store presence → Main store listing)
সব লেখা তৈরি আছে: `PlayStore\listing\`
1. **বাংলা (bn-BD)**: `store-listing-bn-BD.txt` থেকে Name / Short description / Full description paste করুন (অক্ষর সংখ্যা ফাইলেই লেখা)।
2. **Translations** → Add → **English (United States)** → `store-listing-en-US.txt` paste করুন।
3. **Graphics** (`PlayStore\listing\`)
   - App icon: `play-icon-512.png` (512×512, 32-bit PNG)
   - Feature graphic: `feature-graphic-1024x500.png`
   - Phone screenshots (৪টা, 1080×1980): `s1-home.png`, `s2-contact.png`, `s3-features.png`, `s4-features2.png`
   - ⚠ এই স্ক্রিনশটগুলো **অ্যাপের লেআউট থেকে তৈরি করা ছবি** (আসল ফোনের স্ক্রিনশট নয়)। Google আসল স্ক্রিনশট পছন্দ করে। সম্ভব হলে ফোনে অ্যাপ খুলে হোম, যোগাযোগ, ফিচারসমূহ ও লগইন পেজের নিজের স্ক্রিনশট তুলে সেগুলোই দিন।
4. Store settings: Category = **Education**; যোগাযোগ — ইমেইল `ruhulaminbdrahmani@gmail.com`, ফোন `+8801631633831`, ওয়েবসাইট (ঐচ্ছিক) `https://hybrid.sikkhaloy.com/`।

---

## ধাপ ৫ — App content (Policy and programs → App content)
বিস্তারিত উত্তর এই ফাইলে: `PlayStore\PLAYSTORE-APP-CONTENT.txt`। এক এক করে:
1. **Privacy policy**: `https://sikkhaloy.com/Home/MuhammadiyaCadetPrivacy.html`
2. **App access**: "restricted" → লগইনের নির্দেশনা + **আপনার বানানো ডেমো ইউজারনেম/পাসওয়ার্ড** (আমি কোনো পাসওয়ার্ড বানাইনি; চ্যাটেও পাঠাবেন না)
3. **Ads**: No
4. **Content rating**: প্রশ্নমালা — ফাইল অনুযায়ী; AI-generated content = Yes (শুধু অনুমোদিত কর্মীদের AI সহকারী) → প্রত্যাশিত: সবার জন্য (3+)
5. **Target audience**: 13–15, 16–17, 18+ (ছোটদের বয়স বাছাই করবেন না)
6. **Data safety**: ফাইলের টেবিল অনুযায়ী; Encryption in transit = Yes; Deletion URL দিন
7. **Government / Financial / Health / News**: সবকটা No / "none" (Financial features = "My app doesn't provide any financial features")
8. **Advertising ID**: No
9. যদি **Full-screen intent / Foreground service** ঘোষণা চায়: ফাইলের ইংরেজি লেখা paste করুন
10. ⚠ `REQUEST_IGNORE_BATTERY_OPTIMIZATIONS` অনুমতি রিভিউতে আটকাতে পারে — ফাইলের (গ) অংশ পড়ুন।

---

## ধাপ ৬ — Play App Signing
প্রথম AAB আপলোডের সময় **Play App Signing** চালু করতে বলবে — **Continue/Accept** করুন। আপনার কিস্টোর হলো "upload key"; Google আলাদা app-signing key রাখে।
> ফলাফল: Play থেকে ইনস্টল করা অ্যাপ ও আপনার ফোনে সরাসরি (sideload) ইনস্টল করা APK-এর সিগনেচার আলাদা হবে। টেস্ট ফোনে Play-র অ্যাপ বসাতে চাইলে আগে ফোনের পুরোনো sideload অ্যাপ সরাতে হবে (ডেটা মুছে যাবে — তাই সেটা আপনি নিজে ঠিক করবেন, আমি ফোন থেকে কিছু মুছি না)।

---

## ধাপ ৭ — Release আপলোড
Testing/Production → **Create new release**
- AAB: `Output\MSUCM-v1.1.6-play.aab`
- Release name: `1.1.6 (8)`
- Release notes: `PlayStore\listing\release-notes.txt` থেকে `<bn-BD>` ও `<en-US>` ব্লকসহ কপি করুন।

---

## ধাপ ৮ — টেস্টিং ও প্রোডাকশন
আপনার অ্যাকাউন্ট ২০২৩-এর আগের Personal হলে সরাসরি Production-এ জমা দিতে পারেন। নতুন Personal অ্যাকাউন্ট হলে আগে Closed testing-এ ১২ জন টেস্টার নিয়ে ১৪ দিন চালাতে হবে।

---

## লোগো নিয়ে একটা কথা
অ্যাপের লোগোতে "স্থাপিত : ২০২৪ ইং" লেখা আছে, তাই আইকন ও ফিচার গ্রাফিকেও সেটা এসেছে। প্রতিষ্ঠাকাল জানুয়ারি ২০২৪ অ্যাপেও লেখা — এটা ঠিক আছে।

পূর্বের খসড়া ফাইল (`MSUCM_StoreListing.txt`, `MSUCM_icon_512.png`, `STEPS.txt`) ফোল্ডারেই আছে; নতুন কিটের জন্য `listing\`, `PLAYSTORE-GUIDE.md`, `PLAYSTORE-APP-CONTENT.txt` ও `MuhammadiyaCadetPrivacy.html` ব্যবহার করুন।
