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
        "push.needBody" => "মেসেজ লিখুন।",
        "push.needClass" => "অন্তত একটি শ্রেণি বাছাই করুন।",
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
