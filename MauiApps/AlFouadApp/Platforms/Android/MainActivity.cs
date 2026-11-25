using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;

namespace AlFouadApp;

[Activity(
	Theme = "@style/Maui.SplashTheme",
	MainLauncher = true,
	LaunchMode = LaunchMode.SingleTop,
	ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
public class MainActivity : MauiAppCompatActivity
{
	protected override void OnCreate(Bundle? savedInstanceState)
	{
		AppPush.OpenFrom(Intent);
		base.OnCreate(savedInstanceState);
		AppPush.Start(this);
	}

	protected override void OnNewIntent(Intent? intent)
	{
		base.OnNewIntent(intent);
		Intent = intent;
		AppPush.OpenFrom(intent);
	}

	protected override void OnResume()
	{
		base.OnResume();
		AppPush.UiResumed = true;
		AppPush.OpenFrom(Intent);
		try { AppPush.HandoffToForeground(this); }
		catch (Exception ex) { Android.Util.Log.Warn("SCHOOLPUSH", "Call handoff: " + ex.Message); }
	}

	protected override void OnPause()
	{
		AppPush.UiResumed = false;
		base.OnPause();
	}

	protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
	{
		base.OnActivityResult(requestCode, resultCode, data);
		AppWebChromeClient.HandleActivityResult(requestCode, resultCode, data);
	}
}
