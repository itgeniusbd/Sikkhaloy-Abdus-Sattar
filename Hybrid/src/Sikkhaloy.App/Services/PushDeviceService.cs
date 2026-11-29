using Microsoft.JSInterop;
using Sikkhaloy.LocalData.Sync;
using Sikkhaloy.Shared.Push;

namespace Sikkhaloy.App.Services;

/// <summary>
/// Web only (hybrid.sikkhaloy.com): talks to wwwroot/push.js of Sikkhaloy.Web. The desktop app (WebView2) never
/// receives Web Push, so every call is a no-op there.
/// </summary>
public sealed class PushDeviceService
{
    private readonly AppHostInfo _host;
    private readonly IJSRuntime _js;
    private readonly IPushApiClient _api;

    public PushDeviceService(AppHostInfo host, IJSRuntime js, IPushApiClient api)
    {
        _host = host;
        _js = js;
        _api = api;
    }

    /// <summary>
    /// On logout (office / teacher accounts): stop this browser receiving the signed-out user's pushes. Other users of
    /// the same browser keep theirs. Never throws.
    /// </summary>
    public async Task ForgetThisDeviceAsync(string accessToken)
    {
        if (!_host.IsWeb || string.IsNullOrWhiteSpace(accessToken))
            return;
        try
        {
            var endpoint = await _js.InvokeAsync<string?>("sikkhaloyPush.endpoint");
            if (!string.IsNullOrWhiteSpace(endpoint))
                await _api.UnsubscribeAsync(accessToken, new PushUnsubscribeRequest { Endpoint = endpoint });
            var fcm = await _js.InvokeAsync<string?>("sikkhaloyPush.nativeToken");
            if (!string.IsNullOrWhiteSpace(fcm))
                await _api.UnregisterFcmAsync(accessToken, new PushFcmRequest { Token = fcm });
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or InvalidOperationException
                                       or TaskCanceledException or ObjectDisposedException)
        {
        }
    }

    /// <summary>Plain Bengali text for a push error code (api/push).</summary>
    public static string ErrorText(string? code) => code switch
    {
        null or "" => "",
        "push.notConfigured" => "সার্ভারে পুশ নোটিফিকেশনের কী (VAPID) এখনো সেট করা হয়নি।",
        "push.noSchema" => "ডাটাবেসে পুশ নোটিফিকেশনের টেবিল নেই (Push_Notification_Migration.sql চালানো হয়নি)।",
        "push.off" => "এই প্রতিষ্ঠানের পুশ নোটিফিকেশন বন্ধ রাখা আছে।",
        "push.needBody" => "মেসেজ লিখুন, অথবা নোটিশের ভয়েস ফাইল দিন।",
        "push.badAudio" => "ভয়েস ফাইলটি সেভ হয়নি। আবার আপলোড করুন।",
        "push.bad" => "এই বাটনটি চেনা যায়নি।",
        "push.needVoice" => "আগে নোটিশের ভয়েস ফাইল বেছে নিন, তারপর সেট করুন।",
        "push.noVoiceColumns" => "সেটিংস সংরক্ষণ হয়েছে, কিন্তু ভয়েস চালু করতে ডাটাবেসে Push_Voice_Mode_Migration.sql চালাতে হবে। এখন টেক্সটেই যাবে।",
        "push.noAutoDueColumn" => "\u0985\u09a8\u09cd\u09af\u09be\u09a8\u09cd\u09af \u09b8\u09c7\u099f\u09bf\u0982\u09b8 \u09b8\u09c7\u09ad \u09b9\u09af\u09bc\u09c7\u099b\u09c7, \u0995\u09bf\u09a8\u09cd\u09a4\u09c1 \u09b8\u09cd\u09ac\u09af\u09bc\u0982\u0995\u09cd\u09b0\u09bf\u09af\u09bc \u09ac\u0995\u09c7\u09af\u09bc\u09be \u09aa\u09c1\u09b6 \u099a\u09be\u09b2\u09c1 \u0995\u09b0\u09a4\u09c7 \u0986\u0997\u09c7 \u09a1\u09be\u099f\u09be\u09ac\u09c7\u09b8\u09c7 Push_Auto_Due_Migration.sql \u099a\u09be\u09b2\u09be\u09a4\u09c7 \u09b9\u09ac\u09c7\u0964",
        "push.needClass" => "অন্তত একটি শ্রেণি বাছাই করুন।",
        "push.needStudent" => "তালিকা থেকে অন্তত একজন শিক্ষার্থী বেছে নিন।",
        "push.needAudience" => "কাকে পাঠাবেন বাছাই করুন।",
        "push.wait" => "একটু আগেই পাঠানো হয়েছে। কয়েক সেকেন্ড পর আবার চেষ্টা করুন।",
        "push.noDevice" => "এই অ্যাকাউন্টের কোনো ডিভাইসে নোটিফিকেশন চালু নেই। আগে উপরের \"নোটিফিকেশন চালু করুন\" চাপুন।",
        "push.queue" => "পাঠানো শুরু করা যায়নি। আবার চেষ্টা করুন।",
        "push.badEndpoint" => "এই ব্রাউজারের নোটিফিকেশন ঠিকানা গ্রহণযোগ্য নয়।",
        "push.badKeys" => "এই ব্রাউজারের নোটিফিকেশন কী ঠিক নেই।",
        "push.role" => "এই অ্যাকাউন্টে পুশ নোটিফিকেশন নেওয়া যায় না।",
        "push.notAvailable" => "সার্ভার এখনো পুরনো ভার্সনে আছে (নতুন SyncApi পাবলিশ করতে হবে)।",
        "push.badReply" => "সার্ভারের উত্তর পড়া যায়নি।",
        "auth.forbidden" => "এই কাজের অনুমতি আপনার নেই।",
        "auth.expired" => "সেশন শেষ হয়েছে। আবার লগইন করুন।",
        _ => code
    };
}
