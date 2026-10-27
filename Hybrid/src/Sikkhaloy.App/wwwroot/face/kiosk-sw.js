// Gate kiosk service worker: keeps the kiosk page, the face library and the models so the tablet starts without internet.
// Registered with scope /attendance/ (served from /attendance/gate-kiosk-sw.js, Service-Worker-Allowed: /attendance/).
// It only answers the files listed below; every other request (the school's other pages, /face-api/*) goes to the network.
const CACHE = 'face-kiosk-v20';
const BASE = '/_content/Sikkhaloy.App/face/';
const PAGE = '/attendance/gate-kiosk';
const FILES = [
    BASE + 'kiosk.css?v=13', BASE + 'kiosk.js?v=20', BASE + 'kiosk-i18n.js?v=14', BASE + 'kiosk-voice.js?v=3', BASE + 'kiosk-neural.js?v=1', BASE + 'face-core.js?v=4', BASE + 'face-api.js?v=1.7.15',
    BASE + 'models/tiny_face_detector_model-weights_manifest.json', BASE + 'models/tiny_face_detector_model.bin',
    BASE + 'models/face_landmark_68_model-weights_manifest.json', BASE + 'models/face_landmark_68_model.bin',
    BASE + 'models/face_recognition_model-weights_manifest.json', BASE + 'models/face_recognition_model.bin'
];

self.addEventListener('install', event => {
    event.waitUntil((async () => {
        const cache = await caches.open(CACHE);
        await cache.addAll([PAGE, ...FILES]);
        await self.skipWaiting();
    })());
});

self.addEventListener('activate', event => {
    event.waitUntil((async () => {
        for (const key of await caches.keys()) if (key !== CACHE && key.startsWith('face-kiosk-')) await caches.delete(key);
        await self.clients.claim();
    })());
});

self.addEventListener('fetch', event => {
    const request = event.request;
    if (request.method !== 'GET') return;
    const url = new URL(request.url);
    if (url.origin !== location.origin) return;
    const isPage = url.pathname === PAGE;
    const isAsset = url.pathname.startsWith(BASE) && !url.pathname.endsWith('.razor');
    if (!isPage && !isAsset) return;
    if (isPage) {
        // network first so a new deploy is picked up; the cached copy is the offline start
        event.respondWith((async () => {
            try {
                const fresh = await fetch(request);
                if (fresh.ok) (await caches.open(CACHE)).put(PAGE, fresh.clone());
                return fresh;
            } catch {
                return (await caches.match(PAGE)) || Response.error();
            }
        })());
        return;
    }
    // library and models never change for a given ?v= : cache first
    event.respondWith((async () => {
        const cached = await caches.match(request, { ignoreVary: true });
        if (cached) return cached;
        const fresh = await fetch(request);
        if (fresh.ok && FILES.some(f => f.split('?')[0] === url.pathname)) (await caches.open(CACHE)).put(request, fresh.clone());
        return fresh;
    })());
});
