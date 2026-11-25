using Microsoft.Extensions.Logging;

namespace MuhammadiyaCadetApp;

public static class MauiProgram
{
	public static MauiApp CreateMauiApp()
	{
		var builder = MauiApp.CreateBuilder();
		builder
			.UseMauiApp<App>()
			.ConfigureFonts(fonts =>
			{
				fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
				fonts.AddFont("OpenSans-Semibold.ttf", "OpenSansSemibold");
				fonts.AddFont("HindSiliguri-Regular.ttf", "HindSiliguri");
				fonts.AddFont("HindSiliguri-SemiBold.ttf", "HindSiliguriSemiBold");
				fonts.AddFont("HindSiliguri-Bold.ttf", "HindSiliguriBold");
				fonts.AddFont("fa-solid-900.ttf", "FASolid");
				fonts.AddFont("fa-brands-400.ttf", "FABrands");
			})
			.ConfigureMauiHandlers(handlers =>
			{
#if ANDROID
				handlers.AddHandler<RefreshView, WebRefreshViewHandler>();
#endif
			});

#if ANDROID
		Microsoft.Maui.Handlers.WebViewHandler.Mapper.AppendToMapping(
			"SikkhaloyAndroidWebView",
			(handler, view) =>
			{
				var webView = handler.PlatformView;
				if (webView is null)
					return;

				Try(() =>
				{
					var st = webView.Settings;
					st.JavaScriptEnabled = true;
					st.DomStorageEnabled = true;
					st.LoadsImagesAutomatically = true;
					st.MediaPlaybackRequiresUserGesture = false;
					st.SetGeolocationEnabled(true);
					st.SetSupportMultipleWindows(false);
					st.MixedContentMode = Android.Webkit.MixedContentHandling.CompatibilityMode;
				});
				Try(() => Android.Webkit.CookieManager.Instance?.SetAcceptThirdPartyCookies(webView, true));
				Try(() =>
				{
					webView.AddJavascriptInterface(new PullBridge(), PullBridge.Name);
					PullBridge.AttachWebView(webView);
				});
				Try(() =>
				{
					webView.AddJavascriptInterface(new AppBridge(), AppBridge.Name);
					AppBridge.AttachWebView(webView);
				});

				if (handler is Microsoft.Maui.Handlers.WebViewHandler webViewHandler)
				{
					Try(() => webView.SetWebViewClient(new AppWebViewClient(webViewHandler)));
					Try(() => webView.SetWebChromeClient(new AppWebChromeClient(webViewHandler)));
				}

				Try(() => webView.SetDownloadListener(new AppDownloadListener()));
			});
#endif

#if DEBUG
		builder.Logging.AddDebug();
#endif

		return builder.Build();
	}

	static void Try(Action action)
	{
		try
		{
			action();
		}
		catch (Exception ex)
		{
			System.Diagnostics.Debug.WriteLine("WebView setup: " + ex);
		}
	}
}
