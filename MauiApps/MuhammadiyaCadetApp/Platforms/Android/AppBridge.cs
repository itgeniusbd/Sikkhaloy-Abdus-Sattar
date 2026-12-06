using Android.App;
using Android.Content;
using Android.OS;
using Android.Print;
using Android.Provider;
using Android.Webkit;
using Android.Widget;
using Java.Interop;
using AndroidFileProvider = AndroidX.Core.Content.FileProvider;
using AUri = Android.Net.Uri;
using AWebView = Android.Webkit.WebView;
using Environment = Android.OS.Environment;
using JFile = Java.IO.File;

namespace MuhammadiyaCadetApp;

/// <summary>
/// JavaScript interface <c>window.MsucmApp</c> (used only by <see cref="PageScript"/> on Sikkhaloy https pages):
///  - <c>print(title)</c>: Android WebView ignores window.print(), so the page's print (receipts, reports,
///    certificates, routines...) is sent to the Android print service (printer or "Save as PDF").
///  - <c>saveFile(name, mime, base64)</c>: report exports are created as blob: URLs, which DownloadManager cannot
///    fetch; the page reads the blob and hands it over here, and it is saved to Downloads/MSUCM.
/// </summary>
public sealed class AppBridge : Java.Lang.Object
{
	public const string Name = "MsucmApp";
	const string Folder = "MSUCM";
	const int MaxBytes = 40 * 1024 * 1024;

	static WeakReference<AWebView>? _web;

	/// <summary>Last main-frame URL (bridge calls arrive on a background thread and must not touch the WebView).</summary>
	public static volatile string? CurrentUrl;

	public static void AttachWebView(AWebView webView) => _web = new WeakReference<AWebView>(webView);

	static bool Trusted => InstitutionConfig.IsTrustedUrl(CurrentUrl);

	/// <summary>Injected after every Sikkhaloy page load (idempotent).</summary>
	public const string PageScript =
		"(function(){if(window.__msucmApp)return;var B=window.MsucmApp;if(!B)return;window.__msucmApp=1;" +
		"window.sikkhaloyNativePush={platform:'fcm',token:function(){try{return B.pushToken()||'';}catch(e){return '';}}};" +
		"try{window.dispatchEvent(new Event('sikkhaloy-native-push'));}catch(e){}" +
		"document.addEventListener('click',function(e){var t=e.target,a=t&&t.closest?t.closest('a[href]'):null;if(!a||a.target!=='_blank')return;" +
		"var h=a.href||'';if(!/^https:\\/\\/([a-z0-9-]+\\.)*sikkhaloy\\.com(\\/|$)/i.test(h))return;e.preventDefault();e.stopImmediatePropagation();location.href=h;},true);" +
		// window.print -> native print (beforeprint now; afterprint is dispatched by the app when the print UI closes)
		"try{window.print=function(){try{window.dispatchEvent(new Event('beforeprint'));}catch(e){}try{B.print(document.title||'MSUCM');}catch(e){}};}catch(e){}" +
		// <a href=blob:|data: download> (also programmatic a.click()) -> read the blob, hand it to the app
		"function save(href,name){fetch(href).then(function(r){return r.blob();}).then(function(b){return new Promise(function(res,rej){" +
		"var fr=new FileReader();fr.onload=function(){res([fr.result,b.type]);};fr.onerror=rej;fr.readAsDataURL(b);});})" +
		".then(function(v){var d=String(v[0]||''),i=d.indexOf(',');B.saveFile(name||'',v[1]||'',i>=0?d.substring(i+1):'');})" +
		".catch(function(){try{B.toast('ফাইলটি ডাউনলোড করা যায়নি / Download failed');}catch(e){}});}" +
		"document.addEventListener('click',function(e){var t=e.target,a=t&&t.closest?t.closest('a[href]'):null;if(!a)return;" +
		"var h=a.getAttribute('href')||'';if(!/^(blob:|data:)/i.test(h))return;e.preventDefault();e.stopImmediatePropagation();" +
		"save(a.href,a.getAttribute('download')||'');},true);" +
		"})();";

	[JavascriptInterface]
	[Export("pushToken")]
	public string PushToken() => AppPush.Token ?? "";

	/// <summary>Opens a Sikkhaloy page in this WebView (notification tap, or a login link that asked for a new window).</summary>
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
		if (_web is null || !_web.TryGetTarget(out var view) || !Trusted)
			return;
		MainThread.BeginInvokeOnMainThread(() =>
		{
			try { view.EvaluateJavascript("try{window.dispatchEvent(new Event('sikkhaloy-native-push'));}catch(e){}", null); }
			catch { }
		});
	}

	[JavascriptInterface]
	[Export("print")]
	public void Print(string? title)
	{
		if (!Trusted)
			return;
		MainThread.BeginInvokeOnMainThread(() => AppPrint.PrintCurrentWebView(title));
	}

	[JavascriptInterface]
	[Export("toast")]
	public void ShowToast(string? message)
	{
		if (!Trusted || string.IsNullOrWhiteSpace(message))
			return;
		MainThread.BeginInvokeOnMainThread(() =>
		{
			try { Toast.MakeText(Android.App.Application.Context, message, ToastLength.Long)?.Show(); } catch { }
		});
	}

	[JavascriptInterface]
	[Export("saveFile")]
	public void SaveFile(string? name, string? mime, string? base64)
	{
		if (!Trusted || string.IsNullOrEmpty(base64))
			return;

		try
		{
			var bytes = Convert.FromBase64String(base64);
			if (bytes.Length == 0 || bytes.Length > MaxBytes)
				throw new InvalidOperationException("size");

			mime = string.IsNullOrWhiteSpace(mime) ? "application/octet-stream" : mime.Split(';')[0].Trim();
			var fileName = AppDownloadListener.Sanitize(string.IsNullOrWhiteSpace(name) ? AppDownloadListener.DefaultName(mime) : name);
			var ctx = Android.App.Application.Context;
			AUri? uri;

			if (Build.VERSION.SdkInt >= BuildVersionCodes.Q)
			{
				// Android 10+: public Downloads/MSUCM via MediaStore (no storage permission)
				var values = new ContentValues();
				values.Put(MediaStore.IMediaColumns.DisplayName, fileName);
				values.Put(MediaStore.IMediaColumns.MimeType, mime);
				values.Put(MediaStore.IMediaColumns.RelativePath, Environment.DirectoryDownloads + "/" + Folder);
				uri = ctx.ContentResolver?.Insert(MediaStore.Downloads.ExternalContentUri, values);
				if (uri is null)
					throw new InvalidOperationException("insert");
				using var output = ctx.ContentResolver!.OpenOutputStream(uri) ?? throw new InvalidOperationException("stream");
				output.Write(bytes, 0, bytes.Length);
			}
			else
			{
				// Android 9 and older: app cache + FileProvider, opened/shared from there (no storage permission)
				var dir = new JFile(ctx.CacheDir, "downloads");
				if (!dir.Exists())
					dir.Mkdirs();
				AppWebChromeClient.CleanupOldFiles(dir);
				var file = new JFile(dir, fileName);
				System.IO.File.WriteAllBytes(file.AbsolutePath, bytes);
				uri = AndroidFileProvider.GetUriForFile(ctx, ctx.PackageName + ".webviewfileprovider", file);
			}

			MainThread.BeginInvokeOnMainThread(() => Opened(uri, mime, fileName));
		}
		catch (Exception)
		{
			MainThread.BeginInvokeOnMainThread(() =>
			{
				try { Toast.MakeText(Android.App.Application.Context, "ফাইলটি সেভ করা যায়নি / Could not save the file", ToastLength.Long)?.Show(); } catch { }
			});
		}
	}

	static void Opened(AUri? uri, string mime, string fileName)
	{
		var ctx = Platform.CurrentActivity ?? (Context)Android.App.Application.Context;
		var where = Build.VERSION.SdkInt >= BuildVersionCodes.Q ? $"Downloads/{Folder}/{fileName}" : fileName;
		try { Toast.MakeText(ctx, "সেভ হয়েছে / Saved: " + where, ToastLength.Long)?.Show(); } catch { }

		if (uri is null)
			return;
		try
		{
			var view = new Intent(Intent.ActionView);
			view.SetDataAndType(uri, mime);
			view.AddFlags(ActivityFlags.GrantReadUriPermission | ActivityFlags.NewTask);
			if (ctx.PackageManager is not null && view.ResolveActivity(ctx.PackageManager) is not null)
				ctx.StartActivity(view);
		}
		catch { }
	}

	internal static AWebView? WebView => _web is not null && _web.TryGetTarget(out var w) && w.Handle != IntPtr.Zero ? w : null;
}

/// <summary>
/// http(s) downloads from the WebView via Android DownloadManager (status notification shown by the system).
/// Keeps the session cookies so authenticated portal downloads work. blob:/data: links are handled by
/// <see cref="AppBridge"/> through the injected page script.
/// </summary>
public sealed class AppDownloadListener : Java.Lang.Object, IDownloadListener
{
	public void OnDownloadStart(string? url, string? userAgent, string? contentDisposition, string? mimeType, long contentLength)
	{
		try
		{
			if (string.IsNullOrWhiteSpace(url))
				return;

			if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
				&& !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
			{
				// blob:/data: that bypassed the page script (e.g. a non-Sikkhaloy page)
				Toast.MakeText(Android.App.Application.Context, "এই ফাইলটি অ্যাপে সরাসরি ডাউনলোড করা যায় না / Cannot download this file here", ToastLength.Long)?.Show();
				return;
			}

			var activity = Platform.CurrentActivity;
			if (activity is null)
				return;

			var fileName = Sanitize(GuessFileName(url, contentDisposition, mimeType));
			var request = new DownloadManager.Request(AUri.Parse(url)!);
			if (!string.IsNullOrEmpty(mimeType))
				request.SetMimeType(mimeType);
			if (!string.IsNullOrEmpty(userAgent))
				request.AddRequestHeader("User-Agent", userAgent);
			var cookies = CookieManager.Instance?.GetCookie(url);
			if (!string.IsNullOrEmpty(cookies))
				request.AddRequestHeader("Cookie", cookies);

			request.SetTitle(fileName);
			request.SetDescription("MSUCM");
			request.SetNotificationVisibility(DownloadVisibility.VisibleNotifyCompleted);
			if (Build.VERSION.SdkInt >= BuildVersionCodes.Q)
				request.SetDestinationInExternalPublicDir(Environment.DirectoryDownloads, "MSUCM/" + fileName); // no permission on 10+
			else
				request.SetDestinationInExternalFilesDir(activity, Environment.DirectoryDownloads, fileName); // app folder, no permission

			var dm = (DownloadManager?)activity.GetSystemService(Context.DownloadService);
			if (dm is null)
				throw new InvalidOperationException("DownloadManager not available");
			dm.Enqueue(request);
			Toast.MakeText(activity, "ডাউনলোড শুরু হয়েছে / Download started: " + fileName, ToastLength.Short)?.Show();
		}
		catch (Exception)
		{
			try { Toast.MakeText(Android.App.Application.Context, "ডাউনলোড করা যায়নি / Download failed", ToastLength.Long)?.Show(); } catch { }
		}
	}

	static string GuessFileName(string url, string? contentDisposition, string? mimeType)
	{
		try
		{
			var guessed = URLUtil.GuessFileName(url, contentDisposition, mimeType);
			if (!string.IsNullOrWhiteSpace(guessed))
				return guessed;
		}
		catch { }
		return DefaultName(mimeType);
	}

	internal static string DefaultName(string? mimeType)
	{
		var ext = mimeType switch
		{
			"application/pdf" => ".pdf",
			"image/png" => ".png",
			"image/jpeg" => ".jpg",
			"text/csv" => ".csv",
			"application/msword" => ".doc",
			"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet" => ".xlsx",
			"application/vnd.ms-excel" => ".xls",
			_ => ""
		};
		return $"msucm_{DateTime.Now:yyyyMMdd_HHmmss}{ext}";
	}

	internal static string Sanitize(string name)
	{
		foreach (var c in Path.GetInvalidFileNameChars())
			name = name.Replace(c, '_');
		name = name.Trim().TrimStart('.');
		if (name.Length > 120)
			name = name[^120..];
		return string.IsNullOrWhiteSpace(name) ? DefaultName(null) : name;
	}
}

/// <summary>Prints the WebView via Android PrintManager (printer or "Save as PDF").</summary>
public static class AppPrint
{
	public static void PrintCurrentWebView(string? title)
	{
		try
		{
			var activity = Platform.CurrentActivity;
			var web = AppBridge.WebView;
			if (activity is null || web is null)
				return;

			var printManager = (PrintManager?)activity.GetSystemService(Context.PrintService);
			if (printManager is null)
				return;

			var job = Sanitize(title);
			var adapter = new AfterPrintAdapter(web.CreatePrintDocumentAdapter(job), web);
			printManager.Print(job, adapter, new PrintAttributes.Builder().Build());
		}
		catch (Exception)
		{
			try { Toast.MakeText(Android.App.Application.Context, "প্রিন্ট করা যায়নি / Print failed", ToastLength.Long)?.Show(); } catch { }
		}
	}

	static string Sanitize(string? title)
	{
		var t = string.IsNullOrWhiteSpace(title) ? "MSUCM" : title.Trim();
		foreach (var c in Path.GetInvalidFileNameChars())
			t = t.Replace(c, '_');
		return t.Length > 60 ? t[..60] : t;
	}

	/// <summary>
	/// Delegates to the WebView's adapter and fires the page's "afterprint" when the print UI is closed, so the
	/// Sikkhaloy print helpers remove their temporary print styles only after the document was rendered.
	/// </summary>
	sealed class AfterPrintAdapter : PrintDocumentAdapter
	{
		readonly PrintDocumentAdapter _inner;
		readonly WeakReference<AWebView> _web;

		public AfterPrintAdapter(PrintDocumentAdapter inner, AWebView web)
		{
			_inner = inner;
			_web = new WeakReference<AWebView>(web);
		}

		public override void OnStart() => _inner.OnStart();

		public override void OnLayout(PrintAttributes? oldAttributes, PrintAttributes? newAttributes, CancellationSignal? cancellationSignal, LayoutResultCallback? callback, Bundle? extras)
			=> _inner.OnLayout(oldAttributes, newAttributes, cancellationSignal, callback, extras);

		public override void OnWrite(PageRange[]? pages, ParcelFileDescriptor? destination, CancellationSignal? cancellationSignal, WriteResultCallback? callback)
			=> _inner.OnWrite(pages, destination, cancellationSignal, callback);

		public override void OnFinish()
		{
			try { _inner.OnFinish(); } catch { }
			try
			{
				if (_web.TryGetTarget(out var w) && w.Handle != IntPtr.Zero)
					w.Post(() => { try { w.EvaluateJavascript("try{window.dispatchEvent(new Event('afterprint'));}catch(e){}", null); } catch { } });
			}
			catch { }
		}
	}
}
