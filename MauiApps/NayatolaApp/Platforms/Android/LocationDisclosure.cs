namespace NayatolaApp;
public static class LocationDisclosure {
 public static Task<bool> EnsureAcceptedAsync() => MainThread.InvokeOnMainThreadAsync(async () => {
 var page=Application.Current?.Windows.FirstOrDefault()?.Page;
 return page is not null && await page.DisplayAlertAsync("হাজিরার লোকেশন", "হাজিরা দেওয়ার সময় আপনার অবস্থান প্রতিষ্ঠানের শিক্ষালয় সার্ভারে পাঠানো হবে। ব্যাকগ্রাউন্ডে অবস্থান সংগ্রহ করা হবে না।", "চালিয়ে যান", "এখন নয়");
 });
}
