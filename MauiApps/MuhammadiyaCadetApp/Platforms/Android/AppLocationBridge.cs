using Android.Content;
using Android.Locations;
using Android.Webkit;
using Java.Interop;
using AWebView = Android.Webkit.WebView;

namespace MuhammadiyaCadetApp;

/// <summary>
/// JavaScript interface <c>window.SikkhaloyNative</c> for the face + GPS attendance page (/attendance/my-punch):
/// <c>isMockLocation()</c> is true when the newest fix the phone has (GPS / network / passive, not older than 2 minutes)
/// comes from a "mock location" app. Best effort: when there is no recent fix it answers false and the server still
/// re-checks the distance, the accuracy and a constant-coordinates pattern itself.
/// </summary>
public sealed class AppLocationBridge : Java.Lang.Object
{
	public const string Name = "SikkhaloyNative";
	const long MaxFixAgeMs = 120_000;

	/// <summary>Adds the bridge to the app's WebView. Called from <see cref="AppWebChromeClient"/>; a failure only means "no native mock check".</summary>
	public static void TryInstall(Microsoft.Maui.Handlers.WebViewHandler handler)
	{
		try
		{
			if (handler.PlatformView is AWebView web)
				web.AddJavascriptInterface(new AppLocationBridge(), Name);
		}
		catch (Exception)
		{
		}
	}

	[JavascriptInterface]
	[Export("isMockLocation")]
	public bool IsMockLocation()
	{
		try
		{
			var manager = Android.App.Application.Context.GetSystemService(Context.LocationService) as LocationManager;
			if (manager is null)
				return false;

			Android.Locations.Location? newest = null;
			foreach (var provider in new[] { LocationManager.GpsProvider, LocationManager.NetworkProvider, LocationManager.PassiveProvider })
			{
				Android.Locations.Location? fix = null;
				try { fix = manager.GetLastKnownLocation(provider); }
				catch (Java.Lang.SecurityException) { }
				if (fix is not null && (newest is null || fix.Time > newest.Time))
					newest = fix;
			}

			if (newest is null || Java.Lang.JavaSystem.CurrentTimeMillis() - newest.Time > MaxFixAgeMs)
				return false;
#pragma warning disable CA1416, CS0618
			return newest.IsFromMockProvider; // deprecated in API 31 but still reports mock fixes
#pragma warning restore CA1416, CS0618
		}
		catch (Exception)
		{
			return false;
		}
	}
}