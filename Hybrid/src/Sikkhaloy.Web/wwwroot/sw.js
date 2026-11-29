/* SIKKHALOY Hybrid service worker: free Web Push only.
   No fetch handler and no caching on purpose: Blazor Server needs the live connection, and a cache could serve
   stale framework files after a deploy. */
'use strict';

const SW_VERSION = 'push-3';
const DEFAULT_ICON = '/pwa/icon-192.png';
const DEFAULT_BADGE = '/pwa/badge-72.png';

self.addEventListener('install', () => self.skipWaiting());
self.addEventListener('activate', (event) => event.waitUntil(self.clients.claim()));

function safeUrl(raw) {
    try {
        const url = new URL(raw || '/', self.location.origin);
        return url.origin === self.location.origin ? url.href : self.location.origin + '/';
    } catch (e) {
        return self.location.origin + '/';
    }
}

self.addEventListener('push', (event) => {
    let data = {};
    if (event.data) {
        try {
            data = event.data.json();
        } catch (e) {
            data = { body: event.data.text() };
        }
    }
    const title = data.title || 'শিক্ষালয়';
    const call = data.call === true;
    const options = {
        body: data.body || '',
        icon: data.icon || DEFAULT_ICON,
        badge: data.badge || DEFAULT_BADGE,
        tag: data.tag || undefined,
        renotify: !!data.tag,
        timestamp: data.ts || Date.now(),
        lang: 'bn',
        data: { url: safeUrl(data.url), call: call }
    };
    if (call) {
        options.requireInteraction = true;
        options.vibrate = [400, 180, 400, 180, 400, 700, 400, 180, 400];
        options.actions = [
            { action: 'answer', title: 'রিসিভ' },
            { action: 'decline', title: 'বন্ধ' }
        ];
    }
    event.waitUntil(self.registration.showNotification(title, options));
});

self.addEventListener('notificationclick', (event) => {
    event.notification.close();
    if (event.action === 'decline')
        return;
    let target = (event.notification.data && event.notification.data.url) || safeUrl('/');
    // answer button or a tap on a call notification: open the voice screen and start playing right away
    if (event.action === 'answer' || (!event.action && event.notification.data && event.notification.data.call)) {
        try {
            const answered = new URL(target);
            answered.searchParams.set('answer', '1');
            target = answered.href;
        } catch (e) { /* keep the plain url */ }
    }
    event.waitUntil((async () => {
        const windows = await self.clients.matchAll({ type: 'window', includeUncontrolled: true });
        for (const client of windows) {
            if (new URL(client.url).origin !== self.location.origin) continue;
            try {
                await client.focus();
            } catch (e) { /* not allowed: fall through to postMessage anyway */ }
            // let the open Blazor app navigate without a full reload (push.js listens)
            client.postMessage({ type: 'sikkhaloy-push-navigate', url: target });
            return;
        }
        if (self.clients.openWindow) {
            await self.clients.openWindow(target);
        }
    })());
});

// The browser rotated the subscription: tell an open tab so it re-saves; otherwise the next login re-saves it.
self.addEventListener('pushsubscriptionchange', (event) => {
    event.waitUntil((async () => {
        const windows = await self.clients.matchAll({ type: 'window', includeUncontrolled: true });
        windows.forEach((client) => client.postMessage({ type: 'sikkhaloy-push-changed', version: SW_VERSION }));
    })());
});
