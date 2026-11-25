using Android.Content;
using Android.OS;
using AUri = Android.Net.Uri;

namespace MuhammadiyaCadetApp;

/// <summary>
/// Home-screen unread number. Stock Android only draws a dot; vivo/iQOO (this school's test phone),
/// Samsung, Xiaomi and others read a launcher-specific broadcast / content provider — the same path Facebook uses.
/// </summary>
static class AppBadge
{
	const int ReceiverIncludeBackground = 0x01000000;

	public static void Apply(Context context, int count)
	{
		if (count < 0)
			count = 0;
		string pkg = context.PackageName ?? "";
		string cls = LaunchClass(context) ?? "";
		if (pkg.Length == 0)
			return;

		VivoBroadcast(context, pkg, cls, count);
		VivoProvider(context, pkg, cls, count);
		GenericBroadcast(context, pkg, cls, count);
	}

	static string? LaunchClass(Context context)
	{
		try
		{
			return context.PackageManager?.GetLaunchIntentForPackage(context.PackageName ?? "")
				?.Component?.ClassName;
		}
		catch
		{
			return null;
		}
	}

	static void VivoBroadcast(Context context, string pkg, string cls, int count)
	{
		foreach (var action in new[]
		{
			"launcher.action.CHANGE_APPLICATION_NOTIFICATION_NUM",
			"com.vivo.notificationcenter.badge.CHANGE"
		})
		{
			try
			{
				var intent = new Intent(action);
				intent.PutExtra("packageName", pkg);
				intent.PutExtra("className", cls);
				intent.PutExtra("notificationNum", count);
				intent.PutExtra("notiNum", count);
				if (Build.VERSION.SdkInt >= BuildVersionCodes.O)
					intent.AddFlags((ActivityFlags)ReceiverIncludeBackground);
				context.SendBroadcast(intent);
			}
			catch (Exception ex)
			{
				Android.Util.Log.Warn("MSUCM", "Badge broadcast: " + ex.Message);
			}
		}
	}

	static void VivoProvider(Context context, string pkg, string cls, int count)
	{
		foreach (var uri in new[]
		{
			"content://com.vivo.launcher.provider.badge.num",
			"content://com.vivo.abe.provider.app_badge"
		})
		{
			try
			{
				var values = new ContentValues();
				values.Put("package", pkg);
				values.Put("packageName", pkg);
				values.Put("class", cls);
				values.Put("className", cls);
				values.Put("badgenumber", count);
				values.Put("badgeNumber", count);
				values.Put("notificationNum", count);
				context.ContentResolver?.Insert(AUri.Parse(uri)!, values);
			}
			catch (Exception ex)
			{
				Android.Util.Log.Warn("MSUCM", "Badge provider: " + ex.Message);
			}
		}
	}

	static void GenericBroadcast(Context context, string pkg, string cls, int count)
	{
		try
		{
			var intent = new Intent("android.intent.action.BADGE_COUNT_UPDATE");
			intent.PutExtra("badge_count", count);
			intent.PutExtra("badge_count_package_name", pkg);
			intent.PutExtra("badge_count_class_name", cls);
			if (Build.VERSION.SdkInt >= BuildVersionCodes.O)
				intent.AddFlags((ActivityFlags)ReceiverIncludeBackground);
			context.SendBroadcast(intent);
		}
		catch { }
	}
}
