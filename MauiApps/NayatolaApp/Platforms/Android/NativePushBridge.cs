using Android.Webkit;
using Java.Interop;
using AWebView = Android.Webkit.WebView;

namespace NayatolaApp;

/// <summary>
/// JavaScript interface <c>window.HybridApp</c>. Hybrid's push.js reads
/// <c>window.sikkhaloyNativePush.token()</c> after login and POSTs it to <c>api/push/fcm</c>.
/// </summary>
public sealed class NativePushBridge : Java.Lang.Object
{
	public const string Name = "HybridApp";
	static WeakReference<AWebView>? _web;

	public static void AttachWebView(AWebView webView) => _web = new WeakReference<AWebView>(webView);

	[JavascriptInterface]
	[Export("pushToken")]
	public string PushToken() => AppPush.Token ?? "";

	public static bool TryOpen(string? url)
	{
		if (!InstitutionConfig.IsTrustedUrl(url) || _web is null || !_web.TryGetTarget(out var view))
			return false;
		MainThread.BeginInvokeOnMainThread(() =>
		{
			try { view.LoadUrl(url!); } catch { }
		});
		return true;
	}

	public static void AnnounceToken()
	{
		if (_web is null || !_web.TryGetTarget(out var view))
			return;
		MainThread.BeginInvokeOnMainThread(() =>
		{
			try { view.EvaluateJavascript(InjectScript, null); } catch { }
		});
	}

	public static void Inject(AWebView? view)
	{
		if (view is null)
			return;
		AttachWebView(view);
		try { view.EvaluateJavascript(InjectScript, null); } catch { }
	}

	/// <summary>Installs the token bridge on Hybrid pages so PushOptIn can register this device.</summary>
	public const string InjectScript =
		"(function(){try{" +
		"window.sikkhaloyNativePush={platform:'fcm',token:function(){try{return (window.HybridApp&&HybridApp.pushToken())||'';}catch(e){return '';}}};" +
		"window.dispatchEvent(new Event('sikkhaloy-native-push'));" +
		"}catch(e){}})();";
}
