using Android.Webkit;
using Java.Interop;
using AWebView = Android.Webkit.WebView;

namespace AlFouadApp;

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

	/// <summary>The open portal answered or declined. Stop the lock-screen ringtone and do not let it start again.</summary>
	[JavascriptInterface]
	[Export("callSettled")]
	public void CallSettled() => MainThread.BeginInvokeOnMainThread(AppPush.DismissFromPage);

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

	/// <summary>
	/// Wraps the portal ring so it can be held back while the lock-screen call is ringing,
	/// and so Answer / the red button tell the phone ringtone to stop.
	/// Unlike a hard mute, this does not hide the in-app call UI.
	/// </summary>
	internal const string VoiceArmScript =
		"(function(){function arm(){try{var v=window.sikkhaloyVoice;if(!v||v.__hsWrapped)return;var tone=v.ringTone,file=v.ringFile,stop=v.stop;v.__hsWrapped=true;" +
		"v.ringTone=function(){if(window.__hsMuteNative)return Promise.resolve(false);return tone?tone.apply(v,arguments):Promise.resolve(false);};" +
		"v.ringFile=function(){if(window.__hsMuteNative)return Promise.resolve(false);return file?file.apply(v,arguments):Promise.resolve(false);};" +
		"v.stop=function(){try{if(!window.__hsSkipSettle&&window.HybridApp&&HybridApp.callSettled)HybridApp.callSettled();}catch(e){}return stop?stop.apply(v,arguments):undefined;};" +
		"}catch(e){}}" +
		"if(!window.__hsCallClick){window.__hsCallClick=1;document.addEventListener('click',function(ev){try{var t=ev.target;if(!t||!t.closest)return;if(!t.closest('.vc-no,.vc-yes'))return;if(window.HybridApp&&HybridApp.callSettled)HybridApp.callSettled();}catch(e){}},true);}" +
		"arm();if(!window.__hsArmVoice){window.__hsArmVoice=setInterval(arm,400);}})();";

	public static void MuteWebRingtone() => Eval(VoiceArmScript + "window.__hsMuteNative=true;window.__hsSkipSettle=true;(function(){try{var v=window.sikkhaloyVoice;if(v&&v.stop)v.stop();}catch(e){}})();window.__hsSkipSettle=false;");

	public static void AllowWebRingtone() => Eval(VoiceArmScript + "window.__hsMuteNative=false;");

	public static void StopWebRing() => Eval(VoiceArmScript + "window.__hsSkipSettle=true;window.__hsMuteNative=false;(function(){try{var v=window.sikkhaloyVoice;if(v&&v.stop)v.stop();}catch(e){}})();window.__hsSkipSettle=false;");

	static void Eval(string script)
	{
		if (_web is null || !_web.TryGetTarget(out var view))
			return;
		MainThread.BeginInvokeOnMainThread(() =>
		{
			try { view.EvaluateJavascript(script, null); } catch { }
		});
	}
}
