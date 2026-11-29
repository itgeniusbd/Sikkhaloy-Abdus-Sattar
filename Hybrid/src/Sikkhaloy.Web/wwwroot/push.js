/* SIKKHALOY Hybrid: free Web Push opt-in + "install as app" (used by Sikkhaloy.App Layout/PushOptIn.razor). */
(function () {
    'use strict';
    const DISMISS_KEY = 'sk-push-dismissed-until';
    const DISMISS_DAYS = 7;
    let dotnet = null;
    let publicKey = '';
    let installEvent = null;
    let registration = null;
    const installRefs = new Set();
    const INSTALLED_KEY = 'sk-app-installed-until';
    const STANDALONE_SEEN_KEY = 'sk-standalone-seen';

    const supported = () => 'serviceWorker' in navigator && 'PushManager' in window && 'Notification' in window;
    const isIos = () => /iphone|ipad|ipod/i.test(navigator.userAgent)
        || (navigator.platform === 'MacIntel' && navigator.maxTouchPoints > 1);
    const isStandalone = () => window.matchMedia('(display-mode: standalone)').matches || navigator.standalone === true;

    function b64urlToBytes(value) {
        const pad = '='.repeat((4 - (value.length % 4)) % 4);
        const raw = atob((value + pad).replace(/-/g, '+').replace(/_/g, '/'));
        const out = new Uint8Array(raw.length);
        for (let i = 0; i < raw.length; i++) out[i] = raw.charCodeAt(i);
        return out;
    }

    function bytesToB64url(buffer) {
        const bytes = new Uint8Array(buffer);
        let raw = '';
        for (let i = 0; i < bytes.length; i++) raw += String.fromCharCode(bytes[i]);
        return btoa(raw).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
    }

    function sameKey(subscription) {
        try {
            const key = subscription.options && subscription.options.applicationServerKey;
            return !key || !publicKey || bytesToB64url(key) === publicKey;
        } catch (e) {
            return true;
        }
    }

    function describe(subscription) {
        if (!subscription) return null;
        const p256 = subscription.getKey ? subscription.getKey('p256dh') : null;
        const auth = subscription.getKey ? subscription.getKey('auth') : null;
        if (!p256 || !auth) return null;
        return {
            endpoint: subscription.endpoint,
            p256dh: bytesToB64url(p256),
            auth: bytesToB64url(auth),
            userAgent: (navigator.userAgent || '').slice(0, 300)
        };
    }

    async function ready() {
        if (registration) return registration;
        registration = await navigator.serviceWorker.register('/sw.js', { scope: '/' });
        await navigator.serviceWorker.ready;
        return registration;
    }

    async function current() {
        if (!supported()) return null;
        const reg = await ready();
        let sub = await reg.pushManager.getSubscription();
        if (sub && !sameKey(sub)) {
            // server key changed: the old subscription can never be used again
            try { await sub.unsubscribe(); } catch (e) { /* ignore */ }
            sub = null;
        }
        return sub;
    }

    async function subscribe() {
        try {
            if (!publicKey) return { subscription: null, error: 'no-key' };
            const reg = await ready();
            let sub = await current();
            if (!sub) {
                sub = await reg.pushManager.subscribe({ userVisibleOnly: true, applicationServerKey: b64urlToBytes(publicKey) });
            }
            const info = describe(sub);
            return info ? { subscription: info, error: null } : { subscription: null, error: 'no-keys' };
        } catch (e) {
            return { subscription: null, error: (e && e.name) || 'error' };
        }
    }

    function dismissed() {
        try {
            const until = parseInt(localStorage.getItem(DISMISS_KEY) || '0', 10);
            return until > Date.now();
        } catch (e) {
            return false;
        }
    }

    function notifyInstall(installed) {
        if (dotnet) dotnet.invokeMethodAsync('OnInstallAvailable', !!installEvent).catch(() => { });
        installRefs.forEach((ref) => ref.invokeMethodAsync('OnInstallChanged', !!installEvent, !!installed).catch(() => installRefs.delete(ref)));
    }

    window.addEventListener('beforeinstallprompt', (event) => {
        event.preventDefault();
        installEvent = event;
        // the browser offers install again, so the app is not installed (any more)
        try { localStorage.removeItem(INSTALLED_KEY); } catch (e) { /* ignore */ }
        notifyInstall(false);
    });
    window.addEventListener('appinstalled', () => {
        installEvent = null;
        try { localStorage.setItem(INSTALLED_KEY, String(Date.now() + 30 * 86400000)); } catch (e) { /* ignore */ }
        closeGuide();
        notifyInstall(true);
    });

    if ('serviceWorker' in navigator) {
        navigator.serviceWorker.addEventListener('message', (event) => {
            const msg = event.data || {};
            if (msg.type === 'sikkhaloy-push-navigate' && msg.url) {
                try {
                    const url = new URL(msg.url, location.origin);
                    if (url.origin !== location.origin) return;
                    if (window.Blazor && typeof window.Blazor.navigateTo === 'function') {
                        window.Blazor.navigateTo(url.pathname + url.search + url.hash);
                    } else {
                        location.href = url.href;
                    }
                } catch (e) { /* ignore */ }
            } else if (msg.type === 'sikkhaloy-push-changed' && dotnet && Notification.permission === 'granted') {
                subscribe().then((result) => {
                    if (result.subscription) dotnet.invokeMethodAsync('OnPushResult', result).catch(() => { });
                });
            }
        });
        // keep an already-allowed device's worker alive / updated on every visit
        if ('Notification' in window && Notification.permission === 'granted') {
            window.addEventListener('load', () => { ready().catch(() => { }); });
        }
    }

    /* ---------- "অ্যাপ হিসেবে ইনস্টল করুন" (Sikkhaloy.App Layout/InstallAppButton.razor) ---------- */
    let texts = {};
    let guideEl = null;
    const ua = () => navigator.userAgent || '';
    const isInApp = () => /FBAN|FBAV|FB_IAB|FBIOS|Messenger|Instagram|Line\/|Snapchat|musical_ly|BytedanceWebview|TikTok/i.test(ua());
    // a plain Android WebView inside a native app (e.g. a school's own app): installing makes no sense there
    const isNativeWebView = () => /; wv\)/.test(ua()) && !isInApp();
    const isAndroid = () => /Android/i.test(ua());
    const isIosSafari = () => isIos() && !/CriOS|FxiOS|EdgiOS|OPiOS|GSA\//i.test(ua()) && !isInApp();
    const recentlyInstalled = () => {
        try { return parseInt(localStorage.getItem(INSTALLED_KEY) || '0', 10) > Date.now(); } catch (e) { return false; }
    };
    const t = (key, fallback) => (texts && texts[key]) || fallback || '';
    const esc = (value) => String(value).replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));

    const SHARE_ICO = '<svg viewBox="0 0 24 24" width="18" height="18" fill="none" stroke="#2563eb" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M12 3v12"/><path d="M8 7l4-4 4 4"/><path d="M6 11H5a1 1 0 0 0-1 1v8a1 1 0 0 0 1 1h14a1 1 0 0 0 1-1v-8a1 1 0 0 0-1-1h-1"/></svg>';
    const ADD_ICO = '<svg viewBox="0 0 24 24" width="18" height="18" fill="none" stroke="#0f2744" stroke-width="2" stroke-linecap="round" aria-hidden="true"><rect x="3" y="3" width="18" height="18" rx="4"/><path d="M12 8v8M8 12h8"/></svg>';

    const IOS_ART = '<svg class="sk-inst-art" viewBox="0 0 300 150" role="img" aria-label="Share → Add to Home Screen">'
        + '<rect x="14" y="8" width="120" height="134" rx="16" fill="#f8fafc" stroke="#cbd5e1" stroke-width="2"/>'
        + '<rect x="24" y="22" width="100" height="10" rx="5" fill="#e2e8f0"/><rect x="24" y="40" width="80" height="8" rx="4" fill="#e2e8f0"/><rect x="24" y="54" width="90" height="8" rx="4" fill="#e2e8f0"/>'
        + '<rect x="14" y="110" width="120" height="32" rx="0" fill="#eef2f7"/><rect x="14" y="126" width="120" height="16" rx="8" fill="#eef2f7"/>'
        + '<circle cx="74" cy="124" r="14" fill="#dbeafe" stroke="#2563eb" stroke-width="2"/>'
        + '<g transform="translate(64 113)" fill="none" stroke="#2563eb" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M10 2v11"/><path d="M6.5 5.5L10 2l3.5 3.5"/><path d="M5 9H4v9h12V9h-1"/></g>'
        + '<path d="M146 75h28" stroke="#0f766e" stroke-width="3" stroke-linecap="round"/><path d="M168 68l8 7-8 7" fill="none" stroke="#0f766e" stroke-width="3" stroke-linecap="round" stroke-linejoin="round"/>'
        + '<rect x="186" y="36" width="104" height="78" rx="12" fill="#fff" stroke="#cbd5e1" stroke-width="2"/>'
        + '<rect x="196" y="48" width="84" height="8" rx="4" fill="#e2e8f0"/>'
        + '<rect x="192" y="64" width="92" height="26" rx="8" fill="#ecfdf5" stroke="#10b981" stroke-width="2"/>'
        + '<g transform="translate(198 69)" fill="none" stroke="#0f2744" stroke-width="1.8" stroke-linecap="round"><rect x="0" y="0" width="16" height="16" rx="4"/><path d="M8 4v8M4 8h8"/></g>'
        + '<text x="220" y="81" font-size="9" font-family="sans-serif" font-weight="700" fill="#0f2744">Add to Home</text>'
        + '<rect x="196" y="98" width="70" height="8" rx="4" fill="#e2e8f0"/>'
        + '</svg>';

    function injectStyle() {
        if (document.getElementById('sk-inst-style')) return;
        const css = '.sk-inst-ov{position:fixed;inset:0;z-index:100000;background:rgba(15,39,68,.55);display:flex;align-items:flex-end;justify-content:center;padding:12px;animation:skInstFade .18s ease}'
            + '@media(min-width:640px){.sk-inst-ov{align-items:center}}'
            + '.sk-inst-card{background:#fff;color:#0f2744;width:100%;max-width:440px;max-height:92vh;overflow:auto;border-radius:18px;padding:18px 18px 16px;box-shadow:0 20px 50px rgba(0,0,0,.25);font-family:inherit;animation:skInstUp .22s ease}'
            + '.sk-inst-head{display:flex;align-items:center;gap:10px;margin-bottom:10px}.sk-inst-head img{width:42px;height:42px;border-radius:10px}'
            + '.sk-inst-head h3{margin:0;font-size:1.08rem;line-height:1.3}.sk-inst-x{margin-left:auto;border:0;background:#f1f5f9;border-radius:50%;width:32px;height:32px;font-size:20px;line-height:1;cursor:pointer;color:#334155}'
            + '.sk-inst-art{display:block;width:100%;max-width:300px;margin:4px auto 10px}'
            + '.sk-inst-steps{margin:0;padding:0;list-style:none;counter-reset:s;display:flex;flex-direction:column;gap:8px}'
            + '.sk-inst-steps li{counter-increment:s;display:flex;gap:10px;align-items:flex-start;font-size:.93rem;line-height:1.45}'
            + '.sk-inst-steps li::before{content:counter(s);flex:0 0 24px;height:24px;border-radius:50%;background:#0f766e;color:#fff;font-weight:800;font-size:.8rem;display:grid;place-items:center}'
            + '.sk-inst-steps svg{vertical-align:-4px;margin:0 2px}'
            + '.sk-inst-note{margin:12px 0 0;padding:9px 11px;border-radius:10px;background:#fff8e1;border:1px solid #fde68a;color:#92400e;font-size:.84rem;font-weight:600}'
            + '.sk-inst-acts{display:flex;gap:8px;margin-top:14px;flex-wrap:wrap}.sk-inst-acts button{flex:1 1 auto;border-radius:10px;padding:10px 14px;font:inherit;font-weight:800;cursor:pointer;border:1px solid #cbd5e1;background:#fff;color:#0f2744}'
            + '.sk-inst-acts .is-main{background:#0f766e;border-color:#0f766e;color:#fff}'
            + '@keyframes skInstFade{from{opacity:0}to{opacity:1}}@keyframes skInstUp{from{transform:translateY(24px);opacity:.4}to{transform:none;opacity:1}}';
        const style = document.createElement('style');
        style.id = 'sk-inst-style';
        style.textContent = css;
        document.head.appendChild(style);
    }

    function closeGuide() {
        if (guideEl) {
            guideEl.remove();
            guideEl = null;
            document.removeEventListener('keydown', onKey);
        }
    }

    function onKey(e) { if (e.key === 'Escape') closeGuide(); }

    function showGuide(kind) {
        closeGuide();
        injectStyle();
        let title = t('title', 'অ্যাপ হিসেবে ইনস্টল করুন');
        let art = '';
        let steps = [];
        let note = '';
        let copy = false;
        if (kind === 'ios') {
            art = IOS_ART;
            steps = [SHARE_ICO + ' ' + esc(t('ios1')), ADD_ICO + ' ' + esc(t('ios2')), esc(t('ios3'))];
            note = esc(t('iosNote'));
            if (!isIosSafari()) note = esc(t('iosSafari')) + '<br>' + note;
        } else if (kind === 'inapp') {
            title = t('inappTitle', 'Chrome-এ খুলুন');
            steps = [esc(t('inapp1')), esc(t('inapp2')), esc(t('inapp3'))];
            copy = true;
        } else if (kind === 'android') {
            steps = [esc(t('and1')), ADD_ICO + ' ' + esc(t('and2')), esc(t('and3'))];
            note = esc(t('andNote'));
        } else {
            steps = [esc(t('desk1')), esc(t('and3'))];
            note = esc(t('andNote'));
        }
        const ov = document.createElement('div');
        ov.className = 'sk-inst-ov';
        ov.setAttribute('role', 'dialog');
        ov.setAttribute('aria-modal', 'true');
        ov.innerHTML = '<div class="sk-inst-card">'
            + '<div class="sk-inst-head"><img src="/pwa/icon-192.png" alt=""><h3>' + esc(title) + '</h3>'
            + '<button type="button" class="sk-inst-x" aria-label="' + esc(t('close', 'ঠিক আছে')) + '">×</button></div>'
            + art
            + '<ol class="sk-inst-steps">' + steps.map((s) => '<li><span>' + s + '</span></li>').join('') + '</ol>'
            + (note ? '<p class="sk-inst-note">' + note + '</p>' : '')
            + '<div class="sk-inst-acts">'
            + (copy ? '<button type="button" class="sk-inst-copy">' + esc(t('copy', 'লিংক কপি করুন')) + '</button>' : '')
            + '<button type="button" class="is-main sk-inst-ok">' + esc(t('close', 'ঠিক আছে')) + '</button></div></div>';
        ov.addEventListener('click', (e) => { if (e.target === ov) closeGuide(); });
        ov.querySelector('.sk-inst-x').addEventListener('click', closeGuide);
        ov.querySelector('.sk-inst-ok').addEventListener('click', closeGuide);
        const copyBtn = ov.querySelector('.sk-inst-copy');
        if (copyBtn) {
            copyBtn.addEventListener('click', async () => {
                const link = location.origin + '/';
                try {
                    await navigator.clipboard.writeText(link);
                } catch (e) {
                    const box = document.createElement('textarea');
                    box.value = link;
                    document.body.appendChild(box);
                    box.select();
                    try { document.execCommand('copy'); } catch (x) { /* ignore */ }
                    box.remove();
                }
                copyBtn.textContent = t('copied', 'লিংক কপি হয়েছে');
            });
        }
        document.addEventListener('keydown', onKey);
        document.body.appendChild(ov);
        guideEl = ov;
    }

    window.sikkhaloyInstall = {
        /** Returns whether the button should show (false in the installed app / native WebView / just installed). */
        register: function (ref, strings) {
            if (ref) installRefs.add(ref);
            if (strings) texts = strings;
            return {
                show: !isStandalone() && !isNativeWebView() && !recentlyInstalled(),
                canPrompt: !!installEvent
            };
        },
        unregister: function (ref) { installRefs.delete(ref); },
        setText: function (strings) { if (strings) texts = strings; },
        /** Plain onclick (keeps the user gesture that prompt() needs). */
        click: async function () {
            if (installEvent) {
                const ev = installEvent;
                installEvent = null;
                try {
                    ev.prompt();
                    const choice = await ev.userChoice;
                    if (choice && choice.outcome === 'accepted') return;
                } catch (e) {
                    showGuide(isAndroid() ? 'android' : 'desktop');
                }
                notifyInstall(false);
                return;
            }
            if (isIos()) showGuide(isInApp() ? 'inapp' : 'ios');
            else if (isInApp()) showGuide('inapp');
            else if (isAndroid()) showGuide('android');
            else showGuide('desktop');
        },
        guide: showGuide
    };

    function nativeToken() {
        try {
            var native = window.sikkhaloyNativePush;
            if (!native) return '';
            var token = typeof native.token === 'function' ? native.token() : native.token;
            return token ? String(token) : '';
        } catch (e) {
            return '';
        }
    }

    window.sikkhaloyPush = {
        /** Firebase token from a school Android app (empty in a normal browser). */
        nativeToken: nativeToken,
        /** Called after login: remembers the .NET banner and returns this device's state. */
        attach: async function (ref, key) {
            dotnet = ref;
            publicKey = key || '';
            // first launch from the home-screen icon: ask for notifications again even if "পরে" was pressed in the browser
            if (isStandalone()) {
                try {
                    if (!localStorage.getItem(STANDALONE_SEEN_KEY)) {
                        localStorage.setItem(STANDALONE_SEEN_KEY, '1');
                        localStorage.removeItem(DISMISS_KEY);
                    }
                } catch (e) { /* ignore */ }
            }
            const state = {
                supported: supported(),
                permission: 'Notification' in window ? Notification.permission : 'unsupported',
                ios: isIos(),
                standalone: isStandalone(),
                canInstall: !!installEvent,
                dismissed: dismissed(),
                subscription: null
            };
            window.addEventListener('sikkhaloy-native-push', function () {
                var token = nativeToken();
                if (token && dotnet) dotnet.invokeMethodAsync('OnNativeToken', token).catch(function () { });
            });
            if (state.supported && state.permission === 'granted') {
                try { state.subscription = describe(await current()); } catch (e) { /* ignore */ }
            }
            return state;
        },
        /** Must run inside the click itself (plain onclick) so the browser shows the permission prompt. */
        enable: function () {
            if (!supported()) {
                if (dotnet) dotnet.invokeMethodAsync('OnPushResult', { subscription: null, error: 'unsupported' }).catch(() => { });
                return;
            }
            const asked = Notification.permission === 'granted'
                ? Promise.resolve('granted')
                : new Promise((resolve) => {
                    const p = Notification.requestPermission(resolve);
                    if (p && p.then) p.then(resolve);
                });
            asked.then(async (permission) => {
                const result = permission === 'granted' ? await subscribe() : { subscription: null, error: permission };
                if (dotnet) await dotnet.invokeMethodAsync('OnPushResult', result).catch(() => { });
            });
        },
        subscribe: subscribe,
        install: async function () {
            if (!installEvent) return false;
            const ev = installEvent;
            installEvent = null;
            ev.prompt();
            try { await ev.userChoice; } catch (e) { /* ignore */ }
            if (dotnet) dotnet.invokeMethodAsync('OnInstallAvailable', false).catch(() => { });
            return true;
        },
        dismiss: function () {
            try { localStorage.setItem(DISMISS_KEY, String(Date.now() + DISMISS_DAYS * 86400000)); } catch (e) { /* ignore */ }
        },
        /** This browser's push endpoint (for logout), or null. Never asks for anything. */
        endpoint: async function () {
            try {
                if (!supported() || Notification.permission !== 'granted') return null;
                const reg = await navigator.serviceWorker.getRegistration('/');
                const sub = reg ? await reg.pushManager.getSubscription() : null;
                return sub ? sub.endpoint : null;
            } catch (e) {
                return null;
            }
        }
    };
})();
