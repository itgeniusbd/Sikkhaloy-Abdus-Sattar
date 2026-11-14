namespace NayatolaApp;
// Presentation policy only: never an authorization/session decision. No cookies or storage are read.
public static class ShellChromePolicy {
 public static bool IsPortal(string? url)=>Uri.TryCreate(url,UriKind.Absolute,out var u)&&u.Scheme=="https"&&u.Port==443&&u.UserInfo.Length==0&&u.Host.Equals("hybrid.sikkhaloy.com",StringComparison.OrdinalIgnoreCase);
 public static string Path(string url){var u=new Uri(url);var path=u.Fragment.StartsWith("#/")?u.Fragment[1..].Split('?')[0]:u.AbsolutePath;try{path=Uri.UnescapeDataString(path);}catch{}return path.TrimEnd('/').ToLowerInvariant();}
 public static bool PublicRoute(string? url){if(!IsPortal(url))return true;var p=Path(url!);foreach(var route in new[]{"/login","/signin","/sign-in","/logout","/forgot-password","/reset-password","/register","/account/login","/account/logout","/identity/account/login","/privacy","/terms","/about","/contact"})if(p==route||p.StartsWith(route+"/",StringComparison.Ordinal))return true;return false;}
 public static string Context(string? url){if(!Uri.TryCreate(url,UriKind.Absolute,out var u))return "";return u.GetLeftPart(UriPartial.Authority)+Path(url!);}
 public static bool Hide(string? url,string? evidence=null)=>IsPortal(url)&&!PublicRoute(url)&&evidence is not "public" and not "untrusted";
 public const string SnapshotScript = """
(function(){
 if(window!==window.top||location.origin!=='https://hybrid.sikkhaloy.com')return 'untrusted';
 var route=location.hash.indexOf('#/')===0?location.hash.slice(1).split('?')[0]:location.pathname;
 try{route=decodeURIComponent(route)}catch(e){}route=route.replace(/\/+$/,'').toLowerCase();
 if(/^\/(?:login|signin|sign-in|logout|forgot-password|reset-password|register|account\/(?:login|logout)|identity\/account\/login|privacy|terms|about|contact)(?:\/|$)/.test(route))return 'public';
 if(!document.body||document.readyState==='loading'||!document.body.children.length)return 'pending';
 var visible=function(e){if(!e||!e.getClientRects().length||e.closest('[hidden],[aria-hidden="true"]'))return false;var s=getComputedStyle(e);return s.display!=='none'&&s.visibility!=='hidden'};
 var clean=function(s){return (s||'').replace(/[\s\u200c\u200d]/g,'').toLowerCase()};
 var logout=[].some.call(document.querySelectorAll('a,button,[role="button"]'),function(e){if(!visible(e))return false;var label=clean((e.getAttribute('aria-label')||'')+' '+(e.getAttribute('title')||'')+' '+(e.textContent||''));return /logout|signout|logoff|লগআউট|সাইনআউট/.test(label)||/\/(logout|signout)(?:[/?#]|$)/i.test(e.getAttribute('href')||'')||!!e.querySelector('.lucide-log-out,[data-lucide="log-out"]')});
 var login=[].some.call(document.querySelectorAll('input[type="password"]'),function(p){if(!visible(p))return false;var form=p.closest('form')||p.parentElement?.parentElement;if(!form)return false;return [].some.call(form.querySelectorAll('input'),function(e){return visible(e)&&(e.autocomplete==='username'||e.type==='email'||/user|email|login/i.test(e.name||''))})||[].some.call(form.querySelectorAll('button,input[type="submit"]'),function(e){return visible(e)&&/login|signin|লগইন|প্রবেশ/.test(clean(e.textContent||e.value))})});
 if(login&&!logout)return 'public';
 // All non-public Hybrid routes include the root admin dashboard. Role names/translated body copy are not required.
 return 'portal';
})()
""";
}
