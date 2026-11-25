namespace MuhammadiyaCadetApp;

/// <summary>
/// Google Play "prominent disclosure": explains why location is needed, in-app, before the Android permission dialog.
/// Shown until the user taps Allow once; "Not now" denies this request and asks again next time.
/// </summary>
public static class LocationDisclosure
{
	const string Key = "location_disclosure_accepted";

	public static Task<bool> EnsureAcceptedAsync()
	{
		try
		{
			if (Preferences.Default.Get(Key, false))
				return Task.FromResult(true);
		}
		catch (Exception) { }

		var tcs = new TaskCompletionSource<bool>();
		MainThread.BeginInvokeOnMainThread(() =>
		{
			try
			{
				var activity = Platform.CurrentActivity;
				if (activity is null) { tcs.TrySetResult(false); return; }
				new AndroidX.AppCompat.App.AlertDialog.Builder(activity)
					.SetTitle("লোকেশন ব্যবহারের অনুমতি")!
					.SetMessage("ফেস হাজিরা দিতে আপনার বর্তমান লোকেশন (সঠিক অবস্থান) লাগবে, যাতে নিশ্চিত হওয়া যায় আপনি প্রতিষ্ঠানে উপস্থিত আছেন।\n\n" +
						"• লোকেশন শুধু হাজিরা দেওয়ার সময় নেওয়া হয়, অ্যাপ বন্ধ থাকলে বা ব্যাকগ্রাউন্ডে কখনো নেওয়া হয় না।\n" +
						"• লোকেশন হাজিরার সাথে আপনার প্রতিষ্ঠানের Sikkhaloy সার্ভারে জমা হয়, অন্য কারো সাথে শেয়ার করা হয় না।\n\n" +
						"Face attendance uses your precise location only while you mark attendance, to confirm you are at the institution. It is sent to your institution's Sikkhaloy server and never shared or collected in the background.")!
					.SetCancelable(false)!
					.SetPositiveButton("অনুমতি দিন / Allow", (s, e) =>
					{
						try { Preferences.Default.Set(Key, true); } catch (Exception) { }
						tcs.TrySetResult(true);
					})!
					.SetNegativeButton("এখন না / Not now", (s, e) => tcs.TrySetResult(false))!
					.Show();
			}
			catch (Exception)
			{
				tcs.TrySetResult(false);
			}
		});
		return tcs.Task;
	}
}