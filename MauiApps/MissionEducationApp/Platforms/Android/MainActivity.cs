using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Views;

namespace MissionEducationApp;

[Activity(
	Theme = "@style/Maui.SplashTheme",
	MainLauncher = true,
	LaunchMode = LaunchMode.SingleTop,
	ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
public class MainActivity : MauiAppCompatActivity
{
	protected override void OnCreate(Bundle? savedInstanceState)
	{
		base.OnCreate(savedInstanceState);

		try
		{
			Window?.SetSoftInputMode(SoftInput.AdjustResize);
#if DEBUG
			Android.Webkit.WebView.SetWebContentsDebuggingEnabled(true);
#endif
		}
		catch
		{
		}

		try
		{
			AppPush.Start(this);
			AppPush.OpenFrom(Intent);
		}
		catch (Exception ex)
		{
			Android.Util.Log.Warn("MISSIONSCHOOL", "Push startup: " + ex.Message);
		}
	}

	protected override void OnNewIntent(Intent? intent)
	{
		base.OnNewIntent(intent);
		if (intent is not null)
		{
			Intent = intent;
			AppPush.OpenFrom(intent);
		}
	}

	protected override void OnResume()
	{
		base.OnResume();
		AppPush.UiResumed = true;
		try { AppPush.ClearBadge(this); }
		catch (Exception ex) { Android.Util.Log.Warn("MISSIONSCHOOL", "Clear badge: " + ex.Message); }
		try { AppPush.OpenFrom(Intent); }
		catch (Exception ex) { Android.Util.Log.Warn("MISSIONSCHOOL", "Open push: " + ex.Message); }
		try { AppPush.HandoffToForeground(this); }
		catch (Exception ex) { Android.Util.Log.Warn("MISSIONSCHOOL", "Call handoff: " + ex.Message); }
	}

	protected override void OnPause()
	{
		AppPush.UiResumed = false;
		base.OnPause();
	}

	protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
	{
		base.OnActivityResult(requestCode, resultCode, data);
		// Result of the WebView file chooser / camera (see AppWebChromeClient)
		AppWebChromeClient.HandleActivityResult(requestCode, resultCode, data);
	}
}
