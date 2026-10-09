/* SIKKHALOY Hybrid: free Web Push opt-in + "install as app" (used by Sikkhaloy.App Layout/PushOptIn.razor). */
(function () {
    'use strict';
    const DISMISS_KEY = 'sk-push-dismissed-until';
    const DISMISS_DAYS = 7;
    let dotnet = null;
    let publicKey = '';
    let installEvent = null;
    let registration = null;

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

    window.addEventListener('beforeinstallprompt', (event) => {
        event.preventDefault();
        installEvent = event;
        if (dotnet) dotnet.invokeMethodAsync('OnInstallAvailable', true).catch(() => { });
    });
    window.addEventListener('appinstalled', () => {
        installEvent = null;
        if (dotnet) dotnet.invokeMethodAsync('OnInstallAvailable', false).catch(() => { });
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

    window.sikkhaloyPush = {
        /** Called after login: remembers the .NET banner and returns this device's state. */
        attach: async function (ref, key) {
            dotnet = ref;
            publicKey = key || '';
            const state = {
                supported: supported(),
                permission: 'Notification' in window ? Notification.permission : 'unsupported',
                ios: isIos(),
                standalone: isStandalone(),
                canInstall: !!installEvent,
                dismissed: dismissed(),
                subscription: null
            };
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
