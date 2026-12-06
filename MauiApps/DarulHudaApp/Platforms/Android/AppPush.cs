using Android.App;
using Android.Content;
using Android.OS;
using Android.Media;
using Android.Provider;
using AndroidX.Core.App;
using Firebase;
using Firebase.Messaging;
using Android.Webkit;
using AndroidNet = Android.Net;

namespace DarulHudaApp;

public sealed record IncomingCallRequest(
	string Title,
	string? Body,
	string? Url,
	string? AudioUrl,
	string? RingtoneUrl,
	string? LogId,
	string? SchoolName,
	string? PhotoUrl = null,
	string? LogoUrl = null,
	string? HeardUrl = null,
	string? Speech = null);

/// <summary>
/// Reusable Firebase + incoming-call helper for a branded school WebView app.
/// Other schools can copy this file as-is and only change <see cref="InstitutionConfig"/>.
/// </summary>
public static class AppPush
{
	public const string UrlExtra = "openUrl";
	public const string CallNotifyIdKey = "callNotifyId";
	public const int IncomingCallNotifyId = 71001;
	public const string TextChannelId = "darul_huda_push";
	public const string CallChannelId = "school_incoming_call_v2";
	const string PrefsName = "hybrid_sikkhaloy";
	const string SettledLogsKey = "settled_call_logs";
	const string AskedBatteryKey = "asked_battery";
	const string AskedFullScreenKey = "asked_fullscreen";
	const int PermissionRequest = 4101;

	public static string? Token { get; private set; }
	public static string? PendingUrl { get; set; }
	public static volatile bool UiResumed;

	static Context? _app;
	static string? _activeLog;
	static string? _silencedLog;
	static long _silencedAt;
	static IncomingCallRequest? _lastRequest;
	static bool _nativePathActive;
	static Ringtone? _fgRingtone;

	/// <summary>Raised when the call was settled somewhere else, so a lock-screen screen can close.</summary>
	public static event Action? CallDismissed;

	public static void RememberContext(Context context) => _app ??= context.ApplicationContext;

	/// <summary>True when the main activity is resumed, the screen is on, and the keyguard is not showing.</summary>
	public static bool InForeground(Context context)
	{
		if (!UiResumed)
			return false;
		try
		{
			if (context.GetSystemService(Context.KeyguardService) is KeyguardManager guard && guard.IsKeyguardLocked)
				return false;
			if (context.GetSystemService(Context.PowerService) is PowerManager power && !power.IsInteractive)
				return false;
		}
		catch { }
		return true;
	}

	public static bool IsSilenced(string? logId)
	{
		if (_silencedAt == 0 || DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - _silencedAt > 120_000)
			return false;
		if (string.IsNullOrEmpty(logId))
			return true;
		return string.Equals(logId, _silencedLog, StringComparison.Ordinal);
	}

	static void Silence(string? logId)
	{
		_silencedLog = logId ?? _activeLog;
		_silencedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
	}

	/// <summary>
	/// The user accepted or declined this call (lock-screen or in-app). Persist the log id
	/// and tell the portal, with WebView cookies, so opening the app later does not show the call again.
	/// A missed / ignored call is not marked and stays unread.
	/// </summary>
	public static void MarkCallRead(Context? context, IncomingCallRequest? request)
	{
		if (context is not null)
			RememberContext(context);
		var ctx = context ?? _app;
		var logId = request?.LogId ?? _activeLog;
		Silence(logId);
		if (ctx is not null)
			PersistSettled(ctx, logId);
		if (request is not null)
			ReportHeard(request);
		PullBridge.SuppressSettledCalls();
	}

	public static bool IsCallRead(Context? context, string? logId)
	{
		if (!string.IsNullOrEmpty(logId) && IsSilenced(logId))
			return true;
		if (string.IsNullOrEmpty(logId))
			return false;
		var ctx = context ?? _app;
		if (ctx is null)
			return false;
		return SettledLogIds(ctx).Contains(logId);
	}

	public static string[] SettledLogIds(Context? context = null)
	{
		var ctx = context ?? _app;
		if (ctx is null)
			return [];
		try
		{
			var prefs = ctx.ApplicationContext!.GetSharedPreferences(PrefsName, FileCreationMode.Private);
			var raw = prefs?.GetString(SettledLogsKey, "") ?? "";
			if (string.IsNullOrWhiteSpace(raw))
				return [];
			var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
			const long keepMs = 14L * 24 * 60 * 60 * 1000;
			return raw.Split(';', StringSplitOptions.RemoveEmptyEntries)
				.Select(part => part.Split('|'))
				.Where(p => p.Length >= 1 && !string.IsNullOrWhiteSpace(p[0]))
				.Where(p => p.Length < 2 || !long.TryParse(p[1], out var at) || now - at <= keepMs)
				.Select(p => p[0])
				.Distinct(StringComparer.Ordinal)
				.ToArray();
		}
		catch
		{
			return [];
		}
	}

	static void PersistSettled(Context context, string? logId)
	{
		if (string.IsNullOrWhiteSpace(logId))
			return;
		try
		{
			var prefs = context.ApplicationContext!.GetSharedPreferences(PrefsName, FileCreationMode.Private);
			if (prefs is null)
				return;
			var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
			const long keepMs = 14L * 24 * 60 * 60 * 1000;
			var items = SettledLogIds(context)
				.Where(id => !string.Equals(id, logId, StringComparison.Ordinal))
				.Take(39)
				.ToList();
			items.Insert(0, logId);
			// SettledLogIds already dropped stale ids; rewrite with a fresh timestamp for this one.
			var raw = string.Join(';', items.Select((id, i) => id + "|" + (i == 0 ? now : now)));
			prefs.Edit()!.PutString(SettledLogsKey, raw)!.Apply();
		}
		catch (Exception ex)
		{
			Android.Util.Log.Warn("SCHOOLPUSH", "Persist settled: " + ex.Message);
		}
	}

	public static void ReportHeard(IncomingCallRequest request)
	{
		var url = (request.HeardUrl ?? "").Trim();
		if (!InstitutionConfig.IsTrustedUrl(url))
			return;
		_ = Task.Run(async () =>
		{
			try
			{
				using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
				using var post = new HttpRequestMessage(HttpMethod.Post, url);
				AttachWebCookies(post, url);
				using var response = await http.SendAsync(post);
				if (!response.IsSuccessStatusCode)
				{
					using var get = new HttpRequestMessage(HttpMethod.Get, url);
					AttachWebCookies(get, url);
					await http.SendAsync(get);
				}
			}
			catch (Exception ex)
			{
				Android.Util.Log.Warn("SCHOOLPUSH", "Heard: " + ex.Message);
			}
		});
	}

	/// <summary>When the WebView is up, retry heardUrl with cookies in case the lock-screen post ran without a session.</summary>
	public static void RetryHeardWithCookies()
	{
		if (_lastRequest is null || !IsCallRead(_app, _lastRequest.LogId))
			return;
		ReportHeard(_lastRequest);
	}

	static void AttachWebCookies(HttpRequestMessage request, string url)
	{
		try
		{
			var cookies = CookieManager.Instance?.GetCookie(url);
			if (!string.IsNullOrWhiteSpace(cookies))
				request.Headers.TryAddWithoutValidation("Cookie", cookies);
		}
		catch { }
	}

	static void PlayPhoneRingtone(Context context)
	{
		StopPhoneRingtone();
		try
		{
			var uri = RingtoneManager.GetDefaultUri(RingtoneType.Ringtone);
			_fgRingtone = RingtoneManager.GetRingtone(context.ApplicationContext, uri);
			if (_fgRingtone is null)
				return;
			if (Build.VERSION.SdkInt >= BuildVersionCodes.P)
				_fgRingtone.Looping = true;
			var attrs = new AudioAttributes.Builder()
				.SetUsage(AudioUsageKind.NotificationRingtone)
				.SetContentType(AudioContentType.Sonification)
				.Build();
			_fgRingtone.AudioAttributes = attrs;
			_fgRingtone.Play();
		}
		catch (Exception ex)
		{
			Android.Util.Log.Warn("SCHOOLPUSH", "Foreground ringtone: " + ex.Message);
		}
	}

	static void StopPhoneRingtone()
	{
		try
		{
			if (_fgRingtone is { IsPlaying: true })
				_fgRingtone.Stop();
		}
		catch { }
		try { _fgRingtone?.Dispose(); } catch { }
		_fgRingtone = null;
	}

	static void RingInApp(Context context, IncomingCallRequest request)
	{
		// In-app call screen is the WebView portal. Do not post a lock-screen
		// CallStyle notification or start IncomingCallService.
		if (string.IsNullOrWhiteSpace(request.RingtoneUrl))
		{
			// No school ringtone configured: play the phone default only.
			PullBridge.MuteWebRingtone();
			PlayPhoneRingtone(context);
		}
		else
		{
			StopPhoneRingtone();
			PullBridge.AllowWebRingtone();
		}
	}

	/// <summary>
	/// If the lock-screen path was ringing and the user just opened the app, stop that path
	/// and continue with a single in-app ring.
	/// </summary>
	public static void HandoffToForeground(Context context)
	{
		RememberContext(context);
		if (!InForeground(context) || !_nativePathActive)
			return;
		StopNativePath(context, closeScreen: true);
		if (_lastRequest is not null && !IsCallRead(context, _lastRequest.LogId))
			RingInApp(context, _lastRequest);
	}

	public static void Start(Activity activity)
	{
		RememberContext(activity);
		try
		{
			if (FirebaseApp.Instance is null)
				FirebaseApp.InitializeApp(activity);
		}
		catch
		{
			try { FirebaseApp.InitializeApp(activity); }
			catch (Exception ex) { Android.Util.Log.Warn("SCHOOLPUSH", "Firebase init: " + ex.Message); }
		}

		try { EnsureChannels(activity); }
		catch (Exception ex) { Android.Util.Log.Warn("SCHOOLPUSH", "Notification channel: " + ex.Message); }

		activity.Window?.DecorView?.Post(() =>
		{
			try { RequestNotificationPermission(activity); }
			catch (Exception ex) { Android.Util.Log.Warn("SCHOOLPUSH", "Notification permission: " + ex.Message); }
		});

		try { FirebaseMessaging.Instance.GetToken().AddOnCompleteListener(new TokenListener()); }
		catch (Exception ex) { Android.Util.Log.Warn("SCHOOLPUSH", "FCM token: " + ex.Message); }

		activity.Window?.DecorView?.PostDelayed(() =>
		{
			try { RequestFullScreenAndBattery(activity); }
			catch (Exception ex) { Android.Util.Log.Warn("SCHOOLPUSH", "Call permissions: " + ex.Message); }
		}, 1200);
	}

	public static void SetToken(string? token)
	{
		if (string.IsNullOrWhiteSpace(token))
			return;
		Token = token.Trim();
		PullBridge.AnnounceToken();
	}

	public static void OpenFrom(Intent? intent)
	{
		if (intent is null)
			return;
		var url = intent.GetStringExtra(UrlExtra);
		if (!InstitutionConfig.IsTrustedUrl(url))
			return;
		if (!PullBridge.TryOpen(url))
			PendingUrl = url;
	}

	public static void Show(Context context, string? title, string? body, string? url)
	{
		if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(body))
			return;
		EnsureChannels(context);
		var pending = ActivityPending(context, url, IncomingCallNotifyId + 1);
		var icon = AppIcon(context);
		int unread = BumpBadge(context);
		var extras = new Bundle();
		extras.PutInt("app_badge_count", unread);
		var notification = new NotificationCompat.Builder(context, TextChannelId)
			.SetSmallIcon(icon)
			.SetContentTitle(string.IsNullOrWhiteSpace(title) ? InstitutionConfig.AppName : title)
			.SetContentText(body ?? "")
			.SetStyle(new NotificationCompat.BigTextStyle().BigText(body ?? ""))
			.SetAutoCancel(true)
			.SetContentIntent(pending)
			.SetPriority((int)NotificationPriority.High)
			.SetDefaults((int)NotificationDefaults.All)
			.SetCategory(NotificationCompat.CategoryMessage!)
			.SetVisibility(NotificationCompat.VisibilityPublic)
			.SetNumber(unread)
			.AddExtras(extras)
			.Build();
		NotificationManagerCompat.From(context).Notify(Random.Shared.Next(1, int.MaxValue), notification!);
	}

	public static void ShowIncomingCall(Context context, IncomingCallRequest request)
	{
		RememberContext(context);
		var logId = request.LogId ?? "";
		if (IsCallRead(context, logId) || IsSilenced(logId))
			return;
		if (!string.IsNullOrEmpty(logId) && logId == _activeLog)
			return;
		_activeLog = logId;
		_lastRequest = request;
		EnsureChannels(context);

		// App is on screen and unlocked: only the in-app call UI and one ringtone.
		// Do not also post the lock-screen CallStyle notification or start IncomingCallService.
		if (InForeground(context))
		{
			RingInApp(context, request);
			return;
		}

		StopPhoneRingtone();
		PullBridge.MuteWebRingtone();
		_nativePathActive = true;
		var intent = new Intent(context, typeof(IncomingCallService));
		intent.SetAction(IncomingCallService.ActionStart);
		PutCallExtras(intent, request);
		try
		{
			if (Build.VERSION.SdkInt >= BuildVersionCodes.O)
				context.StartForegroundService(intent);
			else
				context.StartService(intent);
		}
		catch (Exception ex)
		{
			Android.Util.Log.Warn("SCHOOLPUSH", "Incoming call service: " + ex.Message);
			// Still show a heads-up notification if the service could not start.
			NotificationManagerCompat.From(context).Notify(IncomingCallNotifyId, BuildCallNotification(context, request));
		}
	}

	public static void StopRingtone(Context context) => StopCall(context, closeScreen: false, stopWeb: true);

	public static void DismissIncomingCall(Context context) => StopCall(context, closeScreen: true, stopWeb: true);

	/// <summary>Answer or the red button inside the open app. Leaves the portal's own audio alone.</summary>
	public static void DismissFromPage()
	{
		if (_app is null)
			return;
		// In-app Accept / Decline already updated the portal; persist so a later launch does not show it again.
		PersistSettled(_app, _activeLog ?? _lastRequest?.LogId);
		StopCall(_app, closeScreen: true, stopWeb: false);
	}

	static void StopNativePath(Context context, bool closeScreen)
	{
		_nativePathActive = false;
		StopPhoneRingtone();
		try
		{
			var intent = new Intent(context, typeof(IncomingCallService));
			intent.SetAction(IncomingCallService.ActionStop);
			context.StartService(intent);
		}
		catch { }
		try { NotificationManagerCompat.From(context).Cancel(IncomingCallNotifyId); } catch { }
		if (closeScreen)
		{
			try { CallDismissed?.Invoke(); } catch { }
		}
	}

	static void StopCall(Context context, bool closeScreen, bool stopWeb)
	{
		Silence(_activeLog);
		_activeLog = null;
		StopNativePath(context, closeScreen);
		if (stopWeb)
			PullBridge.StopWebRing();
	}

	public static Notification BuildCallNotification(Context context, IncomingCallRequest request)
	{
		EnsureChannels(context);
		var answerUrl = AnswerUrl(request.Url);
		var content = ActivityPending(context, answerUrl, IncomingCallNotifyId);
		var accept = ActionPending(context, CallActionReceiver.ActionAccept, request, IncomingCallNotifyId + 2);
		var decline = ActionPending(context, CallActionReceiver.ActionDecline, request, IncomingCallNotifyId + 3);
		var fullScreen = FullScreenPending(context, request);

		var school = string.IsNullOrWhiteSpace(request.SchoolName) ? InstitutionConfig.AppName : request.SchoolName.Trim();
		var title = string.IsNullOrWhiteSpace(request.Title) ? school : request.Title.Trim();
		var body = string.IsNullOrWhiteSpace(request.Body) ? "ইনকামিং ভয়েস কল" : request.Body.Trim();
		var icon = AppIcon(context);

		var builder = new NotificationCompat.Builder(context, CallChannelId)
			.SetSmallIcon(icon)
			.SetContentTitle(title)
			.SetContentText(body)
			.SetSubText(school)
			.SetCategory(NotificationCompat.CategoryCall!)
			.SetVisibility(NotificationCompat.VisibilityPublic)
			.SetPriority((int)NotificationPriority.Max)
			.SetSilent(false)
			.SetVibrate(new long[] { 0, 400, 200, 400 })
			.SetOngoing(true)
			.SetAutoCancel(false)
			.SetColorized(true)
			.SetColor(Android.Graphics.Color.ParseColor(InstitutionConfig.BrandDark))
			.SetContentIntent(content)
			.SetFullScreenIntent(fullScreen, true)
			.SetForegroundServiceBehavior(NotificationCompat.ForegroundServiceImmediate)
			.AddAction(0, "কাটুন", decline)
			.AddAction(0, "গ্রহণ করুন", accept);

		try
		{
			var person = new AndroidX.Core.App.Person.Builder()
				.SetName(school)
				.SetImportant(true)
				.Build();
			builder.SetStyle(NotificationCompat.CallStyle.ForIncomingCall(person, decline, accept));
		}
		catch (Exception ex)
		{
			Android.Util.Log.Warn("SCHOOLPUSH", "CallStyle: " + ex.Message);
		}

		return builder.Build()!;
	}

	public static string? AnswerUrl(string? url)
	{
		if (string.IsNullOrWhiteSpace(url) || !InstitutionConfig.IsTrustedUrl(url))
			return url;
		try
		{
			var built = AndroidNet.Uri.Parse(url)!.BuildUpon()!;
			built.AppendQueryParameter("answer", "1");
			return built.Build()!.ToString();
		}
		catch
		{
			return url.Contains("answer=", StringComparison.OrdinalIgnoreCase) ? url : url + (url.Contains('?') ? "&" : "?") + "answer=1";
		}
	}

	public static void PutCallExtras(Intent intent, IncomingCallRequest request)
	{
		intent.PutExtra("title", request.Title ?? "");
		intent.PutExtra("body", request.Body ?? "");
		intent.PutExtra(UrlExtra, request.Url ?? "");
		intent.PutExtra("audioUrl", request.AudioUrl ?? "");
		intent.PutExtra("ringtoneUrl", request.RingtoneUrl ?? "");
		intent.PutExtra("logId", request.LogId ?? "");
		intent.PutExtra("schoolName", request.SchoolName ?? "");
		intent.PutExtra("photoUrl", request.PhotoUrl ?? "");
		intent.PutExtra("logoUrl", request.LogoUrl ?? "");
		intent.PutExtra("heardUrl", request.HeardUrl ?? "");
		intent.PutExtra("speech", request.Speech ?? "");
	}

	public static IncomingCallRequest FromIntent(Intent? intent)
	{
		string Read(string key) => intent?.GetStringExtra(key) ?? "";
		return new IncomingCallRequest(
			Read("title"),
			Read("body"),
			Read(UrlExtra),
			Read("audioUrl"),
			Read("ringtoneUrl"),
			Read("logId"),
			Read("schoolName"),
			Read("photoUrl"),
			Read("logoUrl"),
			Read("heardUrl"),
			Read("speech"));
	}

	public static bool CanUseFullScreenIntent(Context context)
	{
		if (Build.VERSION.SdkInt < BuildVersionCodes.UpsideDownCake)
			return true;
		try
		{
			var manager = context.GetSystemService(Context.NotificationService) as NotificationManager;
			return manager?.CanUseFullScreenIntent() ?? false;
		}
		catch
		{
			return false;
		}
	}

	static void RequestNotificationPermission(Activity activity)
	{
		if (Build.VERSION.SdkInt >= BuildVersionCodes.Tiramisu
			&& activity.CheckSelfPermission(Android.Manifest.Permission.PostNotifications) != Android.Content.PM.Permission.Granted)
		{
			activity.RequestPermissions(new[] { Android.Manifest.Permission.PostNotifications }, PermissionRequest);
		}
	}

	static void RequestFullScreenAndBattery(Activity activity)
	{
		var prefs = activity.GetSharedPreferences(PrefsName, FileCreationMode.Private);

		if (Build.VERSION.SdkInt >= BuildVersionCodes.UpsideDownCake
			&& !CanUseFullScreenIntent(activity)
			&& !(prefs?.GetBoolean(AskedFullScreenKey, false) ?? false))
		{
			prefs?.Edit()?.PutBoolean(AskedFullScreenKey, true)?.Apply();
			try
			{
				var intent = new Intent(Settings.ActionManageAppUseFullScreenIntent);
				intent.SetData(AndroidNet.Uri.Parse("package:" + activity.PackageName));
				intent.AddFlags(ActivityFlags.NewTask);
				activity.StartActivity(intent);
			}
			catch (Exception ex)
			{
				Android.Util.Log.Warn("SCHOOLPUSH", "Full-screen settings: " + ex.Message);
			}
		}

		if (prefs?.GetBoolean(AskedBatteryKey, false) ?? false)
			return;
		try
		{
			var power = activity.GetSystemService(Context.PowerService) as PowerManager;
			if (power is not null && power.IsIgnoringBatteryOptimizations(activity.PackageName))
				return;
			prefs?.Edit()?.PutBoolean(AskedBatteryKey, true)?.Apply();
			var intent = new Intent(Settings.ActionRequestIgnoreBatteryOptimizations);
			intent.SetData(AndroidNet.Uri.Parse("package:" + activity.PackageName));
			activity.StartActivity(intent);
		}
		catch (Exception ex)
		{
			Android.Util.Log.Warn("SCHOOLPUSH", "Battery settings: " + ex.Message);
		}
	}

	public static void EnsureChannels(Context context)
	{
		if (Build.VERSION.SdkInt < BuildVersionCodes.O)
			return;
		var manager = context.GetSystemService(Context.NotificationService) as NotificationManager;
		if (manager is null)
			return;
		if (manager.GetNotificationChannel(TextChannelId) is null)
		{
			var text = new NotificationChannel(TextChannelId, InstitutionConfig.AppName + " নোটিফিকেশন", NotificationImportance.High)
			{
				Description = "স্কুলের পুশ নোটিফিকেশন",
				LockscreenVisibility = NotificationVisibility.Public
			};
			text.EnableVibration(true);
			text.EnableLights(true);
			text.SetShowBadge(true);
			manager.CreateNotificationChannel(text);
		}

		// Sound lives only in IncomingCallService (the phone's default ringtone).
		// A new channel id is required: Android will not change an existing channel's sound.
		foreach (var stale in new[] { "school_incoming_call", "school_incoming_call_v1", "hybrid_incoming_call", "incoming_call" })
		{
			try { manager.DeleteNotificationChannel(stale); } catch { }
		}
		if (manager.GetNotificationChannel(CallChannelId) is null)
		{
			var call = new NotificationChannel(CallChannelId, "ইনকামিং ভয়েস কল", NotificationImportance.Max)
			{
				Description = "স্কুলের ভয়েস মেসেজ — অ্যাপ বন্ধ থাকলেও রিং বাজবে",
				LockscreenVisibility = NotificationVisibility.Public
			};
			call.EnableVibration(true);
			call.EnableLights(true);
			call.SetShowBadge(true);
			call.SetBypassDnd(true);
			try { call.SetSound(null, null); } catch { }
			manager.CreateNotificationChannel(call);
		}
	}

	static PendingIntent ActivityPending(Context context, string? url, int requestCode)
	{
		var intent = new Intent(context, typeof(MainActivity));
		intent.SetFlags(ActivityFlags.SingleTop | ActivityFlags.ClearTop | ActivityFlags.NewTask);
		if (InstitutionConfig.IsTrustedUrl(url))
			intent.PutExtra(UrlExtra, url);
		return PendingIntent.GetActivity(context, requestCode, intent, PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable)!;
	}

	static PendingIntent FullScreenPending(Context context, IncomingCallRequest request)
	{
		var intent = new Intent(context, typeof(IncomingCallActivity));
		intent.SetFlags(ActivityFlags.NewTask | ActivityFlags.ClearTop | ActivityFlags.SingleTop | ActivityFlags.NoUserAction);
		PutCallExtras(intent, request);
		return PendingIntent.GetActivity(context, IncomingCallNotifyId + 4, intent, PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable)!;
	}

	static PendingIntent ActionPending(Context context, string action, IncomingCallRequest request, int requestCode)
	{
		var intent = new Intent(context, typeof(CallActionReceiver));
		intent.SetAction(action);
		PutCallExtras(intent, request);
		return PendingIntent.GetBroadcast(context, requestCode, intent, PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable)!;
	}

	static int AppIcon(Context context) => context.ApplicationInfo?.Icon ?? Android.Resource.Drawable.SymDefAppIcon;


	static int BumpBadge(Context context)
	{
		try
		{
			var prefs = context.GetSharedPreferences(PrefsName, FileCreationMode.Private);
			int next = (prefs?.GetInt("unread_badge", 0) ?? 0) + 1;
			prefs?.Edit()?.PutInt("unread_badge", next)?.Apply();
			AppBadge.Apply(context, next);
			return next;
		}
		catch
		{
			return 1;
		}
	}

	public static void ClearBadge(Context context)
	{
		try
		{
			var prefs = context.GetSharedPreferences(PrefsName, FileCreationMode.Private);
			prefs?.Edit()?.PutInt("unread_badge", 0)?.Apply();
			AppBadge.Apply(context, 0);
		}
		catch { }
		try { NotificationManagerCompat.From(context).CancelAll(); } catch { }
	}

	sealed class TokenListener : Java.Lang.Object, Android.Gms.Tasks.IOnCompleteListener
	{
		public void OnComplete(Android.Gms.Tasks.Task task)
		{
			try
			{
				if (task.IsSuccessful)
					SetToken(task.Result?.ToString());
			}
			catch (Exception ex)
			{
				Android.Util.Log.Warn("SCHOOLPUSH", "FCM token result: " + ex.Message);
			}
		}
	}
}
