using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using Android.OS;
using Android.Views;
using Android.Widget;
using AView = Android.Views.View;
using AColor = Android.Graphics.Color;
using AButton = Android.Widget.Button;

namespace AlFouadApp;

/// <summary>
/// Lock-screen / full-screen incoming voice-call UI (WhatsApp-style answer and decline).
/// Branding comes from <see cref="InstitutionConfig"/>.
/// </summary>
[Activity(
	Theme = "@android:style/Theme.DeviceDefault.NoActionBar",
	Exported = false,
	ExcludeFromRecents = true,
	ShowWhenLocked = true,
	TurnScreenOn = true,
	LaunchMode = LaunchMode.SingleInstance,
	ScreenOrientation = ScreenOrientation.Portrait,
	TaskAffinity = "")]
public sealed class IncomingCallActivity : Activity
{
	IncomingCallRequest _request = new("", null, null, null, null, null, null);

	protected override void OnCreate(Bundle? savedInstanceState)
	{
		base.OnCreate(savedInstanceState);
		SetLockScreenFlags();
		_request = AppPush.FromIntent(Intent);
		SetContentView(BuildView());
	}

	protected override void OnNewIntent(Intent? intent)
	{
		base.OnNewIntent(intent);
		Intent = intent;
		_request = AppPush.FromIntent(intent);
		SetContentView(BuildView());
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
			Window?.AddFlags(
				WindowManagerFlags.ShowWhenLocked
				| WindowManagerFlags.TurnScreenOn
				| WindowManagerFlags.KeepScreenOn
				| WindowManagerFlags.DismissKeyguard);
		}
		catch { }
	}

	AView BuildView()
	{
		var maroon = AColor.ParseColor(InstitutionConfig.BrandDark);
		var gold = AColor.ParseColor(InstitutionConfig.BrandGold);
		var school = string.IsNullOrWhiteSpace(_request.SchoolName) ? InstitutionConfig.AppName : _request.SchoolName!;
		var title = string.IsNullOrWhiteSpace(_request.Title) ? school : _request.Title;
		var body = string.IsNullOrWhiteSpace(_request.Body) ? "একটি ভয়েস বার্তা এসেছে" : _request.Body;

		var root = new LinearLayout(this) { Orientation = Orientation.Vertical };
		root.SetBackgroundColor(maroon);
		root.SetPadding(Dp(28), Dp(72), Dp(28), Dp(48));
		root.SetGravity(GravityFlags.CenterHorizontal);

		var heading = new TextView(this)
		{
			Text = "ইনকামিং কল",
			TextSize = 16f,
			Gravity = GravityFlags.Center
		};
		heading.SetTextColor(gold);
		root.AddView(heading, Match());

		var name = new TextView(this)
		{
			Text = title,
			TextSize = 28f,
			Gravity = GravityFlags.Center
		};
		name.SetTypeface(Typeface.Default, TypefaceStyle.Bold);
		name.SetTextColor(AColor.White);
		name.SetPadding(0, Dp(18), 0, Dp(8));
		root.AddView(name, Match());

		var schoolLabel = new TextView(this)
		{
			Text = school,
			TextSize = 16f,
			Gravity = GravityFlags.Center
		};
		schoolLabel.SetTextColor(gold);
		root.AddView(schoolLabel, Match());

		var message = new TextView(this)
		{
			Text = body,
			TextSize = 15f,
			Gravity = GravityFlags.Center
		};
		message.SetTextColor(AColor.ParseColor("#F3E6C3"));
		message.SetPadding(0, Dp(20), 0, Dp(40));
		root.AddView(message, Match());

		var spacer = new Space(this);
		root.AddView(spacer, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1f));

		var actions = new LinearLayout(this) { Orientation = Orientation.Horizontal };
		actions.SetGravity(GravityFlags.Center);
		actions.AddView(CircleButton("#C62828", "কাটুন", Decline), new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f));
		actions.AddView(CircleButton("#2E7D32", "গ্রহণ করুন", Accept), new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f));
		root.AddView(actions, Match());
		return root;
	}

	AView CircleButton(string color, string label, EventHandler click)
	{
		var wrap = new LinearLayout(this) { Orientation = Orientation.Vertical };
		wrap.SetGravity(GravityFlags.CenterHorizontal);
		var button = new AButton(this)
		{
			Text = label.Length > 0 ? label[..1] : "•",
			TextSize = 20f
		};
		button.SetTextColor(AColor.White);
		button.SetBackgroundColor(AColor.ParseColor(color));
		var size = Dp(72);
		var lp = new LinearLayout.LayoutParams(size, size) { Gravity = GravityFlags.CenterHorizontal };
		button.SetOnClickListener(new Click(click));
		wrap.AddView(button, lp);
		var text = new TextView(this) { Text = label, TextSize = 14f, Gravity = GravityFlags.Center };
		text.SetTextColor(AColor.White);
		text.SetPadding(0, Dp(8), 0, 0);
		wrap.AddView(text, Match());
		return wrap;
	}

	void Accept(object? sender, EventArgs e)
	{
		var url = AppPush.AnswerUrl(_request.Url);
		AppPush.DismissIncomingCall(this);
		try
		{
			var intent = new Intent(this, typeof(MainActivity));
			intent.SetFlags(ActivityFlags.NewTask | ActivityFlags.ClearTop | ActivityFlags.SingleTop);
			if (InstitutionConfig.IsTrustedUrl(url))
				intent.PutExtra(AppPush.UrlExtra, url);
			StartActivity(intent);
		}
		catch { }
		Finish();
	}

	void Decline(object? sender, EventArgs e)
	{
		AppPush.DismissIncomingCall(this);
		Finish();
	}

	protected override void OnDestroy()
	{
		base.OnDestroy();
	}

	int Dp(int value)
	{
		var d = Resources?.DisplayMetrics?.Density ?? 2f;
		return (int)(value * d + 0.5f);
	}

	static LinearLayout.LayoutParams Match() =>
		new(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);

	sealed class Click : Java.Lang.Object, AView.IOnClickListener
	{
		readonly EventHandler _handler;
		public Click(EventHandler handler) => _handler = handler;
		public void OnClick(AView? v) => _handler(v, EventArgs.Empty);
	}
}
