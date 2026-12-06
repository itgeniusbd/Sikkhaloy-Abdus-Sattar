using Android.Content;
using Android.Views;
using Android.Webkit;
using Java.Interop;
using Microsoft.Maui.Handlers;
using Microsoft.Maui.Platform;
using AView = Android.Views.View;
using AViewGroup = Android.Views.ViewGroup;
using AWebView = Android.Webkit.WebView;

namespace MuhammadiyaCadetApp;

/// <summary>Shared pull-to-refresh state, written by the page (via <see cref="PullBridge"/>) and read by the swipe layout.</summary>
internal static class PullState
{
	/// <summary>False while the page says a pull must not start (popup open, touch in a scrolled inner list, not at top).</summary>
	public static volatile bool PageAllows = true;

	/// <summary>Raised (on a background thread) when the page reports panel mode / URL changes.</summary>
	public static event Action<bool, string?>? PageStateChanged;

	public static void RaisePageState(bool panel, string? url) => PageStateChanged?.Invoke(panel, url);
}

/// <summary>
/// JavaScript interface <c>window.HybridApp</c>:
/// <c>set('1' | '0')</c> – whether a native pull-to-refresh may start;
/// <c>state('1' | '0', url)</c> – the page reports logged-in panel mode and its URL (Blazor navigates
/// with history.pushState, which raises no WebView Navigated event).
/// </summary>
public sealed class PullBridge : Java.Lang.Object
{
	public const string Name = "HybridApp";

	static WeakReference<AWebView>? _web;

	public static void AttachWebView(AWebView webView) => _web = new WeakReference<AWebView>(webView);

	[JavascriptInterface]
	[Export("set")]
	public void Set(string? allow) => PullState.PageAllows = allow == "1";

	[JavascriptInterface]
	[Export("state")]
	public void State(string? panel, string? url) => PullState.RaisePageState(panel == "1", url);

	/// <summary>Called from the page when <c>window.print()</c> runs (we override it in injected JS).</summary>
	[JavascriptInterface]
	[Export("print")]
	public void Print() => MainThread.BeginInvokeOnMainThread(() => AppPrint.PrintCurrentWebView(InstitutionConfig.AppNameShort));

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
			try { view.EvaluateJavascript("try{window.dispatchEvent(new Event('sikkhaloy-native-push'));}catch(e){}", null); }
			catch { }
		});
	}

	/// <summary>
	/// Wraps the portal ring so it can be held back while the lock-screen call is ringing,
	/// and so Answer / the red button tell the phone ringtone to stop.
	/// Unlike the old mute script, this does not hide the in-app call UI.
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

	/// <summary>
	/// After a lock-screen (or in-app) accept/decline, stop the portal from reopening that call UI.
	/// Only settled log ids are closed; a missed call is left for the portal to show.
	/// </summary>
	public static void SuppressSettledCalls()
	{
		var ids = AppPush.SettledLogIds();
		if (ids.Length == 0)
			return;
		var map = string.Join(",", ids.Select(id => "'" + id.Replace("\\", "").Replace("'", "") + "':1"));
		Eval(VoiceArmScript +
			"window.__hsSettledLogs=Object.assign(window.__hsSettledLogs||{},{" + map + "});" +
			"(function(){function settled(){try{var href=location.href||'';var body=document.body&&document.body.innerText||'';for(var id in window.__hsSettledLogs){if(id&&(href.indexOf(id)!==-1||body.indexOf(id)!==-1))return true;}}catch(e){}return false;}" +
			"function hide(){if(!settled())return;try{window.__hsSkipSettle=true;var v=window.sikkhaloyVoice;if(v&&v.stop)v.stop();window.__hsSkipSettle=false;}catch(e){window.__hsSkipSettle=false;}}" +
			"hide();if(!window.__hsSettledWatch){window.__hsSettledWatch=1;try{new MutationObserver(function(){setTimeout(hide,80);}).observe(document.documentElement,{childList:true,subtree:true});}catch(e){}}})();");
	}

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

/// <summary>RefreshView handler that uses <see cref="WebSwipeRefreshLayout"/> (native SwipeRefreshLayout).</summary>
public class WebRefreshViewHandler : RefreshViewHandler
{
	protected override MauiSwipeRefreshLayout CreatePlatformView() => new WebSwipeRefreshLayout(Context);
}

/// <summary>
/// SwipeRefreshLayout that only starts a pull when the WebView is scrolled to the very top
/// (ScrollY == 0) and the page itself allows it.
/// </summary>
public class WebSwipeRefreshLayout : MauiSwipeRefreshLayout
{
	private AWebView? _web;

	public WebSwipeRefreshLayout(Context context) : base(context)
	{
		try
		{
			// Longer pull before refresh fires (reduces accidental refreshes while scrolling up)
			var density = Resources?.DisplayMetrics?.Density ?? 2f;
			SetDistanceToTriggerSync((int)(140 * density));
		}
		catch { }
	}

	public override bool OnInterceptTouchEvent(Android.Views.MotionEvent? ev)
	{
		// Never steal the gesture unless the page (JS) says we are at the absolute top
		if (!PullState.PageAllows)
			return false;
		if (!IsWebAtTop())
			return false;
		return base.OnInterceptTouchEvent(ev);
	}

	public override bool CanChildScrollUp()
	{
		// "true" = child can still scroll up → SwipeRefreshLayout must NOT start a refresh
		if (!PullState.PageAllows)
			return true;
		return !IsWebAtTop();
	}

	bool IsWebAtTop()
	{
		if (_web is null || _web.Handle == IntPtr.Zero || _web.Parent is null)
			_web = FindWebView(this);
		var web = _web;
		if (web is null)
			return false;
		try
		{
			if (web.ScrollY > 0)
				return false;
			if (web.CanScrollVertically(-1))
				return false;
			return true;
		}
		catch
		{
			return false;
		}
	}

	private static AWebView? FindWebView(AView? view)
	{
		if (view is AWebView web)
			return web;
		if (view is AViewGroup group)
		{
			for (var i = 0; i < group.ChildCount; i++)
			{
				var found = FindWebView(group.GetChildAt(i));
				if (found is not null)
					return found;
			}
		}
		return null;
	}
}
