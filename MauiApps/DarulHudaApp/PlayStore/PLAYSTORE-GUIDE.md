# দারুল হুদা মাদরাসা — Google Play-তে দেওয়ার ধাপে ধাপে গাইড

অ্যাপ: **দারুল হুদা মাদরাসা** | প্যাকেজ: `com.sikkhaloy.darulhuda` | সংস্করণ: **1.0.4 (versionCode 5)** | স্কুল আইডি 1224
সব ফাইল এই ফোল্ডারে: `F:\SIKKHALOY-maui-webview\MauiApps\DarulHudaApp\PlayStore\`

> নিয়ম: পাসওয়ার্ড, কিস্টোর, google-services.json কখনো চ্যাটে বা গিটে দেবেন না। পাসওয়ার্ড শুধু নিজে কিবোর্ডে টাইপ করবেন।

---

## ধাপ ০ — আগে যা লাগবে
- [ ] Google Play Developer অ্যাকাউন্ট (একবার ২৫ ডলার ফি)। অ্যাকাউন্টটি যদি **ব্যক্তিগত (Personal)** হয় এবং ২০২৩-এর নভেম্বরের পরে খোলা হয়, তাহলে প্রোডাকশনে যাওয়ার আগে **১২ জন টেস্টার নিয়ে ১৪ দিনের Closed testing** চালাতে হবে (ধাপ ৮ দেখুন)। অর্গানাইজেশন অ্যাকাউন্টে এটা লাগে না।
- [ ] আপলোড কিস্টোর আছে: `F:\Keystores\DarulHudaApp\darulhuda-upload.keystore` (alias `darulhuda`)। **এই ফাইল ও পাসওয়ার্ডের ব্যাকআপ আলাদা জায়গায় রাখুন।** হারালে আপডেট দেওয়া কঠিন হয়ে যায়।
- [ ] `Platforms\Android\google-services.json` আছে (Firebase push-এর জন্য; ফাইলটা কমিট করা নেই, ঠিক আছে)।
- [ ] প্রাইভেসি পলিসি পেজ হোস্ট করা (ধাপ ১)।
- [ ] রিভিউয়ারের জন্য একটা **ডেমো লগইন** (ইউজারনেম + পাসওয়ার্ড) — আপনি নিজে বানাবেন।

## সংস্করণ নিয়ে সিদ্ধান্ত
প্রজেক্টে ও আপনার ডাউনলোডে এখন পর্যন্ত কোনো `.aab` পাওয়া যায়নি — অর্থাৎ Play-তে আগে কিছু আপলোড হয়নি বলেই ধরা হয়েছে। তাই সংস্করণ **1.0.4 / code 5 ই থাকছে**, বাড়ানো হয়নি।
> যদি Play Console-এ আগে কখনো (এমনকি Internal test-এও) কোড 5 বা তার বেশি আপলোড করে থাকেন, তাহলে আমাকে জানান — 1.0.5 / code 6 করে দেব।

---

## ধাপ ১ — প্রাইভেসি পলিসি হোস্ট করুন (সবার আগে)
1. ফাইল: `PlayStore\DarulHudaPrivacy.html` (বাংলা + English)।
2. এটা কপি করে `F:\SIKKHALOY-maui-webview\SIKKHALOY V2\Home\DarulHudaPrivacy.html` এ রাখুন (অন্য অ্যাপের পেজগুলোও ওখানে আছে), তারপর আপনার নিয়মে sikkhaloy.com-এ আপলোড করুন।
3. ব্রাউজারে খুলে দেখুন কাজ করছে কিনা: `https://sikkhaloy.com/Home/DarulHudaPrivacy.html` (এখন 404 দেয়, আপলোডের পর 200 হবে)।
4. আমি কিছু ডিপ্লয় করিনি — এটা আপনার হাতে।

## ধাপ ২ — সাইন করা AAB বানান
PowerShell-এ এই এক লাইন চালান। পাসওয়ার্ড চাইলে নিজে টাইপ করুন (স্ক্রিনে দেখাবে না):

```
powershell -NoProfile -ExecutionPolicy Bypass -File "F:\SIKKHALOY-maui-webview\MauiApps\DarulHudaApp\PlayStore\DarulHuda-Build-Release.ps1"
```

- এই স্ক্রিপ্ট একসাথে **APK (টেস্টের জন্য)** ও **AAB (Play-র জন্য)** দুটোই বানায়; দুইবার বিল্ড হয়, তাই ১০–১৫ মিনিট লাগতে পারে।
- আউটপুট (প্রজেক্ট ফোল্ডারের ভেতরেই):
  - `Output\DarulHuda-v1.0.4-play.aab`  ← **এটাই Play-তে আপলোড হবে**
  - `Output\DarulHuda-v1.0.4.apk`  ← ফোনে টেস্ট
- শেষে স্ক্রিপ্ট ফাইলের SHA256 দেখায়, আর dotnet build server বন্ধ করে দেয়।
- শুধু টেস্ট APK লাগলে: `PlayStore\DarulHuda-Build-SignedApk.ps1` (একই পদ্ধতি)।
- ফোনে টেস্ট: আগে APK ইনস্টল করে লগইন, নোটিফিকেশন, কল-স্ক্রিন একবার দেখে নিন, তারপর AAB আপলোড করুন।

## ধাপ ৩ — Play Console-এ অ্যাপ তৈরি
Play Console → **Create app**
- App name: `দারুল হুদা মাদরাসা`
- Default language: **Bangla (bn-BD)**
- App or game: **App** | Free or paid: **Free**
- Declarations: Developer Program Policies ও US export laws — দুটোতে টিক দিন → **Create app**

## ধাপ ৪ — Store listing (Grow → Store presence → Main store listing)
সব লেখা তৈরি আছে: `PlayStore\listing\`
1. **বাংলা (bn-BD)**: `store-listing-bn-BD.txt` থেকে Name / Short description / Full description paste করুন (অক্ষর সংখ্যা ফাইলেই লেখা)।
2. **Translations** → Add → **English (United States)** → `store-listing-en-US.txt` paste করুন।
3. **Graphics** (`PlayStore\listing\`)
   - App icon: `play-icon-512.png` (512×512, 32-bit PNG)
   - Feature graphic: `feature-graphic-1024x500.png`
   - Phone screenshots (৪টা, 1080×1980): `s1-home.png`, `s2-contact.png`, `s3-features.png`, `s4-features2.png`
   - ⚠ এই স্ক্রিনশটগুলো **অ্যাপের লেআউট থেকে তৈরি করা ছবি** (আসল ফোনের স্ক্রিনশট নয়)। Google আসল স্ক্রিনশট পছন্দ করে। সম্ভব হলে ফোনে অ্যাপ খুলে হোম, যোগাযোগ, অন্যান্য পেজ ও লগইন পেজের নিজের স্ক্রিনশট তুলে সেগুলোই দিন।
4. Store settings: Category = **Education**; যোগাযোগ — ইমেইল `abrazzaque1118@gmail.com`, ফোন `+8801711962740`, ওয়েবসাইট (ঐচ্ছিক) `https://hybrid.sikkhaloy.com/`।

## ধাপ ৫ — App content (Policy and programs → App content)
বিস্তারিত উত্তর এই ফাইলে: `PlayStore\PLAYSTORE-APP-CONTENT.txt`। এক এক করে:
1. **Privacy policy**: `https://sikkhaloy.com/Home/DarulHudaPrivacy.html`
2. **App access**: "restricted" → লগইনের নির্দেশনা + **আপনার বানানো ডেমো ইউজারনেম/পাসওয়ার্ড** (আমি কোনো পাসওয়ার্ড বানাইনি)
3. **Ads**: No
4. **Content rating**: প্রশ্নমালা (সবকিছু No) → প্রত্যাশিত: সবার জন্য (3+)
5. **Target audience**: 13–15, 16–17, 18+ (ছোটদের বয়স বাছাই করবেন না)
6. **Data safety**: ফাইলের টেবিল অনুযায়ী; Encryption in transit = Yes; Deletion URL দিন
7. **Government / Financial / Health / News**: সবকটা No / "none"
8. **Advertising ID**: No
9. যদি **Full-screen intent / Foreground service** ঘোষণা চায়: ফাইলের ইংরেজি লেখা paste করুন
10. ⚠ `REQUEST_IGNORE_BATTERY_OPTIMIZATIONS` অনুমতি রিভিউতে আটকাতে পারে — ফাইলের (গ) অংশ পড়ুন।

## ধাপ ৬ — Play App Signing
প্রথম AAB আপলোডের সময় **Play App Signing** চালু করতে বলবে — **Continue/Accept** করুন। আপনার কিস্টোর হলো "upload key"; Google আলাদা app-signing key রাখে।
> ফলাফল: Play থেকে ইনস্টল করা অ্যাপ ও আপনার ফোনে সরাসরি (sideload) ইনস্টল করা APK-এর সিগনেচার আলাদা হবে। টেস্ট ফোনে Play-র অ্যাপ বসাতে চাইলে আগে ফোনের পুরোনো sideload অ্যাপ সরাতে হবে (ডেটা মুছে যাবে — তাই সেটা আপনি নিজে ঠিক করবেন, আমি ফোন থেকে কিছু মুছি না)।

## ধাপ ৭ — Release আপলোড
Testing/Production → **Create new release**
1. App bundles → **Upload** → `Output\DarulHuda-v1.0.4-play.aab`
2. Release name: `1.0.4 (5)` (নিজে থেকেই আসে)
3. Release notes: `PlayStore\listing\release-notes.txt` থেকে `<bn-BD>` ও `<en-US>` ব্লক paste করুন
4. **Next → Save → Review release** — সব সবুজ হলে ধাপ ৮

## ধাপ ৮ — টেস্ট, তারপর প্রোডাকশন
- **নতুন ব্যক্তিগত অ্যাকাউন্ট**: Testing → **Closed testing** → ১২+ টেস্টারের Gmail তালিকা দিন → ১৪ দিন টানা চালান → তারপর "Apply for production"।
- **অর্গানাইজেশন/পুরোনো অ্যাকাউন্ট**: সরাসরি **Production → Countries: Bangladesh (চাইলে আরও) → Release → Send for review**। 
- প্রথমে **Internal testing**-এ দিয়ে নিজের ফোনে Play থেকে ইনস্টল করে দেখে নেওয়া নিরাপদ।
- রিভিউ সাধারণত ১–৭ দিন। Google-এর মেইল Play Console-এর ইমেইলে আসে।

## ধাপ ৯ — প্রকাশের পরে
- অ্যাপের "শেয়ার" বাটন `https://play.google.com/store/apps/details?id=com.sikkhaloy.darulhuda` শেয়ার করে — অ্যাপ লাইভ হলে ঠিকঠাক কাজ করবে।
- পরের আপডেটে **versionCode অবশ্যই বাড়াতে হবে** (6, 7 …) এবং একই কিস্টোর দিয়ে সাইন করতে হবে।

---

## আপনাকে নিজে করতে হবে (তালিকা)
1. প্রাইভেসি পেজ আপলোড করে লিংক খুলে দেখা
2. কিস্টোর পাসওয়ার্ড টাইপ করে AAB বানানো ও কিস্টোরের ব্যাকআপ
3. ডেমো লগইন বানিয়ে App access-এ বসানো
4. Play Console-এ সব ফর্ম পূরণ ও Submit (আমি Console-এ কিছু করিনি)
5. সম্ভব হলে আসল ফোনের স্ক্রিনশট তোলা
6. মাদরাসার নিজস্ব ওয়েবসাইট থাকলে সেটা Website ঘরে দেওয়া

## একটা সতর্কতা: লোগোতে "স্থাপিত: ১৪৪৪ হিজরী"
লোগো ছবির ভেতরে এখনো "স্থাপিত: ১৪৪৪ হিজরী" লেখা আছে, যা ২০২২ ইং-এর সাথে মেলে না। Play আইকন ও ফিচার গ্রাফিকে এই লোগোই এসেছে। নতুন লোগো ফাইল দিলে আইকন, ফিচার গ্রাফিক ও অ্যাপ বদলে দেব।
