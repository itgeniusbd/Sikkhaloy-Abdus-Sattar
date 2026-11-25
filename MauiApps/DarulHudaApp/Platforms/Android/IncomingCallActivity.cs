using System.Net.Http;
using Android.Animation;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Media;
using AndroidX.Media3.Common;
using AndroidX.Media3.ExoPlayer;
using Media3Audio = AndroidX.Media3.Common.AudioAttributes;
using Android.OS;
using Android.Speech.Tts;
using Android.Views;
using Android.Views.Animations;
using Android.Widget;
using AView = Android.Views.View;
using AColor = Android.Graphics.Color;
using AButton = Android.Widget.ImageButton;
using APaint = Android.Graphics.Paint;
using ARectF = Android.Graphics.RectF;
using Orientation = Android.Widget.Orientation;
using Tts = Android.Speech.Tts.TextToSpeech;

namespace DarulHudaApp;

/// <summary>
/// Lock-screen incoming voice-call UI. Accept plays the voice here (no unlock, no WebView),
/// like a real phone call. The Hybrid /voice-call page uses the same layout after the fact.
/// </summary>
[Activity(
	Theme = "@style/IncomingCallTheme",
	Exported = false,
	ExcludeFromRecents = true,
	ShowWhenLocked = true,
	TurnScreenOn = true,
	LaunchMode = LaunchMode.SingleInstance,
	ScreenOrientation = ScreenOrientation.Portrait,
	TaskAffinity = "")]
public sealed class IncomingCallActivity : Activity
{
	public const string AutoAnswerExtra = "autoAnswer";

	IncomingCallRequest _request = new("", null, null, null, null, null, null);
	CancellationTokenSource? _photoLoad;
	CancellationTokenSource? _playLoad;
	string? _audioCache;
	Java.Lang.Runnable? _maxHang;
	ImageView? _avatar;
	Bitmap? _avatarBmp;
	bool _speaking;
	bool _speakerOn = true;
	MediaPlayer? _player;
	IExoPlayer? _exo;
	Tts? _tts;
	Handler? _timer;
	Java.Lang.Runnable? _tick;
	int _elapsed;
	TextView? _elapsedView;
	AudioManager? _audio;

	protected override void OnCreate(Bundle? savedInstanceState)
	{
		base.OnCreate(savedInstanceState);
		SetLockScreenFlags();
		_audio = GetSystemService(AudioService) as AudioManager;
		_request = AppPush.FromIntent(Intent);
		AppPush.CallDismissed += OnExternalDismiss;
		if (Intent?.GetBooleanExtra(AutoAnswerExtra, false) == true)
			StartSpeaking();
		else
			ShowIncoming();
	}

	protected override void OnNewIntent(Intent? intent)
	{
		base.OnNewIntent(intent);
		Intent = intent;
		if (_speaking)
			return;
		_request = AppPush.FromIntent(intent);
		if (intent?.GetBooleanExtra(AutoAnswerExtra, false) == true)
			StartSpeaking();
		else
			ShowIncoming();
	}

	void SetLockScreenFlags()
	{
		try
		{
			if (Build.VERSION.SdkInt >= BuildVersionCodes.OMr1)
			{
				SetShowWhenLocked(true);
				SetTurnScreenOn(true);
			}
			Window?.SetBackgroundDrawable(new ColorDrawable(AColor.Transparent));
			// Do not use DismissKeyguard — that prompts the user to unlock.
			Window?.AddFlags(
				WindowManagerFlags.ShowWhenLocked
				| WindowManagerFlags.TurnScreenOn
				| WindowManagerFlags.KeepScreenOn
				| WindowManagerFlags.LayoutInScreen
				| WindowManagerFlags.LayoutNoLimits);
			if (Build.VERSION.SdkInt >= BuildVersionCodes.Lollipop)
			{
				Window?.AddFlags(WindowManagerFlags.DrawsSystemBarBackgrounds);
				Window?.SetStatusBarColor(AColor.Transparent);
				Window?.SetNavigationBarColor(AColor.Transparent);
				if (OperatingSystem.IsAndroidVersionAtLeast(30))
					Window?.InsetsController?.SetSystemBarsAppearance(
						(int)(WindowInsetsControllerAppearance.LightStatusBars | WindowInsetsControllerAppearance.LightNavigationBars),
						(int)(WindowInsetsControllerAppearance.LightStatusBars | WindowInsetsControllerAppearance.LightNavigationBars));
				else if (Window is not null && OperatingSystem.IsAndroidVersionAtLeast(26))
					Window.DecorView.SystemUiFlags |= SystemUiFlags.LightStatusBar | SystemUiFlags.LightNavigationBar;
			}
		}
		catch { }
	}

	void ShowIncoming()
	{
		_speaking = false;
		SetContentView(BuildView(speaking: false));
		_ = LoadAvatarAsync();
	}

	void StartSpeaking()
	{
		AppPush.StopRingtone(this);
		_speaking = true;
		SetContentView(BuildView(speaking: true));
		_ = LoadAvatarAsync();
		StartTimer();
		AppPush.MarkCallRead(this, _request);
		StartPlayback();
	}

	AView BuildView(bool speaking)
	{
		var gold = AColor.ParseColor(InstitutionConfig.BrandDark);
		var school = string.IsNullOrWhiteSpace(_request.SchoolName) ? InstitutionConfig.AppName : _request.SchoolName!;
		var title = string.IsNullOrWhiteSpace(_request.Title) ? school : _request.Title;

		var root = new FrameLayout(this);
		root.SetBackgroundColor(AColor.Transparent);

		var wash = new GradientDrawable(GradientDrawable.Orientation.TopBottom, new int[]
		{
			AColor.Argb(238, 255, 255, 255),
			AColor.Argb(244, 243, 250, 245),
			AColor.Argb(250, 227, 242, 232)
		});
		root.AddView(new AView(this) { Background = wash }, new FrameLayout.LayoutParams(
			ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));

		var content = new LinearLayout(this) { Orientation = Orientation.Vertical };
		content.SetGravity(GravityFlags.CenterHorizontal);
		content.SetPadding(Dp(28), Dp(72), Dp(28), Dp(40));

		var heading = new TextView(this)
		{
			Text = speaking ? "Speaking..." : "ইনকামিং কল",
			TextSize = 14f,
			LetterSpacing = 0.12f,
			Gravity = GravityFlags.Center
		};
		heading.SetTextColor(gold);
		heading.SetTypeface(Typeface.SansSerif, TypefaceStyle.Bold);
		content.AddView(heading, Match());

		var avatarHost = new FrameLayout(this);
		var avatarBox = Dp(200);
		var avatarLp = new LinearLayout.LayoutParams(avatarBox, avatarBox)
		{
			Gravity = GravityFlags.CenterHorizontal,
			TopMargin = Dp(28),
			BottomMargin = Dp(8)
		};
		avatarHost.AddView(new PulseRingsView(this, AColor.ParseColor("#1E7D3A")), MatchFrame());

		var spinPad = Dp(22);
		avatarHost.AddView(new SpinGlowView(this), new FrameLayout.LayoutParams(
			ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent)
		{
			LeftMargin = spinPad, TopMargin = spinPad, RightMargin = spinPad, BottomMargin = spinPad
		});

		_avatar = new ImageView(this) { ImportantForAccessibility = ImportantForAccessibility.No };
		_avatar.SetScaleType(ImageView.ScaleType.CenterCrop);
		_avatar.SetBackgroundColor(AColor.White);
		_avatar.OutlineProvider = new OvalOutline();
		_avatar.ClipToOutline = true;
		if (_avatarBmp is not null)
			_avatar.SetImageBitmap(_avatarBmp);
		else
			ApplyFallbackAvatar(_avatar);
		var photoPad = Dp(36);
		avatarHost.AddView(_avatar, new FrameLayout.LayoutParams(
			ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent)
		{
			LeftMargin = photoPad, TopMargin = photoPad, RightMargin = photoPad, BottomMargin = photoPad,
			Gravity = GravityFlags.Center
		});
		content.AddView(avatarHost, avatarLp);

		var name = new TextView(this)
		{
			Text = title,
			TextSize = 28f,
			Gravity = GravityFlags.Center
		};
		name.SetTypeface(Typeface.SansSerif, TypefaceStyle.Bold);
		name.SetTextColor(AColor.ParseColor(InstitutionConfig.TextDark));
		name.SetPadding(0, Dp(22), 0, Dp(8));
		content.AddView(name, Match());

		var subtitle = new TextView(this)
		{
			Text = "Receive the call and listen carefully.",
			TextSize = 16f,
			Gravity = GravityFlags.Center
		};
		subtitle.SetTextColor(AColor.ParseColor(InstitutionConfig.TextMuted));
		subtitle.SetPadding(Dp(8), 0, Dp(8), Dp(12));
		content.AddView(subtitle, Match());

		var schoolLabel = new TextView(this)
		{
			Text = school,
			TextSize = 16f,
			Gravity = GravityFlags.Center
		};
		schoolLabel.SetTextColor(gold);
		content.AddView(schoolLabel, Match());

		if (speaking)
		{
			var wave = new WaveformView(this);
			content.AddView(wave, new LinearLayout.LayoutParams(Dp(180), Dp(36))
			{
				Gravity = GravityFlags.CenterHorizontal,
				TopMargin = Dp(18)
			});

			_elapsedView = new TextView(this)
			{
				Text = "0:00",
				TextSize = 15f,
				Gravity = GravityFlags.Center
			};
			_elapsedView.SetTextColor(AColor.ParseColor(InstitutionConfig.TextDark));
			_elapsedView.SetPadding(0, Dp(8), 0, 0);
			content.AddView(_elapsedView, Match());
		}
		else
		{
			_elapsedView = null;
		}

		var spacer = new Space(this);
		content.AddView(spacer, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1f));

		var actions = new LinearLayout(this) { Orientation = Orientation.Horizontal };
		actions.SetGravity(GravityFlags.Center);
		if (speaking)
		{
			actions.AddView(ActionButton(false, "শেষ করুন", (_, _) => HangUp()), ActionLp());
			actions.AddView(SpeakerButton(), ActionLp());
		}
		else
		{
			actions.AddView(ActionButton(false, "কাটুন", Decline), ActionLp());
			actions.AddView(ActionButton(true, "গ্রহণ করুন", Accept), ActionLp());
		}
		content.AddView(actions, Match());

		if (speaking)
		{
			var open = new TextView(this)
			{
				Text = "অ্যাপে খুলুন",
				TextSize = 14f,
				Gravity = GravityFlags.Center
			};
			open.SetTextColor(gold);
			open.SetPadding(0, Dp(22), 0, Dp(4));
			open.SetOnClickListener(new Click((_, _) => OpenInApp()));
			content.AddView(open, Match());
		}

		root.AddView(content, new FrameLayout.LayoutParams(
			ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
		return root;
	}

	static LinearLayout.LayoutParams ActionLp() =>
		new(0, ViewGroup.LayoutParams.WrapContent, 1f);

	AView ActionButton(bool accept, string label, EventHandler click)
	{
		var wrap = new LinearLayout(this) { Orientation = Orientation.Vertical };
		wrap.SetGravity(GravityFlags.CenterHorizontal);

		var size = Dp(74);
		var host = new FrameLayout(this);
		var hostLp = new LinearLayout.LayoutParams(Dp(110), Dp(110)) { Gravity = GravityFlags.CenterHorizontal };

		if (accept)
			host.AddView(new PulseRingsView(this, AColor.ParseColor("#4ADE80")), MatchFrame());

		var button = new AButton(this);
		button.Background = CircleFill(accept ? "#22C55E" : "#EF4444");
		button.SetScaleType(ImageView.ScaleType.CenterInside);
		button.SetPadding(Dp(20), Dp(20), Dp(20), Dp(20));
		try
		{
			button.SetImageDrawable(accept
				? GetDrawable(Resource.Drawable.ic_call_accept)
				: GetDrawable(Resource.Drawable.ic_call_decline));
		}
		catch { }
		button.ContentDescription = label;
		button.SetOnClickListener(new Click(click));
		host.AddView(button, new FrameLayout.LayoutParams(size, size) { Gravity = GravityFlags.Center });
		wrap.AddView(host, hostLp);
		if (accept)
			StartAcceptPulse(button);

		var text = new TextView(this) { Text = label, TextSize = 14f, Gravity = GravityFlags.Center };
		text.SetTextColor(AColor.ParseColor(InstitutionConfig.TextDark));
		text.SetTypeface(Typeface.SansSerif, TypefaceStyle.Bold);
		text.SetPadding(0, Dp(2), 0, 0);
		wrap.AddView(text, Match());
		return wrap;
	}

	AView SpeakerButton()
	{
		var wrap = new LinearLayout(this) { Orientation = Orientation.Vertical };
		wrap.SetGravity(GravityFlags.CenterHorizontal);
		var button = new AButton(this);
		button.Background = CircleFill("#5F7367");
		button.SetScaleType(ImageView.ScaleType.CenterInside);
		button.SetPadding(Dp(20), Dp(20), Dp(20), Dp(20));
		button.ContentDescription = "স্পিকার";
		ApplySpeakerIcon(button);
		button.SetOnClickListener(new Click((_, _) =>
		{
			_speakerOn = !_speakerOn;
			ApplySpeakerRoute();
			ApplySpeakerIcon(button);
		}));
		var size = Dp(74);
		var host = new FrameLayout(this);
		host.AddView(button, new FrameLayout.LayoutParams(size, size) { Gravity = GravityFlags.Center });
		wrap.AddView(host, new LinearLayout.LayoutParams(Dp(110), Dp(110)) { Gravity = GravityFlags.CenterHorizontal });
		var text = new TextView(this)
		{
			Text = _speakerOn ? "স্পিকার" : "ইয়ারপিস",
			TextSize = 14f,
			Gravity = GravityFlags.Center
		};
		text.SetTextColor(AColor.ParseColor(InstitutionConfig.TextDark));
		text.SetTypeface(Typeface.SansSerif, TypefaceStyle.Bold);
		wrap.AddView(text, Match());
		button.Tag = text;
		return wrap;
	}

	void ApplySpeakerIcon(AButton button)
	{
		try
		{
			button.SetImageDrawable(GetDrawable(_speakerOn
				? Resource.Drawable.ic_call_speaker
				: Resource.Drawable.ic_call_earpiece));
		}
		catch { }
		if (button.Tag is TextView label)
			label.Text = _speakerOn ? "স্পিকার" : "ইয়ারপিস";
	}

	void StartAcceptPulse(AView button)
	{
		try
		{
			var scaleX = ObjectAnimator.OfFloat(button, "scaleX", 1f, 1.08f, 1f);
			var scaleY = ObjectAnimator.OfFloat(button, "scaleY", 1f, 1.08f, 1f);
			var rotate = ObjectAnimator.OfFloat(button, "rotation", 0f, -10f, 10f, -6f, 6f, 0f);
			var set = new AnimatorSet();
			set.PlayTogether(scaleX, scaleY, rotate);
			set.SetDuration(1200);
			set.SetInterpolator(new AccelerateDecelerateInterpolator());
			set.AddListener(new RepeatListener(set));
			set.Start();
		}
		catch { }
	}

	void Accept(object? sender, EventArgs e) => StartSpeaking();

	void Decline(object? sender, EventArgs e)
	{
		// Decline is treated as read: later opening the app must not show this call again.
		AppPush.MarkCallRead(this, _request);
		AppPush.DismissIncomingCall(this);
		HangUp();
	}

	void HangUp()
	{
		StopPlayback();
		AppPush.DismissIncomingCall(this);
		Finish();
	}

	void OpenInApp()
	{
		var url = _request.Url;
		void Launch()
		{
			try
			{
				var intent = new Intent(this, typeof(MainActivity));
				intent.SetFlags(ActivityFlags.NewTask | ActivityFlags.ClearTop | ActivityFlags.SingleTop);
				if (InstitutionConfig.IsTrustedUrl(url))
					intent.PutExtra(AppPush.UrlExtra, url);
				StartActivity(intent);
			}
			catch { }
		}

		try
		{
			if (Build.VERSION.SdkInt >= BuildVersionCodes.O)
			{
				var guard = GetSystemService(KeyguardService) as KeyguardManager;
				if (guard is { IsKeyguardLocked: true })
				{
					guard.RequestDismissKeyguard(this, new DismissCb(Launch));
					return;
				}
			}
		}
		catch { }
		Launch();
	}

	void StartPlayback()
	{
		StopPlayback(keepTimer: true);
		_playLoad?.Cancel();
		_playLoad = new CancellationTokenSource();
		var ct = _playLoad.Token;
		_ = PlayAsync(ct);
	}

	async Task PlayAsync(CancellationToken ct)
	{
		var url = InstitutionConfig.AbsoluteMediaUrl(_request.AudioUrl);
		if (url is not null)
		{
			try
			{
				var path = await DownloadAudioAsync(url, ct).ConfigureAwait(false);
				if (path is not null && !ct.IsCancellationRequested)
				{
					RunOnUiThread(() =>
					{
						if (!ct.IsCancellationRequested)
							PlayLocal(path);
					});
					return;
				}
			}
			catch (System.OperationCanceledException) { return; }
			catch (Exception ex)
			{
				Android.Util.Log.Warn("SCHOOLPUSH", "Audio download: " + ex.Message);
			}
		}
		if (!ct.IsCancellationRequested)
			RunOnUiThread(StartTts);
	}

	async Task<string?> DownloadAudioAsync(string url, CancellationToken ct)
	{
		using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
		using var response = await http.GetAsync(url, ct).ConfigureAwait(false);
		if (!response.IsSuccessStatusCode)
		{
			Android.Util.Log.Warn("SCHOOLPUSH", "Audio HTTP " + (int)response.StatusCode);
			return null;
		}
		var bytes = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
		if (bytes is null || bytes.Length < 32)
			return null;
		var ext = ".bin";
		var type = response.Content.Headers.ContentType?.MediaType ?? "";
		if (type.Contains("mpeg", StringComparison.OrdinalIgnoreCase) || type.Contains("mp3", StringComparison.OrdinalIgnoreCase))
			ext = ".mp3";
		else if (type.Contains("wav", StringComparison.OrdinalIgnoreCase))
			ext = ".wav";
		else if (type.Contains("mp4", StringComparison.OrdinalIgnoreCase) || type.Contains("aac", StringComparison.OrdinalIgnoreCase) || type.Contains("m4a", StringComparison.OrdinalIgnoreCase))
			ext = ".m4a";
		else
		{
			var pathPart = url.Split('?')[0];
			foreach (var e in new[] { ".mp3", ".wav", ".m4a", ".ogg" })
			{
				if (pathPart.EndsWith(e, StringComparison.OrdinalIgnoreCase))
				{
					ext = e;
					break;
				}
			}
		}
		var path = System.IO.Path.Combine(CacheDir!.AbsolutePath, "voice-call-" + Guid.NewGuid().ToString("N") + ext);
		await System.IO.File.WriteAllBytesAsync(path, bytes, ct).ConfigureAwait(false);
		_audioCache = path;
		return path;
	}

	void PlayLocal(string path)
	{
		if (TryPlayExo(path))
			return;
		PlayWithMediaPlayer(path);
	}

	bool TryPlayExo(string path)
	{
		try
		{
			ReleaseExo();
			var player = new ExoPlayerBuilder(this).Build();
			if (player is null)
				return false;
			_exo = player;
			var usage = _speakerOn
				? AndroidX.Media3.Common.C.UsageMedia
				: AndroidX.Media3.Common.C.UsageVoiceCommunication;
			var attrs = new Media3Audio.Builder()
				.SetUsage(usage)
				.SetContentType(AndroidX.Media3.Common.C.AudioContentTypeSpeech)
				.Build();
			player.SetAudioAttributes(attrs, true);
			player.SetMediaItem(MediaItem.FromUri(Android.Net.Uri.FromFile(new Java.IO.File(path))));
			player.AddListener(new ExoHook(
				() => RunOnUiThread(HangUp),
				() => RunOnUiThread(() =>
				{
					ReleaseExo();
					PlayWithMediaPlayer(path);
				})));
			ApplySpeakerRoute();
			player.Prepare();
			player.Play();
			return true;
		}
		catch (Exception ex)
		{
			Android.Util.Log.Warn("SCHOOLPUSH", "ExoPlayer: " + ex.Message);
			ReleaseExo();
			return false;
		}
	}

	void PlayWithMediaPlayer(string path)
	{
		try
		{
			_player = new MediaPlayer();
			_player.SetAudioAttributes(PlaybackAttrs());
			_player.SetDataSource(path);
			_player.Prepared += (_, _) =>
			{
				try
				{
					ApplySpeakerRoute();
					_player?.Start();
				}
				catch (Exception ex) { Android.Util.Log.Warn("SCHOOLPUSH", "Play: " + ex.Message); }
			};
			_player.Completion += (_, _) => RunOnUiThread(HangUp);
			_player.Error += (_, e) =>
			{
				Android.Util.Log.Warn("SCHOOLPUSH", "MediaPlayer error: " + e.What);
				RunOnUiThread(StartTts);
			};
			_player.PrepareAsync();
		}
		catch (Exception ex)
		{
			Android.Util.Log.Warn("SCHOOLPUSH", "Audio: " + ex.Message);
			StartTts();
		}
	}

	void ReleaseExo()
	{
		try { _exo?.Stop(); } catch { }
		try { _exo?.Release(); } catch { }
		try { _exo?.Dispose(); } catch { }
		_exo = null;
	}

	sealed class ExoHook : Java.Lang.Object, IPlayerListener
	{
		readonly Action _done;
		readonly Action _fail;
		bool _started;
		public ExoHook(Action done, Action fail) { _done = done; _fail = fail; }
		public void OnPlaybackStateChanged(int state)
		{
			if (state == BasePlayer.InterfaceConsts.StateReady)
				_started = true;
			else if (state == BasePlayer.InterfaceConsts.StateEnded)
				_done();
		}
		public void OnPlayerError(PlaybackException? error)
		{
			Android.Util.Log.Warn("SCHOOLPUSH", "ExoPlayer error: " + error.Message);
			if (_started)
				_done();
			else
				_fail();
		}
	}

	string SpeechText()
	{
		foreach (var candidate in new[] { _request.Speech, _request.Body })
		{
			var text = (candidate ?? "").Trim();
			if (text.Length == 0 || IsListenPlaceholder(text))
				continue;
			return text;
		}
		return "";
	}

	static bool IsListenPlaceholder(string text) =>
		text.Contains("ভয়েস বার্তা", StringComparison.Ordinal)
		&& (text.Contains("ট্যাপ করুন", StringComparison.Ordinal) || text.Contains("টেপ করুন", StringComparison.Ordinal));

	void StartTts()
	{
		var body = SpeechText();
		if (body.Length == 0)
		{
			Android.Util.Log.Warn("SCHOOLPUSH", "No speech text; waiting for hang up");
			return;
		}
		try
		{
			_tts = new Tts(this, new TtsReady(status =>
			{
				if (status != OperationResult.Success || _tts is null)
					return;
				try
				{
					var bn = Java.Util.Locale.ForLanguageTag("bn-BD");
					if (_tts.IsLanguageAvailable(bn) < LanguageAvailableResult.Available)
						bn = new Java.Util.Locale("bn");
					_tts.SetLanguage(bn);
					ApplySpeakerRoute();
					var ok = _tts.Speak(body, QueueMode.Flush, new Bundle(), "voice-call");
					if (ok != OperationResult.Success)
						Android.Util.Log.Warn("SCHOOLPUSH", "TTS speak failed");
				}
				catch (Exception ex) { Android.Util.Log.Warn("SCHOOLPUSH", "TTS: " + ex.Message); }
			}));
			_tts.SetOnUtteranceProgressListener(new TtsDone(() => RunOnUiThread(HangUp)));
		}
		catch (Exception ex)
		{
			Android.Util.Log.Warn("SCHOOLPUSH", "TTS init: " + ex.Message);
		}
	}

	Android.Media.AudioAttributes PlaybackAttrs() =>
		new Android.Media.AudioAttributes.Builder()
			.SetUsage(_speakerOn ? AudioUsageKind.Media : AudioUsageKind.VoiceCommunication)
			.SetContentType(AudioContentType.Speech)
			.Build()!;

	void ApplySpeakerRoute()
	{
		try
		{
			if (_audio is null)
				return;
			if (_speakerOn)
			{
				_audio.Mode = Mode.Normal;
				_audio.SpeakerphoneOn = true;
			}
			else
			{
				_audio.Mode = Mode.InCommunication;
				_audio.SpeakerphoneOn = false;
			}
		}
		catch { }
		try { _player?.SetAudioAttributes(PlaybackAttrs()); } catch { }
	}

	void RestoreAudio()
	{
		try
		{
			if (_audio is null) return;
			_audio.SpeakerphoneOn = false;
			_audio.Mode = Mode.Normal;
		}
		catch { }
	}

	void StartTimer()
	{
		_elapsed = 0;
		_timer ??= new Handler(Looper.MainLooper!);
		_tick = new Java.Lang.Runnable(() =>
		{
			_elapsed++;
			if (_elapsedView is not null)
				_elapsedView.Text = $"{_elapsed / 60}:{_elapsed % 60:00}";
			_timer?.PostDelayed(_tick, 1000);
		});
		if (_elapsedView is not null)
			_elapsedView.Text = "0:00";
		_timer.PostDelayed(_tick, 1000);
		_maxHang = new Java.Lang.Runnable(HangUp);
		_timer.PostDelayed(_maxHang, 15 * 60 * 1000);
	}

	void StopTimer()
	{
		if (_tick is not null)
		{
			try { _timer?.RemoveCallbacks(_tick); } catch { }
			_tick = null;
		}
		if (_maxHang is not null)
		{
			try { _timer?.RemoveCallbacks(_maxHang); } catch { }
			_maxHang = null;
		}
	}

	void StopPlayback(bool keepTimer = false)
	{
		if (!keepTimer)
			StopTimer();
		try { _playLoad?.Cancel(); } catch { }
		try
		{
			if (_player is { IsPlaying: true })
				_player.Stop();
		}
		catch { }
		try { _player?.Release(); } catch { }
		_player = null;
		ReleaseExo();
		try { _tts?.Stop(); } catch { }
		try { _tts?.Shutdown(); } catch { }
		_tts = null;
		try
		{
			if (!string.IsNullOrEmpty(_audioCache) && System.IO.File.Exists(_audioCache))
				System.IO.File.Delete(_audioCache);
		}
		catch { }
		_audioCache = null;
	}

	async Task LoadAvatarAsync()
	{
		_photoLoad?.Cancel();
		_photoLoad = new CancellationTokenSource();
		var ct = _photoLoad.Token;
		if (_avatarBmp is not null && _avatar is not null)
		{
			RunOnUiThread(() => _avatar?.SetImageBitmap(_avatarBmp));
			return;
		}
		var urls = new[] { _request.PhotoUrl, _request.LogoUrl }
			.Select(InstitutionConfig.AbsoluteMediaUrl)
			.Where(u => !string.IsNullOrWhiteSpace(u))
			.Select(u => u!)
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.ToList();
		foreach (var url in urls)
		{
			try
			{
				using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
				var bytes = await http.GetByteArrayAsync(url, ct).ConfigureAwait(false);
				if (ct.IsCancellationRequested || bytes is null || bytes.Length < 32)
					continue;
				var bmp = BitmapFactory.DecodeByteArray(bytes, 0, bytes.Length);
				if (bmp is null)
					continue;
				_avatarBmp = bmp;
				RunOnUiThread(() =>
				{
					if (!ct.IsCancellationRequested && _avatar is not null)
						_avatar.SetImageBitmap(bmp);
				});
				return;
			}
			catch (System.OperationCanceledException) { return; }
			catch { }
		}
	}

	void ApplyFallbackAvatar(ImageView image)
	{
		try
		{
			var icon = PackageManager?.GetApplicationIcon(PackageName);
			if (icon is not null)
			{
				image.SetImageDrawable(icon);
				return;
			}
		}
		catch { }
		try { image.SetImageResource(Android.Resource.Drawable.SymDefAppIcon); } catch { }
	}

	public override void OnBackPressed()
	{
		if (_speaking)
			HangUp();
		else
			Decline(this, EventArgs.Empty);
	}

	void OnExternalDismiss()
	{
		RunOnUiThread(() =>
		{
			if (IsFinishing || _speaking)
				return;
			StopPlayback();
			Finish();
		});
	}

	protected override void OnDestroy()
	{
		AppPush.CallDismissed -= OnExternalDismiss;
		_photoLoad?.Cancel();
		StopPlayback();
		RestoreAudio();
		base.OnDestroy();
	}

	int Dp(int value)
	{
		var d = Resources?.DisplayMetrics?.Density ?? 2f;
		return (int)(value * d + 0.5f);
	}

	static LinearLayout.LayoutParams Match() =>
		new(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);

	static FrameLayout.LayoutParams MatchFrame() =>
		new(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent);

	static GradientDrawable CircleFill(string color)
	{
		var d = new GradientDrawable();
		d.SetShape(ShapeType.Oval);
		d.SetColor(AColor.ParseColor(color));
		return d;
	}

	sealed class OvalOutline : ViewOutlineProvider
	{
		public override void GetOutline(AView? view, Outline? outline)
		{
			if (view is null || outline is null) return;
			outline.SetOval(0, 0, view.Width, view.Height);
		}
	}

	sealed class Click : Java.Lang.Object, AView.IOnClickListener
	{
		readonly EventHandler _handler;
		public Click(EventHandler handler) => _handler = handler;
		public void OnClick(AView? v) => _handler(v, EventArgs.Empty);
	}

	sealed class RepeatListener : Java.Lang.Object, Animator.IAnimatorListener
	{
		readonly AnimatorSet _set;
		public RepeatListener(AnimatorSet set) => _set = set;
		public void OnAnimationStart(Animator animation) { }
		public void OnAnimationEnd(Animator animation)
		{
			try { if (!_set.IsStarted) _set.Start(); } catch { }
		}
		public void OnAnimationCancel(Animator animation) { }
		public void OnAnimationRepeat(Animator animation) { }
	}

	sealed class DismissCb : KeyguardManager.KeyguardDismissCallback
	{
		readonly Action _ok;
		public DismissCb(Action ok) => _ok = ok;
		public override void OnDismissSucceeded() => _ok();
	}

	sealed class TtsReady : Java.Lang.Object, Tts.IOnInitListener
	{
		readonly Action<OperationResult> _ready;
		public TtsReady(Action<OperationResult> ready) => _ready = ready;
		public void OnInit(OperationResult status) => _ready(status);
	}

	sealed class TtsDone : UtteranceProgressListener
	{
		readonly Action _done;
		public TtsDone(Action done) => _done = done;
		public override void OnStart(string? utteranceId) { }
		public override void OnError(string? utteranceId) => _done();
		public override void OnDone(string? utteranceId) => _done();
	}

	sealed class PulseRingsView : AView
	{
		readonly APaint _paint = new APaint { AntiAlias = true };
		readonly AColor _color;
		ValueAnimator? _anim;
		float _t;

		public PulseRingsView(Context context, AColor color) : base(context)
		{
			_color = color;
			_paint.SetStyle(APaint.Style.Stroke!);
			_anim = ValueAnimator.OfFloat(0f, 1f);
			_anim!.SetDuration(2400);
			_anim.RepeatCount = ValueAnimator.Infinite;
			_anim.SetInterpolator(new LinearInterpolator());
			_anim.Update += (_, e) =>
			{
				_t = (float)(e.Animation?.AnimatedValue ?? 0f);
				Invalidate();
			};
			_anim.Start();
		}

		protected override void OnDraw(Canvas canvas)
		{
			var cx = Width / 2f;
			var cy = Height / 2f;
			var max = Math.Min(Width, Height) / 2f;
			var start = max * 0.36f;
			_paint.StrokeWidth = Math.Max(2.5f, Width * 0.012f);
			for (var i = 0; i < 3; i++)
			{
				var p = (_t + i / 3f) % 1f;
				var r = start + p * (max - start);
				var a = (int)((1f - p) * 170);
				_paint.Color = AColor.Argb(Math.Max(0, a), _color.R, _color.G, _color.B);
				canvas.DrawCircle(cx, cy, r, _paint);
			}
		}

		protected override void OnDetachedFromWindow()
		{
			try { _anim?.Cancel(); } catch { }
			base.OnDetachedFromWindow();
		}
	}

	sealed class SpinGlowView : AView
	{
		readonly APaint _paint = new APaint { AntiAlias = true };
		ValueAnimator? _anim;
		float _deg;

		public SpinGlowView(Context context) : base(context)
		{
			_paint.SetStyle(APaint.Style.Stroke!);
			_anim = ValueAnimator.OfFloat(0f, 360f);
			_anim!.SetDuration(2800);
			_anim.RepeatCount = ValueAnimator.Infinite;
			_anim.SetInterpolator(new LinearInterpolator());
			_anim.Update += (_, e) =>
			{
				_deg = (float)(e.Animation?.AnimatedValue ?? 0f);
				Invalidate();
			};
			_anim.Start();
		}

		protected override void OnDraw(Canvas canvas)
		{
			if (Width <= 0 || Height <= 0) return;
			var cx = Width / 2f;
			var cy = Height / 2f;
			var stroke = Math.Max(5f, Width * 0.045f);
			_paint.StrokeWidth = stroke;
			var radius = Math.Min(Width, Height) / 2f - stroke / 2f - 1f;
			var colors = new int[]
			{
				AColor.Transparent,
				AColor.ParseColor("#801E7D3A"),
				AColor.ParseColor("#FF4FA968"),
				AColor.ParseColor("#FF1E7D3A"),
				AColor.ParseColor("#FF4FA968"),
				AColor.Transparent
			};
			var shader = new SweepGradient(cx, cy, colors, new[] { 0f, 0.45f, 0.62f, 0.72f, 0.84f, 1f });
			var matrix = new Android.Graphics.Matrix();
			matrix.PreRotate(_deg, cx, cy);
			shader.SetLocalMatrix(matrix);
			_paint.SetShader(shader);
			canvas.DrawCircle(cx, cy, radius, _paint);
			_paint.SetShader(null);
		}

		protected override void OnDetachedFromWindow()
		{
			try { _anim?.Cancel(); } catch { }
			base.OnDetachedFromWindow();
		}
	}

	sealed class WaveformView : AView
	{
		readonly APaint _paint = new APaint { AntiAlias = true };
		ValueAnimator? _anim;
		float _t;

		public WaveformView(Context context) : base(context)
		{
			_paint.Color = AColor.ParseColor("#1E7D3A");
			_anim = ValueAnimator.OfFloat(0f, (float)(Math.PI * 2));
			_anim!.SetDuration(900);
			_anim.RepeatCount = ValueAnimator.Infinite;
			_anim.SetInterpolator(new LinearInterpolator());
			_anim.Update += (_, e) =>
			{
				_t = (float)(e.Animation?.AnimatedValue ?? 0f);
				Invalidate();
			};
			_anim.Start();
		}

		protected override void OnDraw(Canvas canvas)
		{
			if (Width <= 0 || Height <= 0) return;
			const int bars = 7;
			var gap = Width * 0.06f;
			var barW = (Width - gap * (bars - 1)) / bars;
			var mid = Height / 2f;
			for (var i = 0; i < bars; i++)
			{
				var phase = _t + i * 0.45f;
				var h = Height * (0.28f + 0.36f * (0.5f + 0.5f * MathF.Sin(phase)));
				var x = i * (barW + gap);
				var rect = new ARectF(x, mid - h / 2f, x + barW, mid + h / 2f);
				canvas.DrawRoundRect(rect, barW / 2f, barW / 2f, _paint);
			}
		}

		protected override void OnDetachedFromWindow()
		{
			try { _anim?.Cancel(); } catch { }
			base.OnDetachedFromWindow();
		}
	}
}
