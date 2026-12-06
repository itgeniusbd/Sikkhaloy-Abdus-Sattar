using Android.App;
using Firebase.Messaging;

namespace MissionEducationApp;

/// <summary>
/// FCM entry point. Data-only high-priority messages arrive here even when the app is closed.
/// Copy this file (and AppPush / IncomingCall*) into another school app; keep the namespace in line with that app.
/// </summary>
[Service(Exported = false)]
[IntentFilter(new[] { "com.google.firebase.MESSAGING_EVENT" })]
public sealed class AppFirebaseService : FirebaseMessagingService
{
	public override void OnNewToken(string token) => AppPush.SetToken(token);

	public override void OnMessageReceived(RemoteMessage message)
	{
		var data = message.Data;
		string? Get(string key)
		{
			if (data is null) return null;
			return data.TryGetValue(key, out var value) ? value : null;
		}

		var note = message.GetNotification();
		var title = First(Get("title"), Get("schoolName"), note?.Title, InstitutionConfig.AppName);
		var body = First(Get("body"), note?.Body);
		var url = Get("url");
		var type = (Get("type") ?? "").Trim();
		var call = type.Equals("voice_call", StringComparison.OrdinalIgnoreCase)
			|| string.Equals(Get("call"), "true", StringComparison.OrdinalIgnoreCase)
			|| (url ?? "").IndexOf("voice-call", StringComparison.OrdinalIgnoreCase) >= 0;

		if (call)
		{
			AppPush.ShowIncomingCall(this, new IncomingCallRequest(
				title,
				body,
				url,
				Get("audioUrl"),
				Get("ringtoneUrl"),
				Get("logId"),
				Get("schoolName"),
				Get("photoUrl"),
				Get("logoUrl"),
				Get("heardUrl"),
				Get("speech")));
			return;
		}

		AppPush.Show(this, title, body, url);
	}

	static string First(params string?[] values)
	{
		foreach (var value in values)
		{
			if (!string.IsNullOrWhiteSpace(value))
				return value.Trim();
		}
		return InstitutionConfig.AppName;
	}
}
