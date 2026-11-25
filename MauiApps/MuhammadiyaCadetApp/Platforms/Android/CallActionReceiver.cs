using Android.App;
using Android.Content;

namespace MuhammadiyaCadetApp;

/// <summary>Accept / Decline from the heads-up notification. Accept stays on the lock screen.</summary>
[BroadcastReceiver(Enabled = true, Exported = false)]
public sealed class CallActionReceiver : BroadcastReceiver
{
	public const string ActionAccept = "com.sikkhaloy.muhammadiyacadet.CALL_ACCEPT";
	public const string ActionDecline = "com.sikkhaloy.muhammadiyacadet.CALL_DECLINE";

	public override void OnReceive(Context? context, Intent? intent)
	{
		if (context is null || intent is null)
			return;
		var request = AppPush.FromIntent(intent);
		if (intent.Action == ActionDecline)
		{
			AppPush.MarkCallRead(context, request);
			AppPush.DismissIncomingCall(context);
			return;
		}
		if (intent.Action != ActionAccept)
			return;

		AppPush.StopRingtone(context);
		var screen = new Intent(context, typeof(IncomingCallActivity));
		screen.SetFlags(ActivityFlags.NewTask | ActivityFlags.ClearTop | ActivityFlags.SingleTop);
		AppPush.PutCallExtras(screen, request);
		screen.PutExtra(IncomingCallActivity.AutoAnswerExtra, true);
		context.StartActivity(screen);
	}
}
