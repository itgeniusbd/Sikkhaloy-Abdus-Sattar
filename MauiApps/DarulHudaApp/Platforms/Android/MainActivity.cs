using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Views;

namespace DarulHudaApp;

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
			if (Window is not null && OperatingSystem.IsAndroidVersionAtLeast(21))
			{
				Window.SetStatusBarColor(Android.Graphics.Color.ParseColor(InstitutionConfig.BrandDarker));
				Window.SetNavigationBarColor(Android.Graphics.Color.White);
				if (OperatingSystem.IsAndroidVersionAtLeast(30))
					Window.InsetsController?.SetSystemBarsAppearance(
						(int)WindowInsetsControllerAppearance.LightNavigationBars,
						(int)(WindowInsetsControllerAppearance.LightStatusBars | WindowInsetsControllerAppearance.LightNavigationBars));
				else if (OperatingSystem.IsAndroidVersionAtLeast(26))
					Window.DecorView.SystemUiFlags = (Window.DecorView.SystemUiFlags & ~SystemUiFlags.LightStatusBar) | SystemUiFlags.LightNavigationBar;
				else
					Window.DecorView.SystemUiFlags &= ~SystemUiFlags.LightStatusBar;
			}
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
			Android.Util.Log.Warn("DARULHUDA", "Push startup: " + ex.Message);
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
		catch (Exception ex) { Android.Util.Log.Warn("DARULHUDA", "Clear badge: " + ex.Message); }
		try { AppPush.OpenFrom(Intent); }
		catch (Exception ex) { Android.Util.Log.Warn("DARULHUDA", "Open push: " + ex.Message); }
		try { AppPush.HandoffToForeground(this); }
		catch (Exception ex) { Android.Util.Log.Warn("DARULHUDA", "Call handoff: " + ex.Message); }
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
