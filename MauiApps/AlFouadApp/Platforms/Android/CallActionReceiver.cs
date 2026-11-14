using Android.App;
using Android.Content;

namespace AlFouadApp;

/// <summary>Accept / Decline actions from the heads-up notification when the full-screen UI is not shown.</summary>
[BroadcastReceiver(Enabled = true, Exported = false)]
public sealed class CallActionReceiver : BroadcastReceiver
{
	public const string ActionAccept = "com.sikkhaloy.push.CALL_ACCEPT";
	public const string ActionDecline = "com.sikkhaloy.push.CALL_DECLINE";

	public override void OnReceive(Context? context, Intent? intent)
	{
		if (context is null || intent is null)
			return;
		var request = AppPush.FromIntent(intent);
		if (intent.Action == ActionDecline)
		{
			AppPush.DismissIncomingCall(context);
			return;
		}
		if (intent.Action != ActionAccept)
			return;

		var url = AppPush.AnswerUrl(request.Url);
		AppPush.DismissIncomingCall(context);
		var launch = new Intent(context, typeof(MainActivity));
		launch.SetFlags(ActivityFlags.NewTask | ActivityFlags.ClearTop | ActivityFlags.SingleTop);
		if (InstitutionConfig.IsTrustedUrl(url))
			launch.PutExtra(AppPush.UrlExtra, url);
		context.StartActivity(launch);
	}
}
