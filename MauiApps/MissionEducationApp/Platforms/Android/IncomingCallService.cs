using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Media;
using Android.OS;

namespace MissionEducationApp;

/// <summary>
/// Keeps a looping ringtone and a CallStyle notification alive while the incoming voice call is ringing,
/// including when the app process was not already running.
/// </summary>
[Service(Exported = false, ForegroundServiceType = ForegroundService.TypeShortService)]
public sealed class IncomingCallService : Service
{
	public const string ActionStart = "com.sikkhaloy.push.INCOMING_START";
	public const string ActionStop = "com.sikkhaloy.push.INCOMING_STOP";
	const int RingTimeoutMs = 45_000;

	Ringtone? _ringtone;
	Handler? _handler;
	Java.Lang.Runnable? _timeout;
	bool _foreground;

	public override IBinder? OnBind(Intent? intent) => null;

	public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
	{
		if (intent?.Action == ActionStop)
		{
			StopRinging();
			return StartCommandResult.NotSticky;
		}

		if (AppPush.InForeground(this))
		{
			// Main activity is visible: the in-app path owns the ring.
			StopRinging();
			return StartCommandResult.NotSticky;
		}

		var request = AppPush.FromIntent(intent);
		try
		{
			var notification = AppPush.BuildCallNotification(this, request);
			if (Build.VERSION.SdkInt >= BuildVersionCodes.UpsideDownCake)
				StartForeground(AppPush.IncomingCallNotifyId, notification, ForegroundService.TypeShortService);
			else
				StartForeground(AppPush.IncomingCallNotifyId, notification);
			_foreground = true;
		}
		catch (Exception ex)
		{
			Android.Util.Log.Warn("SCHOOLPUSH", "StartForeground: " + ex.Message);
		}

		StartRingtone();
		PullBridge.MuteWebRingtone();
		ScheduleTimeout();

		try
		{
			var screen = new Intent(this, typeof(IncomingCallActivity));
			screen.SetFlags(ActivityFlags.NewTask | ActivityFlags.ClearTop | ActivityFlags.SingleTop);
			AppPush.PutCallExtras(screen, request);
			StartActivity(screen);
		}
		catch (Exception ex)
		{
			Android.Util.Log.Warn("SCHOOLPUSH", "Incoming activity: " + ex.Message);
		}

		return StartCommandResult.Sticky;
	}

	void StartRingtone()
	{
		StopPlayer();
		try
		{
			// Phone's own default ringtone only, looping until accept/decline.
			// The notification channel is silent so this does not double up.
			var uri = RingtoneManager.GetDefaultUri(RingtoneType.Ringtone);
			_ringtone = RingtoneManager.GetRingtone(this, uri);
			if (_ringtone is null)
				return;
			if (Build.VERSION.SdkInt >= BuildVersionCodes.P)
				_ringtone.Looping = true;
			var attrs = new AudioAttributes.Builder()
				.SetUsage(AudioUsageKind.NotificationRingtone)
				.SetContentType(AudioContentType.Sonification)
				.Build();
			_ringtone.AudioAttributes = attrs;
			_ringtone.Play();
		}
		catch (Exception ex)
		{
			Android.Util.Log.Warn("SCHOOLPUSH", "Ringtone: " + ex.Message);
		}
	}

	void ScheduleTimeout()
	{
		_handler ??= new Handler(Looper.MainLooper!);
		if (_timeout is not null)
			_handler.RemoveCallbacks(_timeout);
		_timeout = new Java.Lang.Runnable(() =>
		{
			try { AndroidX.Core.App.NotificationManagerCompat.From(this).Cancel(AppPush.IncomingCallNotifyId); } catch { }
			StopRinging();
		});
		_handler.PostDelayed(_timeout, RingTimeoutMs);
	}

	void StopPlayer()
	{
		try
		{
			if (_ringtone is { IsPlaying: true })
				_ringtone.Stop();
		}
		catch { }
		try { _ringtone?.Dispose(); } catch { }
		_ringtone = null;
	}

	void StopRinging()
	{
		if (_timeout is not null)
		{
			try { _handler?.RemoveCallbacks(_timeout); } catch { }
			_timeout = null;
		}
		StopPlayer();
		try
		{
			if (_foreground)
			{
				if (Build.VERSION.SdkInt >= BuildVersionCodes.N)
					StopForeground(StopForegroundFlags.Remove);
				else
#pragma warning disable CS0618
					StopForeground(true);
#pragma warning restore CS0618
			}
		}
		catch { }
		_foreground = false;
		try { StopSelf(); } catch { }
	}

	public override void OnDestroy()
	{
		StopPlayer();
		base.OnDestroy();
	}
}
