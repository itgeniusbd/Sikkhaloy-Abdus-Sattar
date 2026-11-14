namespace AlFouadApp;
public class App : Application { protected override Window CreateWindow(IActivationState? state) => new Window(new MainPage()); }
public static class InstitutionConfig {
 public const string AppName="AL-FOUAD";
 public const string BrandDark="#56191B";
 public const string BrandGold="#D0BE78";
 public const string HomeUrl="https://al-fouadacademy.com/";
 public const string LoginUrl="https://hybrid.sikkhaloy.com/login";
 public const string ApiBaseUrl="https://hybridapi.sikkhaloy.com";
 public static bool IsTrustedUrl(string? url) => Uri.TryCreate(url,UriKind.Absolute,out var u) && u.Scheme=="https" && u.Port==443 && (u.Host=="al-fouadacademy.com" || u.Host=="www.al-fouadacademy.com" || u.Host=="hybrid.sikkhaloy.com");
 public static string? AbsoluteMediaUrl(string? url)
 {
  if (string.IsNullOrWhiteSpace(url)) return null;
  url = url.Trim();
  if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
   return url;
  return ApiBaseUrl.TrimEnd('/') + "/" + url.TrimStart('/');
 }
 public static bool IsHybridUrl(string? url) => Uri.TryCreate(url,UriKind.Absolute,out var u) && u.Scheme=="https" && u.Host.Equals("hybrid.sikkhaloy.com",StringComparison.OrdinalIgnoreCase);
}
public static class MauiProgram {
 public static MauiApp CreateMauiApp() {
 var b=MauiApp.CreateBuilder().UseMauiApp<App>();
 Microsoft.Maui.Handlers.WebViewHandler.Mapper.AppendToMapping("ALFOUAD",(h,v)=> {
 var w=h.PlatformView; w.Settings.JavaScriptEnabled=true; w.Settings.DomStorageEnabled=true; w.Settings.SetGeolocationEnabled(true); w.Settings.MixedContentMode=Android.Webkit.MixedContentHandling.NeverAllow; w.Settings.MediaPlaybackRequiresUserGesture=false; w.Settings.AllowFileAccess=false;
 try { w.AddJavascriptInterface(new NativePushBridge(), NativePushBridge.Name); NativePushBridge.AttachWebView(w); } catch { }
 if(h is Microsoft.Maui.Handlers.WebViewHandler handler) { w.SetWebViewClient(new AppWebViewClient(handler)); w.SetWebChromeClient(new AppWebChromeClient(handler)); }
 }); return b.Build(); }
}
