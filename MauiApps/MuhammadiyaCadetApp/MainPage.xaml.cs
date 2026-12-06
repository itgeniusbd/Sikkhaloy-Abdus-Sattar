using Microsoft.Maui.Controls.Shapes;

namespace MuhammadiyaCadetApp;

public partial class MainPage : ContentPage
{
	private enum Tab { Home, Contact, Login, Features }

	private const string HybridHost = "hybrid.sikkhaloy.com";

	private bool _loaded;
	private Tab _tab = Tab.Home;
	// True while the logged-in portal is shown: the site then draws its own navigation, so the native
	// tab bar is hidden; public pages (/, /login, ...) show it again.
	private bool _panel;
	// host+path of the first portal page after login (the dashboard): "back" there leaves the app
	// instead of returning to the login form.
	private string? _panelHome;
	private string? _currentUrl;
	private string? _failedUrl;
	private int _refreshId;

	// Startup / load failsafe: never leave the user on a blank or splash-like screen.
	private const int LoadTimeoutSeconds = 15;
	private int _loadId;
	private bool _contentShown;
	private bool _loadError;
	private string? _loadingUrl;
	private WebView? _web;
	private WebView Web => _web ??= Browser;

	// Paths on hybrid.sikkhaloy.com that are public (everything else there is the logged-in portal).
	private static readonly string[] PublicPaths =
	[
		"", "/login", "/logout", "/forgot", "/forgot-password", "/reset-password", "/register", "/signup",
		"/privacy", "/privacy-policy", "/terms", "/about", "/contact",
	];

	// Injected into every page (window.HybridApp bridge):
	//  - tells the native pull-to-refresh whether a pull may start: only at the very top of the page, no
	//    popup open, touch not inside a scrolled list, and not inside the portal (it has its own refresh);
	//  - reports portal mode + URL whenever the DOM/URL changes (Blazor navigates without page loads).
	private const string PageScript =
		"(function(){if(window.__hsApp)return;window.__hsApp=1;var B=window.HybridApp;if(!B||!B.set)return;var last=null,ls=null;" +
		"function send(v){if(v!==last){last=v;try{B.set(v?'1':'0');}catch(e){}}}" +
		// Absolute top only: window/document AND every nested scrollable (portal lists, etc.)
		"function top(){var y=(window.scrollY||document.documentElement.scrollTop||document.body.scrollTop||0);if(y>1)return false;" +
		"var nodes=document.querySelectorAll('.app-content,.sp-main,main,.overflow-auto,.overflow-y-auto,[data-scroll]');" +
		"for(var i=0;i<nodes.length;i++){if((nodes[i].scrollTop||0)>1)return false;}" +
		"var all=document.querySelectorAll('*');for(var j=0;j<Math.min(all.length,80);j++){var el=all[j];if(!el||el===document.body||el===document.documentElement)continue;" +
		"try{var s=getComputedStyle(el);if(/(auto|scroll)/.test(s.overflowY)&&el.scrollHeight>el.clientHeight+2&&el.scrollTop>1)return false;}catch(e){}}" +
		"return true;}" +
		"function modal(){return !!document.querySelector('dialog[open],[aria-modal=\"true\"]:not([hidden]),.modal.open,.modal.show,.sheet.open,.lightbox.open');}" +
		"function sitePtr(){return !!document.querySelector('.app-content,.sp-main');}" +
		"function panel(){return !!document.querySelector('.sp-app,.sp-bottom,.app-content,.sp-main');}" +
		"function inner(e){for(;e&&e.nodeType===1&&e!==document.body&&e!==document.documentElement;e=e.parentElement){var s=getComputedStyle(e);" +
		"if(/(auto|scroll)/.test(s.overflowY)&&e.scrollHeight>e.clientHeight+1&&e.scrollTop>0)return true;}return false;}" +
		"function base(){send(top()&&!modal()&&!sitePtr());}" +
		"function report(){var p=panel()?'1':'0',u=location.href,k=p+'|'+u;if(k!==ls){ls=k;try{B.state(p,u);}catch(e){}}base();}" +
		"var o={capture:true,passive:true};" +
		"document.addEventListener('touchstart',function(ev){send(top()&&!modal()&&!sitePtr()&&!inner(ev.target));},o);" +
		"document.addEventListener('touchmove',function(){if(!top())send(false);},o);" +
		"document.addEventListener('touchend',base,o);document.addEventListener('touchcancel',base,o);" +
		"window.addEventListener('scroll',function(){send(top()&&!modal()&&!sitePtr());},o);" +
		"document.addEventListener('scroll',function(){send(top()&&!modal()&&!sitePtr());},o);" +
		"try{new MutationObserver(function(){clearTimeout(window.__hsT);window.__hsT=setTimeout(report,150);}).observe(document.documentElement,{childList:true,subtree:true});}catch(e){}" +
		"window.addEventListener('popstate',report);window.addEventListener('hashchange',report);setInterval(report,800);" +
		// Print: route window.print to the native PrintManager
		"try{window.print=function(){try{B.print();}catch(e){}};}catch(e){}" +
		"window.sikkhaloyNativePush={platform:'fcm',token:function(){try{return B.pushToken()||'';}catch(e){return '';}}};" +
		"try{window.dispatchEvent(new Event('sikkhaloy-native-push'));}catch(e){}" +
		"report();})();";

	public MainPage()
	{
		InitializeComponent();
		FitHeaderLogo();
		SizeChanged += (_, _) => { FitHeaderLogo(); FitHeaderNames(); FitPublicPageAlign(); };
		ApplyInstitutionCopy();
		StartHeaderMotion();
		BuildHomeRows();
		BuildContactCards();
		BuildFeatureCards();
		WireTab(TabHome, ShowHome);
		WireTab(TabContact, ShowContact);
		WireTab(TabLogin, ShowLogin);
		WireTab(TabFeatures, ShowFeatures);
		ShowTab(Tab.Home);

#if ANDROID
		PullState.PageStateChanged += OnPageState;
		WebLoadEvents.Progress += OnLoadProgress;
		WebLoadEvents.ContentVisible += OnContentVisible;
		WebLoadEvents.MainFrameError += OnMainFrameError;
		WebLoadEvents.RendererGone += OnRendererGone;
#endif
		Connectivity.Current.ConnectivityChanged += OnConnectivityChanged;
	}

	protected override void OnAppearing()
	{
		base.OnAppearing();
		FitHeaderLogo();
		FitHeaderNames();
		FitPublicPageAlign();
		if (_loaded)
			return;

		_loaded = true;
		// Always try to load: the network state can be misreported (VPN, Chromebook, captive Wi-Fi...).
		// A real failure shows the retry page (Navigated failure or the 15 s failsafe).
#if ANDROID
		if (AppPush.PendingUrl is string pending && InstitutionConfig.IsTrustedUrl(pending))
		{
			AppPush.PendingUrl = null;
			ShowWeb();
			Load(pending);
			return;
		}
#endif
		ShowHome();
	}

	/// <summary>
	/// Keeps the seal below the status bar, with space on every side, so the circle is not clipped.
	/// The header itself stays one solid green, including behind the clock.
	/// </summary>
	void StartHeaderMotion()
	{
		Ripple(WaveA, 0);
		Ripple(WaveB, 560);
		Ripple(WaveC, 1120);
		var pill = new Animation(v => TrustPill.StrokeDashOffset = v, 0, 30);
		pill.Commit(this, "TrustBorderSpin", 16, 1600, Easing.Linear, repeat: () => true);
	}

	void Ripple(Border wave, int delayMs)
	{
		wave.AnchorX = 0.5;
		wave.AnchorY = 0.5;
		wave.Scale = 1;
		wave.Opacity = 0;
		Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(delayMs), () =>
		{
			var anim = new Animation(t =>
			{
				wave.Scale = 1 + (t * 0.42);
				wave.Opacity = (1 - t) * 0.9;
			});
			anim.Commit(wave, "Ripple" + delayMs, 16, 1680, Easing.CubicOut, repeat: () => true);
		});
	}

	void FitHeaderLogo()
	{
		var inset = StatusBarInset();
		var pad = new Thickness(6, Math.Max(2, (inset > 0 ? inset : 6) - 16), 6, 0);
		if (Math.Abs(HeaderRow.Padding.Top - pad.Top) < 0.5
			&& Math.Abs(HeaderRow.Padding.Left - pad.Left) < 0.5
			&& Math.Abs(HeaderRow.Padding.Bottom - pad.Bottom) < 0.5)
			return;
		HeaderRow.Padding = pad;
	}

	bool _fittingHeaderNames;

	void FitHeaderNames()
	{
		if (_fittingHeaderNames)
			return;

		var width = HeaderNameBn.Width;
		if (width <= 1 && HeaderNameBn.Parent is VisualElement parent)
			width = parent.Width;
		if (width <= 1)
			return;

		_fittingHeaderNames = true;
		try
		{
			// Same 90% column target as Darul Huda 1.0.4 so long names stay inside the marked edge.
			var target = Math.Max(1, Math.Min(width * 0.90, width - 24));
			HeaderNameBn.Text = InstitutionConfig.AppName;
			HeaderNameEn.Text = InstitutionConfig.AppNameEn;
			HeaderNameBn.LineHeight = 1;
			HeaderNameEn.LineHeight = 1;
			FitLabelToColumnWidth(HeaderNameBn, target);
			FitLabelToColumnWidth(HeaderNameEn, target);
			var bnW = MeasureLabelWidth(HeaderNameBn);
			var enW = MeasureLabelWidth(HeaderNameEn);
			var msg = $"Header names fitted col={width:0.0} target={target:0.0} ratio={target / width:0.000} bnFont={HeaderNameBn.FontSize:0.00} enFont={HeaderNameEn.FontSize:0.00} bnLines={HeaderNameBn.MaxLines} enLines={HeaderNameEn.MaxLines} bnW={bnW:0.0} enW={enW:0.0} dW={Math.Abs(bnW - enW):0.00}";
			System.Diagnostics.Debug.WriteLine(msg);
#if ANDROID
			Android.Util.Log.Info("MSUCM", msg);
#endif
		}
		finally
		{
			_fittingHeaderNames = false;
		}
	}

	static void FitLabelToColumnWidth(Label label, double targetWidth)
	{
		var raw = (label.Text ?? "").Replace("\n", " ").Trim();
		label.Text = raw;
		label.FontAutoScalingEnabled = false;
		label.CharacterSpacing = 0;
		label.LineHeight = 1;
		label.LineBreakMode = LineBreakMode.NoWrap;
		label.MaxLines = 1;

		var needed = EstimateFontForWidth(label, targetWidth);
		var twoLines = needed < 11 && raw.Contains(' ');
		if (!twoLines)
		{
			label.MaxLines = 1;
			label.LineBreakMode = LineBreakMode.NoWrap;
			ApplyFontAndSpacing(label, targetWidth, min: 11, max: 46);
			if (MeasureLabelWidth(label) > targetWidth + 0.4 && raw.Contains(' '))
				twoLines = true;
		}

		if (twoLines)
		{
			label.CharacterSpacing = 0;
			label.Text = BalanceTwoLines(label, raw);
			label.LineBreakMode = LineBreakMode.WordWrap;
			label.MaxLines = 2;
			label.LineHeight = 1;
			ApplyFontAndSpacing(label, targetWidth, min: 11, max: 28);
		}
	}

	static void ApplyFontAndSpacing(Label label, double targetWidth, double min, double max)
	{
		var font = label.FontSize > 0 ? label.FontSize : 18;
		for (var i = 0; i < 3; i++)
		{
			label.FontSize = font;
			var measured = MeasureLabelWidth(label);
			if (measured <= 0.5)
				return;
			font = Math.Clamp(font * targetWidth / measured, min, max);
		}

		label.FontSize = font;
		var width = MeasureLabelWidth(label);
		if (width > targetWidth + 0.4)
		{
			font = Math.Clamp(font * targetWidth / Math.Max(width, 0.5), min, max);
			label.FontSize = font;
			width = MeasureLabelWidth(label);
		}

		if (width > 0.5 && width < targetWidth - 0.4)
		{
			var longest = (label.Text ?? "").Split('\n').OrderByDescending(s => s.Length).FirstOrDefault() ?? "";
			var gaps = Math.Max(1, longest.Length - 1);
			label.CharacterSpacing = (targetWidth - width) / gaps;
		}
	}

	static double EstimateFontForWidth(Label label, double targetWidth)
	{
		var font = label.FontSize > 0 ? label.FontSize : 18;
		for (var i = 0; i < 3; i++)
		{
			label.FontSize = font;
			var measured = MeasureLabelWidth(label);
			if (measured <= 0.5)
				return font;
			font *= targetWidth / measured;
		}
		return font;
	}

	static string BalanceTwoLines(Label probe, string raw)
	{
		var parts = raw.Split(' ', StringSplitOptions.RemoveEmptyEntries);
		if (parts.Length < 2)
			return raw;

		var saved = probe.Text;
		var best = raw;
		var bestScore = double.MaxValue;
		for (var i = 1; i < parts.Length; i++)
		{
			var left = string.Join(" ", parts, 0, i);
			var right = string.Join(" ", parts, i, parts.Length - i);
			probe.Text = left;
			var w1 = MeasureLabelWidth(probe);
			probe.Text = right;
			var w2 = MeasureLabelWidth(probe);
			var score = Math.Abs(w1 - w2);
			if (score < bestScore)
			{
				bestScore = score;
				best = left + "\n" + right;
			}
		}
		probe.Text = saved;
		return best;
	}

	static double MeasureLabelWidth(Label label)
	{
		var size = label.Measure(double.PositiveInfinity, double.PositiveInfinity);
		return size.Width;
	}

	void FitPublicPageAlign()
	{
		if (HomeView.Height > 1)
			HomeAlign.MinimumHeightRequest = HomeView.Height;
		if (ContactView.Height > 1)
			ContactAlign.MinimumHeightRequest = ContactView.Height;
	}

	static double StatusBarInset()
	{
#if ANDROID
		try
		{
			var density = DeviceDisplay.MainDisplayInfo.Density;
			if (density < 1)
				density = 1;

			var activity = Microsoft.Maui.ApplicationModel.Platform.CurrentActivity;
			var insets = activity?.Window?.DecorView?.RootWindowInsets;
			if (insets is not null)
			{
				var topPx = OperatingSystem.IsAndroidVersionAtLeast(30)
					? insets.GetInsets(Android.Views.WindowInsets.Type.StatusBars()).Top
					: insets.SystemWindowInsetTop;
				if (topPx > 0)
					return topPx / density;
			}

			var resId = activity?.Resources?.GetIdentifier("status_bar_height", "dimen", "android") ?? 0;
			if (resId > 0 && activity?.Resources is not null)
			{
				var px = activity.Resources.GetDimensionPixelSize(resId);
				if (px > 0)
					return px / density;
			}
		}
		catch (Exception ex)
		{
			System.Diagnostics.Debug.WriteLine("Header inset: " + ex.Message);
		}
#endif
		return 0;
	}

	/// <summary>Loads a URL in the WebView and arms the 15 s failsafe.</summary>
	private void Load(string url)
	{
		try
		{
			StartLoadWatch(url);
			Web.Source = new UrlWebViewSource { Url = url };
		}
		catch
		{
			ShowOffline(url);
		}
	}

	private void StartLoadWatch(string? url)
	{
		_contentShown = false;
		_loadError = false;
		_loadingUrl = url;
		var id = ++_loadId;
		SetProgress(5);
		Dispatcher.DispatchDelayed(TimeSpan.FromSeconds(LoadTimeoutSeconds), () =>
		{
			if (id != _loadId || _contentShown || OfflineView.IsVisible || !WebHost.IsVisible)
				return;
			ShowOffline(url ?? _currentUrl, timedOut: true);
		});
	}

	private void MarkContentShown()
	{
		_contentShown = true;
		LoadingIndicator.IsVisible = false;
		LoadingIndicator.IsRunning = false;
	}

	private void SetProgress(int p)
	{
		try
		{
			if (p >= 100)
			{
				PageProgress.IsVisible = false;
				PageProgress.Progress = 0;
				return;
			}
			PageProgress.IsVisible = true;
			PageProgress.Progress = Math.Clamp(p, 5, 100) / 100.0;
		}
		catch
		{
		}
	}

	private void OnLoadProgress(int p)
	{
		Dispatcher.Dispatch(() =>
		{
			SetProgress(p);
			if (p >= 70 && !_loadError)
				MarkContentShown();
		});
	}

	private void OnContentVisible() => Dispatcher.Dispatch(() =>
	{
		if (!_loadError)
			MarkContentShown();
	});

	private void OnMainFrameError(string kind, string? url)
	{
		Dispatcher.Dispatch(() =>
		{
			// only the page itself counts (a broken image on another host must not block the page)
			if (!SameHost(url, _loadingUrl ?? _currentUrl))
				return;
			_loadError = true;
			ShowOffline(_loadingUrl ?? url, ssl: kind == "ssl");
		});
	}

	private static bool SameHost(string? a, string? b) =>
		Uri.TryCreate(a, UriKind.Absolute, out var ua) && Uri.TryCreate(b, UriKind.Absolute, out var ub)
		&& string.Equals(ua.Host, ub.Host, StringComparison.OrdinalIgnoreCase);

	// Android killed the WebView renderer (low memory / WebView update): build a fresh WebView and reload.
	private void OnRendererGone()
	{
		Dispatcher.Dispatch(() =>
		{
			try
			{
				var url = _currentUrl ?? InstitutionConfig.LoginUrl;
				var old = _web ?? Browser;
				old.Navigating -= OnNavigating;
				old.Navigated -= OnNavigated;
				var fresh = new WebView { HorizontalOptions = LayoutOptions.Fill, VerticalOptions = LayoutOptions.Fill };
				fresh.Navigating += OnNavigating;
				fresh.Navigated += OnNavigated;
				Refresher.Content = fresh;
				_web = fresh;
				try { old.Handler?.DisconnectHandler(); } catch { }
				Load(url);
			}
			catch
			{
				ShowOffline(_currentUrl);
			}
		});
	}

	// ------------------------------------------------------------------ navigation

	private void ShowHome()
	{
		if (_panel)
			return;
		SharedHeader.IsVisible = true;
		HomeView.IsVisible = true;
		FeaturesView.IsVisible = false;
		ContactView.IsVisible = false;
		WebHost.IsVisible = false;
		OfflineView.IsVisible = false;
		ShowTab(Tab.Home);
	}

	private void ShowFeatures()
	{
		if (_panel)
			return;
		SharedHeader.IsVisible = true;
		HomeView.IsVisible = false;
		FeaturesView.IsVisible = true;
		ContactView.IsVisible = false;
		WebHost.IsVisible = false;
		OfflineView.IsVisible = false;
		ShowTab(Tab.Features);
	}

	private void ShowContact()
	{
		if (_panel)
			return;
		SharedHeader.IsVisible = true;
		HomeView.IsVisible = false;
		FeaturesView.IsVisible = false;
		ContactView.IsVisible = true;
		WebHost.IsVisible = false;
		OfflineView.IsVisible = false;
		ShowTab(Tab.Contact);
	}

	private void ShowLogin()
	{
		ShowWeb();
		ShowTab(Tab.Login);
		if (string.IsNullOrWhiteSpace(_currentUrl) || !InstitutionConfig.IsHybridUrl(_currentUrl))
			Load(InstitutionConfig.LoginUrl);
		else if (Web.Source is null)
			Load(InstitutionConfig.LoginUrl);
	}

	private void ShowWeb()
	{
		SharedHeader.IsVisible = false;
		HomeView.IsVisible = false;
		FeaturesView.IsVisible = false;
		ContactView.IsVisible = false;
		WebHost.IsVisible = true;
	}

	private void Go(string url, Tab tab)
	{
		if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && !IsInApp(uri))
		{
			OpenExternal(uri);
			return;
		}

		OfflineView.IsVisible = false;
		ShowWeb();
		ShowTab(tab);
		Load(url);
	}

	private void OnCallBranch(string phone) => OpenExternal(new Uri("tel:" + phone));
	private void OnSupportPhoneTapped(object? sender, TappedEventArgs e) => OnCallBranch("01911943839");

	private static bool IsInApp(Uri uri) =>
		(uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp) && InstitutionConfig.IsAllowedHost(uri.Host);

	private void OnNavigating(object? sender, WebNavigatingEventArgs e)
	{
		if (Uri.TryCreate(e.Url, UriKind.Absolute, out var uri))
		{
			var scheme = uri.Scheme.ToLowerInvariant();
			if (scheme is "http" or "https")
			{
				if (!InstitutionConfig.IsAllowedHost(uri.Host))
				{
					e.Cancel = true; // other websites open in the phone's browser / apps
					OpenExternal(uri);
					return;
				}

				if (scheme == "http")
				{
					// cleartext is disabled: upgrade our own links to https
					e.Cancel = true;
					var https = new UriBuilder(uri) { Scheme = Uri.UriSchemeHttps, Port = -1 }.Uri.ToString();
					Dispatcher.Dispatch(() => Load(https));
					return;
				}
			}
			else if (scheme is not ("about" or "data" or "blob" or "javascript" or "file"))
			{
				e.Cancel = true; // tel:, mailto:, sms:, whatsapp:, intent:, market: ...
				OpenExternal(uri);
				return;
			}
		}

		// a new page is starting: arm the failsafe (also covers links tapped inside the page)
		if (!e.Cancel && (e.NavigationEvent == WebNavigationEvent.NewPage || e.NavigationEvent == WebNavigationEvent.Refresh)
			&& !string.Equals(e.Url, _loadingUrl, StringComparison.OrdinalIgnoreCase))
			StartLoadWatch(e.Url);

		// while pull-to-refresh is spinning, its own spinner is enough
		var show = !Refresher.IsRefreshing;
		LoadingIndicator.IsVisible = show;
		LoadingIndicator.IsRunning = show;
	}

	private static async void OpenExternal(Uri uri)
	{
		try
		{
			if (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
				await Microsoft.Maui.ApplicationModel.Browser.Default.OpenAsync(uri, BrowserLaunchMode.External);
			else
				await Launcher.Default.OpenAsync(uri);
		}
		catch
		{
			// no app can handle this link
		}
	}

	private void OnRefreshing(object? sender, EventArgs e)
	{
		var url = _currentUrl;
		if (string.IsNullOrWhiteSpace(url) || !url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
			url = InstitutionConfig.LoginUrl;

		// Reload the current page with a plain GET (never re-posts a form); drop any #fragment so it really reloads.
		var hash = url.IndexOf('#');
		if (hash >= 0)
			url = url[..hash];
		OfflineView.IsVisible = false;
		Load(url);

		// safety net: never leave the spinner running if no Navigated event arrives
		var id = ++_refreshId;
		Dispatcher.DispatchDelayed(TimeSpan.FromSeconds(20), () =>
		{
			if (id == _refreshId && Refresher.IsRefreshing)
				Refresher.IsRefreshing = false;
		});
	}

	private async void OnNavigated(object? sender, WebNavigatedEventArgs e)
	{
		LoadingIndicator.IsVisible = false;
		LoadingIndicator.IsRunning = false;
		SetProgress(100);
		if (Refresher.IsRefreshing)
			Refresher.IsRefreshing = false; // finished or failed: stop the pull-to-refresh spinner

		if (e.Result == WebNavigationResult.Cancel)
			return;

		if (e.Result is WebNavigationResult.Failure or WebNavigationResult.Timeout)
		{
			_loadId++; // failsafe no longer needed: the retry page is shown now
			ShowOffline(e.Url);
			return;
		}

		if (_loadError)
			return; // TLS error page stays (the WebView reports an empty page as "finished")

		_contentShown = true;
		_loadId++;

		OfflineView.IsVisible = false;
		_failedUrl = null;
		_currentUrl = e.Url;

		// First guess from the URL, so the bar switches immediately; the injected script confirms from the page.
		SetPanelMode(IsPanelPath(e.Url));
		if (!_panel && WebHost.IsVisible)
			ShowTab(TabFor(e.Url));

		try
		{
			await Web.EvaluateJavaScriptAsync(PageScript);
		}
		catch
		{
		}
#if ANDROID
		try { PullBridge.SuppressSettledCalls(); } catch { }
		try { AppPush.RetryHeardWithCookies(); } catch { }
#endif
	}

	// Called from the page script (background thread) when portal mode or the URL changes.
	private void OnPageState(bool panelInDom, string? url)
	{
		try
		{
			Dispatcher.Dispatch(() =>
			{
				if (OfflineView.IsVisible)
					return;
				if (!string.IsNullOrWhiteSpace(url))
					_currentUrl = url;
				SetPanelMode(panelInDom || IsPanelPath(_currentUrl));
				if (!_panel && WebHost.IsVisible)
					ShowTab(TabFor(_currentUrl));
			});
		}
		catch
		{
		}
	}

	private void SetPanelMode(bool panel)
	{
		if (panel && !_panel)
			_panelHome = Key(_currentUrl);
		else if (!panel)
			_panelHome = null;

		_panel = panel;
		if (panel)
		{
			ShowWeb();
			TabBarBorder.IsVisible = false;
		}
		else if (!TabBarBorder.IsVisible)
		{
			TabBarBorder.IsVisible = true;
		}
	}


	/// <summary>
	/// Shikshalay Tutor opens inside this WebView (host is already allowed via *.sikkhaloy.com).
	/// Treat it as portal mode so the native tab bar stays hidden, same as the school portal.
	/// </summary>
	private static bool IsTutorHost(string? host) =>
		!string.IsNullOrEmpty(host)
		&& (host.Equals("tutor.sikkhaloy.com", StringComparison.OrdinalIgnoreCase)
			|| host.EndsWith(".tutor.sikkhaloy.com", StringComparison.OrdinalIgnoreCase)
			|| host.Equals("sikkhaloytutor.com", StringComparison.OrdinalIgnoreCase)
			|| host.EndsWith(".sikkhaloytutor.com", StringComparison.OrdinalIgnoreCase));

	private static bool IsPanelPath(string? url)
	{
		if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var u))
			return false;
		if (IsTutorHost(u.Host))
			return true;
		if (!u.Host.Equals(HybridHost, StringComparison.OrdinalIgnoreCase))
			return false;

		var p = u.AbsolutePath.TrimEnd('/');
		foreach (var pub in PublicPaths)
		{
			if (p.Equals(pub, StringComparison.OrdinalIgnoreCase))
				return false;
		}
		// framework/static files are never pages
		return !p.StartsWith("/_", StringComparison.Ordinal);
	}

	private static string? Key(string? url)
	{
		if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var u))
			return null;
		return (u.Host + u.AbsolutePath.TrimEnd('/')).ToLowerInvariant();
	}

	protected override bool OnBackButtonPressed()
	{
		if (!WebHost.IsVisible && _tab != Tab.Home)
		{
			ShowHome();
			return true;
		}

		if (OfflineView.IsVisible)
		{
			if (Web.CanGoBack)
			{
				OfflineView.IsVisible = false;
				Web.GoBack();
				return true;
			}
			return base.OnBackButtonPressed();
		}

		// On the portal's home (dashboard) going "back" would land on the login form or a pre-login page,
		// so leave the app instead (it stays logged in).
		if (_panel && _panelHome is not null && _panelHome == Key(_currentUrl))
			return base.OnBackButtonPressed();

		if (Web.CanGoBack)
		{
			Web.GoBack();
			return true;
		}

		return base.OnBackButtonPressed();
	}

	// ------------------------------------------------------------------ offline / error page

	private void ShowOffline(string? url, bool timedOut = false, bool ssl = false)
	{
		_failedUrl = !string.IsNullOrWhiteSpace(url) ? url : _currentUrl ?? InstitutionConfig.HomeUrl;
		LoadingIndicator.IsVisible = false;
		LoadingIndicator.IsRunning = false;
		SetProgress(100);
		if (Refresher.IsRefreshing)
			Refresher.IsRefreshing = false;

		bool offline;
		try { offline = Connectivity.Current.NetworkAccess == NetworkAccess.None; } catch { offline = false; }

		if (ssl)
		{
			OfflineTitle.Text = "নিরাপদ সংযোগ করা যায়নি";
			OfflineMessage.Text = "সার্ভারের সাথে নিরাপদ (HTTPS) সংযোগ স্থাপন করা যায়নি। ফোনের তারিখ/সময় ঠিক আছে কিনা দেখে আবার চেষ্টা করুন।\nA secure connection could not be made. Please check the device date/time and try again.";
		}
		else if (timedOut && !offline)
		{
			OfflineTitle.Text = "পেজ লোড হতে দেরি হচ্ছে";
			OfflineMessage.Text = "সংযোগ ধীর বা সার্ভার সাড়া দিচ্ছে না। আবার চেষ্টা করুন।\nThe page is taking too long to load. Please check your connection and tap Retry.";
		}
		else if (offline)
		{
			OfflineTitle.Text = "ইন্টারনেট সংযোগ নেই";
			OfflineMessage.Text = "অনুগ্রহ করে মোবাইল ডেটা বা Wi-Fi চালু করে আবার চেষ্টা করুন।\nNo internet connection. Please check your connection and try again.";
		}
		else
		{
			OfflineTitle.Text = "পেজটি লোড করা যায়নি";
			OfflineMessage.Text = "সার্ভারের সাথে সংযোগ করা যাচ্ছে না। একটু পরে আবার চেষ্টা করুন।\nThe page could not be loaded. Please try again.";
		}
		OfflineView.IsVisible = true;
	}

	private void OnRetryClicked(object? sender, EventArgs e) => Retry();

	private void Retry()
	{
		var url = _failedUrl ?? _currentUrl ?? InstitutionConfig.HomeUrl;

		OfflineView.IsVisible = false;
		LoadingIndicator.IsVisible = true;
		LoadingIndicator.IsRunning = true;
		Load(url);
	}

	private void OnConnectivityChanged(object? sender, ConnectivityChangedEventArgs e)
	{
		if (e.NetworkAccess == NetworkAccess.None)
			return;
		try
		{
			Dispatcher.Dispatch(() =>
			{
				if (OfflineView.IsVisible)
					Retry(); // connection is back: reload automatically
			});
		}
		catch
		{
		}
	}

	// ------------------------------------------------------------------ tab bar

	private static void Wire(Label label, Action action)
	{
		var tap = new TapGestureRecognizer();
		tap.Tapped += (_, _) => action();
		label.GestureRecognizers.Add(tap);
	}

	private static void WireTab(Border tab, Action action)
	{
		var tap = new TapGestureRecognizer();
		tap.Tapped += (_, _) => action();
		tab.GestureRecognizers.Add(tap);
	}

	// Font Awesome glyphs (square vector icons — Size sets both axes, AspectFit, never stretched)
	private const string GlyphHome = "\uf015";      // house
	private const string GlyphContact = "\uf095";   // phone (যোগাযোগ)
	private const string GlyphLogin = "\uf2f6";     // right-to-bracket
	private const string GlyphFeatures = "\uf03a";  // list

	private void ShowTab(Tab tab)
	{
		_tab = tab;
		MarkTab(TabHome, LblHome, IconHome, GlyphHome, tab == Tab.Home);
		MarkTab(TabLogin, LblLogin, IconLogin, GlyphLogin, tab == Tab.Login);
		MarkTab(TabContact, LblContact, IconContact, GlyphContact, tab == Tab.Contact);
		MarkTab(TabFeatures, LblFeatures, IconFeatures, GlyphFeatures, tab == Tab.Features);
	}

	private static void MarkTab(Border tab, Label label, Image icon, string glyph, bool on)
	{
		var gold = Color.FromArgb(InstitutionConfig.BrandGold);
		label.TextColor = on ? gold : Colors.White;
		label.FontFamily = on ? "HindSiliguriBold" : "HindSiliguriSemiBold";
		tab.BackgroundColor = Colors.Transparent;
		icon.Aspect = Aspect.AspectFit;
		icon.WidthRequest = 22;
		icon.HeightRequest = 22;
		icon.Source = new FontImageSource
		{
			FontFamily = "FASolid",
			Glyph = glyph,
			Size = 22,
			Color = on ? gold : Colors.White
		};
	}

	private static Tab TabFor(string? url)
	{
		if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var u))
			return Tab.Login;
		if (u.Host.Equals(HybridHost, StringComparison.OrdinalIgnoreCase))
		{
			var path = u.AbsolutePath.TrimEnd('/');
			if (path.Equals("/login", StringComparison.OrdinalIgnoreCase) || path.Length == 0)
				return Tab.Login;
		}
		return Tab.Login;
	}

	static Border GoldBadge(string number)
	{
		var badge = new Border
		{
			WidthRequest = 28,
			HeightRequest = 28,
			BackgroundColor = Color.FromArgb(InstitutionConfig.BrandGold),
			StrokeThickness = 0,
			Padding = 0,
			HorizontalOptions = LayoutOptions.Start,
			VerticalOptions = LayoutOptions.Start
		};
		badge.StrokeShape = new RoundRectangle { CornerRadius = 14 };
		badge.Content = new Label
		{
			Text = number,
			FontFamily = "HindSiliguriBold",
			FontSize = 13,
			TextColor = Color.FromArgb(InstitutionConfig.BrandDark),
			HorizontalTextAlignment = TextAlignment.Center,
			VerticalTextAlignment = TextAlignment.Center
		};
		return badge;
	}

	static Border SoftCard()
	{
		var card = new Border
		{
			BackgroundColor = Color.FromArgb("#F7FAFE"),
			Stroke = Color.FromArgb("#C5D4EC"),
			StrokeThickness = 1,
			Padding = new Thickness(12, 14, 12, 12)
		};
		card.StrokeShape = new RoundRectangle { CornerRadius = 16 };
		card.Shadow = new Shadow { Brush = Color.FromArgb("#33000000"), Offset = new Point(0, 2), Radius = 8, Opacity = 0.3f };
		return card;
	}


	void ApplyInstitutionCopy()
	{
		Title = InstitutionConfig.AppName;
		HeaderNameBn.Text = InstitutionConfig.AppName;
		HeaderNameEn.Text = InstitutionConfig.AppNameEn;
		TrustPillLabel.Text = InstitutionConfig.TrustLine;
		PledgeLabel.Text = InstitutionConfig.Pledge;
		HomeFactsTitle.Text = "প্রয়োজনীয় তথ্য";

		var highlight = Color.FromArgb(InstitutionConfig.BrandDark);
		var about = new FormattedString();
		about.Spans.Add(new Span { Text = InstitutionConfig.AboutLead });
		if (!string.IsNullOrWhiteSpace(InstitutionConfig.EstablishedYear))
		{
			about.Spans.Add(new Span { Text = InstitutionConfig.EstablishedYear, TextColor = highlight, FontFamily = "HindSiliguriBold" });
			about.Spans.Add(new Span { Text = InstitutionConfig.AboutMid });
		}
		about.Spans.Add(new Span { Text = InstitutionConfig.AboutTail });
		AboutBody.FormattedText = about;
		Dispatcher.Dispatch(() => { FitHeaderNames(); FitPublicPageAlign(); });
	}

	private void OnEmailTapped(string email) => OpenExternal(new Uri("mailto:" + email));

	static Grid InfoTextRow(string glyph, string text, Color brand, Action? tap, double iconSize, double fontSize, Thickness pad, bool underline = false, string? fontFamily = null)
	{
		var grid = new Grid
		{
			ColumnDefinitions = new ColumnDefinitionCollection
			{
				new(GridLength.Auto),
				new(GridLength.Star)
			},
			ColumnSpacing = 10,
			Padding = pad
		};
		grid.Add(new Image
		{
			WidthRequest = iconSize + 2,
			HeightRequest = iconSize + 2,
			VerticalOptions = LayoutOptions.Start,
			Margin = new Thickness(0, 2, 0, 0),
			Source = new FontImageSource { FontFamily = "FASolid", Glyph = glyph, Size = iconSize, Color = brand }
		}, 0);
		var label = new Label
		{
			Text = text,
			FontFamily = fontFamily ?? (tap is null ? "HindSiliguri" : "HindSiliguriSemiBold"),
			FontSize = fontSize,
			TextColor = brand,
			VerticalOptions = LayoutOptions.Center,
			HorizontalOptions = LayoutOptions.Fill,
			LineBreakMode = LineBreakMode.WordWrap,
			TextDecorations = underline ? TextDecorations.Underline : TextDecorations.None
		};
		if (tap is not null)
			label.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(tap) });
		grid.Add(label, 1);
		return grid;
	}

	void BuildHomeRows()
	{
		HomeBranchesHost.Children.Clear();
		var brand = Color.FromArgb(InstitutionConfig.BrandDark);
		var rows = new List<(string glyph, string text)>
		{
			("\uf3c5", "ঠিকানা : " + InstitutionConfig.Address),
			("\uf007", "প্রতিষ্ঠান প্রধান : " + InstitutionConfig.HeadName),
		};
		if (!string.IsNullOrWhiteSpace(InstitutionConfig.Established))
			rows.Add(("\uf133", "প্রতিষ্ঠাকাল : " + InstitutionConfig.Established));
		foreach (var (glyph, text) in rows)
			HomeBranchesHost.Children.Add(InfoTextRow(glyph, text, brand, tap: null, iconSize: 16, fontSize: 13.5, pad: new Thickness(4, 2), fontFamily: "HindSiliguriSemiBold"));
	}


	void BuildContactCards()
	{
		ContactHost.Children.Clear();
		var brand = Color.FromArgb(InstitutionConfig.BrandDark);
		var card = SoftCard();
		var body = new VerticalStackLayout { Spacing = 8 };
		var head = new Grid
		{
			ColumnDefinitions = new ColumnDefinitionCollection { new(64), new(GridLength.Star) },
			ColumnSpacing = 10
		};
		head.Add(new Image
		{
			Source = "logo.png",
			WidthRequest = 58,
			HeightRequest = 58,
			Aspect = Aspect.AspectFit,
			HorizontalOptions = LayoutOptions.Center,
			VerticalOptions = LayoutOptions.Center
		}, 0);
		var titles = new VerticalStackLayout { Spacing = 2, VerticalOptions = LayoutOptions.Center };
		titles.Children.Add(new Label
		{
			Text = InstitutionConfig.AppName,
			FontFamily = "HindSiliguriBold",
			FontSize = 16,
			TextColor = brand,
			LineBreakMode = LineBreakMode.WordWrap
		});
		titles.Children.Add(new Label
		{
			Text = InstitutionConfig.AppNameEn,
			FontFamily = "HindSiliguriSemiBold",
			FontSize = 12,
			TextColor = Color.FromArgb("#0A2744"),
			LineBreakMode = LineBreakMode.WordWrap
		});
		head.Add(titles, 1);
		body.Children.Add(head);

		void AddLine(string glyph, string text, Action? tap)
		{
			body.Children.Add(InfoTextRow(glyph, text, brand, tap, iconSize: 13, fontSize: 13, pad: new Thickness(0), underline: tap is not null));
		}

		AddLine("\uf007", "প্রতিষ্ঠান প্রধান : " + InstitutionConfig.HeadName, null);
		AddLine("\uf3c5", "ঠিকানা : " + InstitutionConfig.Address, null);
		AddLine("\uf095", "মোবাইল : " + InstitutionConfig.Phone, () => OnCallBranch(InstitutionConfig.Phone));
		AddLine("\uf095", "মোবাইল : " + InstitutionConfig.Phone2, () => OnCallBranch(InstitutionConfig.Phone2));
		AddLine("\uf0e0", "ইমেইল : " + InstitutionConfig.Email, () => OnEmailTapped(InstitutionConfig.Email));

		card.Content = body;
		ContactHost.Children.Add(card);
	}


	void BuildFeatureCards()
	{
		FeaturesHost.Children.Clear();
		(string glyph, string title, string body)[] items =
		[
			("\uf0e4", "ড্যাশবোর্ড", "উপস্থিতি, ফলাফল, আজকের রুটিন ও সাম্প্রতিক নোটিশ এক নজরে দেখা যায়।"),
			("\uf073", "উপস্থিতি", "দৈনিক হাজিরা, উপস্থিত-অনুপস্থিত এবং মাসিক ইতিহাস দেখা যায়।"),
			("\uf51e", "হিসাব বিভাগ", "ফি, বকেয়া, পরিশোধ, রসিদ এবং অনলাইন পেমেন্ট করা যায়।"),
			("\uf15c", "একক পরীক্ষা", "প্রতিটি পরীক্ষার নম্বর ও ফলাফল আলাদাভাবে দেখা যায়।"),
			("\uf201", "ক্রমিক পরীক্ষা", "সম্মিলিত ফলাফল, গ্রেড ও জিপিএ দেখা যায়।"),
			("\uf15b", "আমার রিপোর্ট", "নির্দিষ্ট সময়ের শিক্ষার্থীর রিপোর্ট দেখা যায়।"),
			("\uf02d", "পরীক্ষার রুটিন", "আসন্ন পরীক্ষার রুটিন দেখা যায়।"),
			("\uf017", "ক্লাস রুটিন", "দৈনিক ও সাপ্তাহিক ক্লাস রুটিন দেখা যায়।"),
			("\uf0f3", "নোটিশ ও হোমওয়ার্ক", "মাদ্রাসার নোটিশ এবং হোমওয়ার্ক আলাদা ট্যাবে দেখা যায়।"),
			("\uf0a2", "নোটিফিকেশন", "হাজিরা, পেমেন্ট, নোটিশ, রেজাল্ট ও অন্যান্য বার্তা এখানে আসে।"),
			("\uf130", "ভয়েস ঘোষণা", "মাদ্রাসা থেকে আসা ভয়েস কল বা ঘোষণা শোনা যায়।"),
			("\uf0e0", "এসএমএস ইনবক্স", "মাদ্রাসায় পাঠানো এসএমএসের কপি দেখা যায়।"),
			("\uf007", "বিস্তারিত তথ্য", "শিক্ষার্থীর প্রোফাইল ও ব্যক্তিগত তথ্য দেখা যায়।"),
			("\uf4ad", "অভিযোগ ও পরামর্শ", "মাদ্রাসা প্রশাসনকে অভিযোগ বা পরামর্শ পাঠানো যায়।"),
			("\uf023", "পাসওয়ার্ড পরিবর্তন", "পোর্টালের পাসওয়ার্ড বদলানো যায়।"),
		];
		foreach (var (glyph, title, body) in items)
		{
			var card = SoftCard();
			var row = new Grid
			{
				ColumnDefinitions = new ColumnDefinitionCollection { new(52), new(GridLength.Star) },
				ColumnSpacing = 10
			};
			var iconWrap = new Border
			{
				BackgroundColor = Color.FromArgb("#F0F5FC"),
				Stroke = Color.FromArgb("#1E88E5"),
				StrokeThickness = 1,
				WidthRequest = 44,
				HeightRequest = 44,
				HorizontalOptions = LayoutOptions.Center,
				VerticalOptions = LayoutOptions.Start
			};
			iconWrap.StrokeShape = new RoundRectangle { CornerRadius = 22 };
			iconWrap.Content = new Image
			{
				WidthRequest = 20,
				HeightRequest = 20,
				HorizontalOptions = LayoutOptions.Center,
				VerticalOptions = LayoutOptions.Center,
				Source = new FontImageSource { FontFamily = "FASolid", Glyph = glyph, Size = 20, Color = Color.FromArgb("#0B3D91") }
			};
			var col = new VerticalStackLayout { Spacing = 2 };
			col.Children.Add(new Label { Text = title, FontFamily = "HindSiliguriBold", FontSize = 15, TextColor = Color.FromArgb("#0B3D91") });
			col.Children.Add(new Label { Text = body, FontFamily = "HindSiliguri", FontSize = 13, TextColor = Color.FromArgb("#0A2744"), LineBreakMode = LineBreakMode.WordWrap });
			row.Add(iconWrap, 0);
			row.Add(col, 1);
			card.Content = row;
			FeaturesHost.Children.Add(card);
		}
	}
}
