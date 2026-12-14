// QR card attendance scanner, shared by the signed-in scan page (/attendance/qr-scan, mode 'page') and the gate tablet QR mode
// (/attendance/gate-kiosk-qr, mode 'kiosk'). The page hands in how to send a punch and load the roster; everything else is here:
// camera + decode loop (BarcodeDetector, jsQR as fallback), GPS, the spoken name (kiosk-voice.js), the offline IndexedDB queue
// (sent at once, then every 3 minutes / when the net returns) and the result card. The server verifies the card signature,
// the location, the schedule and the cool-down again: nothing here decides attendance.
import * as core from './face-core.js?v=4';
import { tIn } from './kiosk-i18n.js?v=15';
import { createVoice } from './kiosk-voice.js?v=4';
import { createNeural } from './kiosk-neural.js?v=2';

const SYNC_MS = 3 * 60 * 1000;
const MAX_QUEUE_AGE_MS = 36 * 3600 * 1000;
const GPS_STALE_MS = 120000;
const SCAN_EVERY_MS = 140;
const RESULT_MS = 4500;
const UNKNOWN_REPEAT_MS = 4000;
const RECENT_MAX = 40;
const RECENT_EVERY_MS = 60000;
const SAME_CARD_QUIET_MS = 6000;     // the card is still in front of the camera right after it was saved: say nothing more

const TEXT = {"en": {"j.start": "Start scanning", "j.stop": "Stop", "j.hint": "Hold the ID card QR code in front of the camera", "j.queue": "{0} waiting to sync", "j.sync": "Sync now", "j.recent": "Recent scans", "j.gps": "Location", "j.gpsOk": "Location OK", "j.gpsWait": "Finding location\u2026", "j.gpsOut": "Outside the institution area", "j.off": "QR attendance is off. Turn it on in QR Attendance Settings.", "j.noGeo": "The institution location is not set.", "j.camErr": "The camera did not start. Allow camera permission and try again.", "j.gpsErr": "Location not available. Turn on location and allow it.", "j.ok": "Attendance saved", "j.exit": "Exit saved", "j.late": "Marked late", "j.dup": "Already marked", "j.queued": "Saved on this device, syncs when online", "j.bad": "Not marked", "j.unknown": "Unknown card", "j.voiceOn": "Voice on", "j.voiceOff": "Voice off", "j.net": "Offline", "j.revoked": "This device is no longer allowed", "j.loading": "Loading\u2026", "j.title": "QR gate attendance", "j.face": "Face mode", "j.noToken": "This tablet is not registered. Open the gate kiosk first with the link from the Face Gate Devices page.", "j.cool": "Just taken"}, "bn": {"j.start": "\u09b8\u09cd\u0995\u09cd\u09af\u09be\u09a8 \u09b6\u09c1\u09b0\u09c1 \u0995\u09b0\u09c1\u09a8", "j.stop": "\u09ac\u09a8\u09cd\u09a7 \u0995\u09b0\u09c1\u09a8", "j.hint": "\u0986\u0987\u09a1\u09bf \u0995\u09be\u09b0\u09cd\u09a1\u09c7\u09b0 QR \u0995\u09cb\u09a1 \u0995\u09cd\u09af\u09be\u09ae\u09c7\u09b0\u09be\u09b0 \u09b8\u09be\u09ae\u09a8\u09c7 \u09a7\u09b0\u09c1\u09a8", "j.queue": "{0}\u099f\u09bf \u09b8\u09bf\u0999\u09cd\u0995\u09c7\u09b0 \u0985\u09aa\u09c7\u0995\u09cd\u09b7\u09be\u09af\u09bc", "j.sync": "\u098f\u0996\u09a8\u0987 \u09b8\u09bf\u0999\u09cd\u0995", "j.recent": "\u09b8\u09be\u09ae\u09cd\u09aa\u09cd\u09b0\u09a4\u09bf\u0995 \u09b8\u09cd\u0995\u09cd\u09af\u09be\u09a8", "j.gps": "\u09b2\u09cb\u0995\u09c7\u09b6\u09a8", "j.gpsOk": "\u09b2\u09cb\u0995\u09c7\u09b6\u09a8 \u09a0\u09bf\u0995 \u0986\u099b\u09c7", "j.gpsWait": "\u09b2\u09cb\u0995\u09c7\u09b6\u09a8 \u0996\u09c1\u0981\u099c\u099b\u09c7\u2026", "j.gpsOut": "\u09aa\u09cd\u09b0\u09a4\u09bf\u09b7\u09cd\u09a0\u09be\u09a8\u09c7\u09b0 \u098f\u09b2\u09be\u0995\u09be\u09b0 \u09ac\u09be\u0987\u09b0\u09c7", "j.off": "QR \u09b9\u09be\u099c\u09bf\u09b0\u09be \u09ac\u09a8\u09cd\u09a7 \u0986\u099b\u09c7\u0964 QR \u09b9\u09be\u099c\u09bf\u09b0\u09be \u09b8\u09c7\u099f\u09bf\u0982\u09b8 \u09a5\u09c7\u0995\u09c7 \u099a\u09be\u09b2\u09c1 \u0995\u09b0\u09c1\u09a8\u0964", "j.noGeo": "\u09aa\u09cd\u09b0\u09a4\u09bf\u09b7\u09cd\u09a0\u09be\u09a8\u09c7\u09b0 \u09b2\u09cb\u0995\u09c7\u09b6\u09a8 \u09b8\u09c7\u099f \u0995\u09b0\u09be \u09b9\u09af\u09bc\u09a8\u09bf\u0964", "j.camErr": "\u0995\u09cd\u09af\u09be\u09ae\u09c7\u09b0\u09be \u099a\u09be\u09b2\u09c1 \u09b9\u09af\u09bc\u09a8\u09bf\u0964 \u0995\u09cd\u09af\u09be\u09ae\u09c7\u09b0\u09be\u09b0 \u0985\u09a8\u09c1\u09ae\u09a4\u09bf \u09a6\u09bf\u09af\u09bc\u09c7 \u0986\u09ac\u09be\u09b0 \u099a\u09c7\u09b7\u09cd\u099f\u09be \u0995\u09b0\u09c1\u09a8\u0964", "j.gpsErr": "\u09b2\u09cb\u0995\u09c7\u09b6\u09a8 \u09aa\u09be\u0993\u09af\u09bc\u09be \u09af\u09be\u099a\u09cd\u099b\u09c7 \u09a8\u09be\u0964 \u09b2\u09cb\u0995\u09c7\u09b6\u09a8 \u099a\u09be\u09b2\u09c1 \u0995\u09b0\u09c7 \u0985\u09a8\u09c1\u09ae\u09a4\u09bf \u09a6\u09bf\u09a8\u0964", "j.ok": "\u09b9\u09be\u099c\u09bf\u09b0\u09be \u09b8\u09c7\u09ad \u09b9\u09af\u09bc\u09c7\u099b\u09c7", "j.exit": "\u09ac\u09c7\u09b0 \u09b9\u0993\u09af\u09bc\u09be \u09b8\u09c7\u09ad \u09b9\u09af\u09bc\u09c7\u099b\u09c7", "j.late": "\u09a6\u09c7\u09b0\u09bf\u09a4\u09c7 \u09b9\u09be\u099c\u09bf\u09b0\u09be", "j.dup": "\u0986\u0997\u09c7\u0987 \u09b9\u09be\u099c\u09bf\u09b0\u09be \u09b9\u09af\u09bc\u09c7\u099b\u09c7", "j.queued": "\u09ab\u09cb\u09a8\u09c7 \u099c\u09ae\u09be \u0986\u099b\u09c7, \u09a8\u09c7\u099f \u098f\u09b2\u09c7 \u09b8\u09bf\u0999\u09cd\u0995 \u09b9\u09ac\u09c7", "j.bad": "\u09b9\u09be\u099c\u09bf\u09b0\u09be \u09b9\u09af\u09bc\u09a8\u09bf", "j.unknown": "\u0985\u099a\u09c7\u09a8\u09be \u0995\u09be\u09b0\u09cd\u09a1", "j.voiceOn": "\u0995\u09a3\u09cd\u09a0 \u099a\u09be\u09b2\u09c1", "j.voiceOff": "\u0995\u09a3\u09cd\u09a0 \u09ac\u09a8\u09cd\u09a7", "j.net": "\u09a8\u09c7\u099f \u09a8\u09c7\u0987", "j.revoked": "\u098f\u0987 \u099f\u09cd\u09af\u09be\u09ac\u09c7\u09b0 \u0985\u09a8\u09c1\u09ae\u09a4\u09bf \u09ac\u09be\u09a4\u09bf\u09b2 \u09b9\u09af\u09bc\u09c7\u099b\u09c7", "j.loading": "\u09b2\u09cb\u09a1 \u09b9\u099a\u09cd\u099b\u09c7\u2026", "j.title": "QR \u0997\u09c7\u099f \u09b9\u09be\u099c\u09bf\u09b0\u09be", "j.face": "\u09ab\u09c7\u09b8 \u09ae\u09cb\u09a1", "j.noToken": "\u098f\u0987 \u099f\u09cd\u09af\u09be\u09ac\u099f\u09bf \u09b0\u09c7\u099c\u09bf\u09b8\u09cd\u099f\u09be\u09b0 \u0995\u09b0\u09be \u09a8\u09c7\u0987\u0964 \u0986\u0997\u09c7 \u09ab\u09c7\u09b8 \u0997\u09c7\u099f \u09a1\u09bf\u09ad\u09be\u0987\u09b8 \u09aa\u09c7\u0987\u099c\u09c7\u09b0 \u09b2\u09bf\u0982\u0995 \u09a6\u09bf\u09af\u09bc\u09c7 \u0997\u09c7\u099f \u0995\u09bf\u09af\u09bc\u09b8\u09cd\u0995 \u0996\u09c1\u09b2\u09c1\u09a8\u0964", "j.cool": "\u098f\u0987\u09ae\u09be\u09a4\u09cd\u09b0 \u09a8\u09c7\u0993\u09af\u09bc\u09be \u09b9\u09af\u09bc\u09c7\u099b\u09c7"}};

Object.assign(TEXT.en, { "j.already": "Your attendance is already done", "j.done": "Attendance done today", "j.none": "Nobody yet", "j.info": "About", "j.close": "Close", "j.back": "Back", "j.online": "Online", "j.sPre": "Present", "j.sLate": "Late", "j.sLateAbs": "Very late", "j.sExit": "Left" });
Object.assign(TEXT.bn, { "j.already": "\u0986\u09aa\u09a8\u09be\u09b0 \u09b9\u09be\u099c\u09bf\u09b0\u09be \u0986\u0997\u09c7\u0987 \u09b9\u09af\u09bc\u09c7 \u0997\u09c7\u099b\u09c7", "j.done": "\u0986\u099c \u09b9\u09be\u099c\u09bf\u09b0\u09be \u09b9\u09af\u09bc\u09c7\u099b\u09c7", "j.none": "\u098f\u0996\u09a8\u09cb \u0995\u09c7\u0989 \u09a8\u09c7\u0987", "j.info": "\u09a4\u09a5\u09cd\u09af", "j.close": "\u09ac\u09a8\u09cd\u09a7", "j.back": "\u09ab\u09bf\u09b0\u09c7 \u09af\u09be\u09a8", "j.online": "\u0985\u09a8\u09b2\u09be\u0987\u09a8", "j.sPre": "\u0989\u09aa\u09b8\u09cd\u09a5\u09bf\u09a4", "j.sLate": "\u09a6\u09c7\u09b0\u09bf", "j.sLateAbs": "\u09b2\u09c7\u099f\u0020\u0985\u09cd\u09af\u09be\u09ac\u09b8\u09c7\u09a8\u09cd\u099f", "j.sExit": "\u09ac\u09c7\u09b0 \u09b9\u09af\u09bc\u09c7\u099b\u09c7" });

const ICON = {
    info: '<svg viewBox="0 0 24 24" aria-hidden="true"><circle cx="12" cy="12" r="9"/><path d="M12 11v6M12 7.5v.5"/></svg>',
    back: '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M15 5l-7 7 7 7"/></svg>',
    inT: '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M10 17l5-5-5-5M15 12H3M15 4h4v16h-4"/></svg>',
    outT: '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M14 17l5-5-5-5M19 12H7M9 4H5v16h4"/></svg>',
    card: '<svg viewBox="0 0 24 24" aria-hidden="true"><rect x="3" y="5" width="18" height="14" rx="2"/><path d="M7 10h4M7 14h7"/></svg>',
    cam: '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M4 7h3l2-2h6l2 2h3v12H4z"/><circle cx="12" cy="13" r="3.5"/></svg>',
    stop: '<svg viewBox="0 0 24 24" aria-hidden="true"><rect x="6" y="6" width="12" height="12" rx="2"/></svg>',
    gps: '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M12 21s7-6.2 7-11.5A7 7 0 0 0 5 9.5C5 14.8 12 21 12 21z"/><circle cx="12" cy="9.5" r="2.5"/></svg>',
    net: '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M2 9a15 15 0 0 1 20 0M5.5 12.5a10 10 0 0 1 13 0M9 16a5 5 0 0 1 6 0M12 19.5h.01"/></svg>',
    sync: '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M20 12a8 8 0 0 1-14 5.3M4 12a8 8 0 0 1 14-5.3M18 3v4h-4M6 21v-4h4"/></svg>',
    voice: '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M4 9.5v5h3.5L12 18.5v-13L7.5 9.5H4z"/><path d="M15.5 9a4.2 4.2 0 0 1 0 6M18 6.5a8 8 0 0 1 0 11"/></svg>',
    mute: '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M4 9.5v5h3.5L12 18.5v-13L7.5 9.5H4z"/><path d="M15.5 9.5l5 5M20.5 9.5l-5 5"/></svg>',
    ok: '<svg viewBox="0 0 64 64" aria-hidden="true"><path d="M17 33l10 10 20-22"/></svg>',
    bad: '<svg viewBox="0 0 64 64" aria-hidden="true"><path d="M20 20l24 24M44 20L20 44"/></svg>',
    warn: '<svg viewBox="0 0 64 64" aria-hidden="true"><path d="M32 16v20M32 46v.5"/></svg>'
};

const esc = s => String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
const sleep = ms => new Promise(r => setTimeout(r, ms));

function haversine(lat1, lon1, lat2, lon2) {
    const rad = x => x * Math.PI / 180;
    const dLat = rad(lat2 - lat1), dLon = rad(lon2 - lon1);
    const a = Math.sin(dLat / 2) ** 2 + Math.cos(rad(lat1)) * Math.cos(rad(lat2)) * Math.sin(dLon / 2) ** 2;
    return 6371000 * 2 * Math.atan2(Math.sqrt(a), Math.sqrt(1 - a));
}

/** 12-hour clock of a Date, e.g. 9:05 AM. */
function clock12(d) {
    let h = d.getHours(); const m = String(d.getMinutes()).padStart(2, '0');
    const ap = h >= 12 ? 'PM' : 'AM'; h = h % 12 || 12;
    return `${h}:${m} ${ap}`;
}

/** Parses SKQ1.{S|T}.{id}.{version}.{sig}; null when it is not one of our cards. */
export function parseCard(text) {
    const parts = String(text || '').trim().toUpperCase().split('.');
    if (parts.length !== 5 || parts[0] !== 'SKQ1' || (parts[1] !== 'S' && parts[1] !== 'T')) return null;
    const id = parseInt(parts[2], 10);
    if (!(id > 0)) return null;
    return { t: parts[1], id, token: parts.join('.') };
}

let jsqrLoading = null;
const jsQrFn = () => (typeof window.jsQR === 'function' ? window.jsQR : window.jsQR && window.jsQR.default) || null;
function loadJsQr() {
    if (jsQrFn()) return Promise.resolve(jsQrFn());
    if (!jsqrLoading) jsqrLoading = new Promise((resolve, reject) => {
        const s = document.createElement('script');
        s.src = new URL('./jsQR.js?v=1.4.0', import.meta.url).href;
        s.onload = () => jsQrFn() ? resolve(jsQrFn()) : reject(new Error('jsQR'));
        s.onerror = () => reject(new Error('jsQR'));
        document.head.appendChild(s);
    });
    return jsqrLoading;
}

function openDb(name) {
    return new Promise((resolve, reject) => {
        const req = indexedDB.open(name, 1);
        req.onupgradeneeded = () => {
            req.result.createObjectStore('queue', { keyPath: 'id' });
            req.result.createObjectStore('kv');
        };
        req.onsuccess = () => resolve(req.result);
        req.onerror = () => reject(req.error);
    });
}

/**
 * opts: { mode: 'page' | 'kiosk', lang: 'bn' | 'en', send(body) -> Promise<{ status, json }>, roster() -> Promise<{ status, json }>,
 *         neural?: kiosk-neural instance, speakLine?(text, lang, warm) -> Promise<{ status, b64, fallback }> (page: the school's voice),
 *         recent?() -> Promise<{ status, json }> (today's attendance with photos), about?: { title, body }, onBack?(), onAuth?() }
 * status: 0 = no connection, 401 = refused, 429 / 5xx = server busy (all three keep the punch in the queue).
 */
export async function mount(root, opts) {
    const lang = opts.lang === 'en' ? 'en' : 'bn';
    const T = (key, ...args) => {
        let s = (TEXT[lang] && TEXT[lang][key]) || TEXT.en[key] || key;
        args.forEach((a, i) => { s = s.replace('{' + i + '}', a); });
        return s;
    };
    const st = {
        running: false, timer: 0, syncTimer: 0, fix: null, stopGps: null, detector: null, canvas: document.createElement('canvas'),
        cfg: null, people: new Map(), cooldown: new Map(), unknownAt: new Map(), lastOk: new Map(), busy: false, flushing: false, queue: 0,
        recent: [], photos: new Map(), resultTimer: 0, recentTimer: 0, recentTick: 0, db: null, disposed: false, audio: null
    };
    const dbName = 'qr-scan-' + (opts.mode === 'kiosk' ? 'kiosk' : 'page');
    try { st.db = await openDb(dbName); } catch { st.db = null; }
    const idb = (store, mode, fn) => new Promise((resolve, reject) => {
        if (!st.db) { resolve(store === 'queue' && mode === 'readonly' ? [] : undefined); return; }
        const tx = st.db.transaction(store, mode); const r = fn(tx.objectStore(store));
        tx.oncomplete = () => resolve(r && 'result' in r ? r.result : undefined); tx.onerror = () => reject(tx.error);
    });
    const qAll = () => idb('queue', 'readonly', s => s.getAll());
    const qPut = rec => idb('queue', 'readwrite', s => s.put(rec));
    const qDel = id => idb('queue', 'readwrite', s => s.delete(id));
    const kvGet = key => idb('kv', 'readonly', s => s.get(key));
    const kvPut = (key, value) => idb('kv', 'readwrite', s => s.put(value, key));

    // ---------------------------------------------------------------- sound + voice (the face kiosk's voice: the school's natural voice when chosen)
    function beep(kind) {
        try {
            st.audio = st.audio || new (window.AudioContext || window.webkitAudioContext)();
            const ctx = st.audio, o = ctx.createOscillator(), g = ctx.createGain();
            o.frequency.value = kind === 'ok' ? 880 : kind === 'dup' ? 660 : 220;
            g.gain.setValueAtTime(0.18, ctx.currentTime); g.gain.exponentialRampToValueAtTime(0.001, ctx.currentTime + 0.35);
            o.connect(g); g.connect(ctx.destination); o.start(); o.stop(ctx.currentTime + 0.36);
        } catch { /* no audio */ }
    }
    let neural = opts.neural || null;
    if (!neural && opts.speakLine) {
        neural = createNeural({
            fetchLine: async (text, l, warm) => {
                try {
                    const r = await opts.speakLine(text, l, !!warm);
                    if (r.status === 200 && r.b64 && !warm) {
                        const bin = atob(r.b64), bytes = new Uint8Array(bin.length);
                        for (let i = 0; i < bin.length; i++) bytes[i] = bin.charCodeAt(i);
                        return { status: 200, blob: new Blob([bytes], { type: 'audio/mpeg' }), fallback: !!r.fallback };
                    }
                    return { status: r.status || 0 };
                } catch { return { status: 0 }; }
            }
        });
    }
    // "already done" is said as "your attendance is already done" (with or without a schedule name)
    const tQr = (l, key, ...args) => (key === 'k.say.dup' || key === 'k.say.dupSch') ? ((TEXT[l] || TEXT.en)['j.already'] || TEXT.en['j.already']) : tIn(l, key, ...args);
    const voice = createVoice({ getLang: () => lang, tIn: tQr, storage: localStorage, neural, fallback: k => beep(k === 'bad' ? 'bad' : k === 'dup' ? 'dup' : 'ok') });
    function announce(kind, person, vopts) {
        if (voice.announce(kind, person, vopts)) return;
        if (!voice.cfg.muted) beep(kind === 'bad' ? 'bad' : kind === 'dup' ? 'dup' : 'ok');
    }

    // ---------------------------------------------------------------- markup
    const about = opts.about || { title: T('j.title'), body: T('j.hint') };
    root.classList.add('qrs');
    root.innerHTML = `
<div class="qrs-cam">
  <video playsinline muted autoplay></video>
  <div class="qrs-guide" aria-hidden="true"><b></b><b></b><b></b><b></b><i></i></div>
  <div class="qrs-top">
    ${opts.onBack ? `<button type="button" class="qrs-ib" data-a="back" title="${esc(T('j.back'))}" aria-label="${esc(T('j.back'))}">${ICON.back}</button>` : ''}
    <span class="qrs-chip" data-k="gps">${ICON.gps}<span></span></span>
    <span class="qrs-chip" data-k="net">${ICON.net}<span></span></span>
    <button type="button" class="qrs-chip" data-a="sync" data-k="queue" title="${esc(T('j.sync'))}">${ICON.sync}<span></span></button>
    <span class="qrs-sp"></span>
    <button type="button" class="qrs-ib" data-a="voice"></button>
    <button type="button" class="qrs-ib" data-a="info" title="${esc(T('j.info'))}" aria-label="${esc(T('j.info'))}">${ICON.info}</button>
  </div>
  <div class="qrs-res" data-k="res" hidden role="status" aria-live="polite">
    <span class="qrs-res-ph"></span>
    <div class="qrs-res-tx"><p class="qrs-res-t"></p><strong class="qrs-res-n"></strong><p class="qrs-res-i"></p><p class="qrs-res-m"></p></div>
    <span class="qrs-res-ic"></span>
  </div>
  <div class="qrs-big" data-k="big" aria-hidden="true"></div>
  <div class="qrs-hero" data-k="hero" hidden aria-hidden="true"></div>
  <p class="qrs-msg" data-k="msg" hidden></p>
  <p class="qrs-hint">${esc(T('j.hint'))}</p>
  <button type="button" class="qrs-go" data-a="toggle"></button>
</div>
<section class="qrs-done">
  <h3 class="qrs-rh">${ICON.ok}<span>${esc(T('j.done'))}</span><b data-k="count">0</b></h3>
  <div class="qrs-belt" data-k="belt"><div class="qrs-track" data-k="track"></div></div>
</section>
<div class="qrs-pop" data-k="pop" hidden>
  <div class="qrs-pop-card" role="dialog" aria-modal="true">
    <h2>${esc(about.title)}</h2>
    <p>${esc(about.body)}</p>
    ${about.extra ? `<p class="qrs-pop-x">${esc(about.extra)}</p>` : ''}
    <button type="button" class="qrs-ib" data-a="close">${esc(T('j.close'))}</button>
  </div>
</div>`;
    // looked up once, right after the markup: the gate tablet page (qr-kiosk-layout.js) moves some pieces (chips, buttons, result, heading) out of
    // this root into its landscape layout, so a later root.querySelector would no longer find them
    const byKey = new Map(), byAct = new Map();
    root.querySelectorAll('[data-k]').forEach(e => byKey.set(e.dataset.k, e));
    root.querySelectorAll('[data-a]').forEach(e => byAct.set(e.dataset.a, e));
    const $ = k => byKey.get(k) || null;
    const btn = a => byAct.get(a) || null;
    const video = root.querySelector('video');

    function chip(k, text, tone, show = true, title = '') {
        const el = $(k); el.hidden = !show;
        el.classList.remove('is-ok', 'is-warn', 'is-bad'); if (tone) el.classList.add('is-' + tone);
        el.querySelector('span').textContent = text;
        el.title = title || text;
    }
    function message(text, tone) {
        const el = $('msg'); el.hidden = !text; el.textContent = text || ''; el.className = 'qrs-msg' + (tone ? ' is-' + tone : '');
    }
    function updateVoiceBtn() {
        const on = voice.cfg.on && !voice.cfg.muted;
        const b = btn('voice'); b.innerHTML = on ? ICON.voice : ICON.mute;
        b.title = T(on ? 'j.voiceOn' : 'j.voiceOff'); b.setAttribute('aria-label', b.title); b.classList.toggle('is-off', !on);
    }
    function updateToggle() {
        btn('toggle').innerHTML = (st.running ? ICON.stop : ICON.cam) + `<span>${esc(T(st.running ? 'j.stop' : 'j.start'))}</span>`;
        btn('toggle').classList.toggle('is-on', st.running);
        root.classList.toggle('is-running', st.running);
    }
    function updateNet() { chip('net', navigator.onLine ? T('j.online') : T('j.net'), navigator.onLine ? 'ok' : 'bad'); }
    function updateQueue() { chip('queue', String(st.queue), st.queue > 0 ? 'warn' : '', true, T('j.queue', st.queue) + ' \u00b7 ' + T('j.sync')); }
    function gpsState() {
        const cfg = st.cfg;
        if (!st.fix || Date.now() - st.fix.timestamp > GPS_STALE_MS) return { ok: false, text: T('j.gpsWait'), short: '\u2026', tone: 'warn' };
        if (!cfg || cfg.latitude == null) return { ok: true, text: T('j.gps'), short: T('j.gps'), tone: 'warn' };
        const d = haversine(st.fix.latitude, st.fix.longitude, cfg.latitude, cfg.longitude);
        const inside = d - Math.min(30, st.fix.accuracy || 0) <= (cfg.radiusMeters || 50);
        return { ok: true, inside, text: (inside ? T('j.gpsOk') : T('j.gpsOut')) + ` (${Math.round(d)} m)`, short: `${Math.round(d)} m`, tone: inside ? 'ok' : 'bad' };
    }
    function updateGps() { const g = gpsState(); chip('gps', g.short, g.tone, true, g.text); }

    const initials = name => (String(name || '?').trim().split(/\s+/).slice(0, 2).map(w => w[0]).join('') || '?').toUpperCase();
    const photoOf = person => person ? st.photos.get(person.t + ':' + person.id) || '' : '';
    function avatar(person) {
        const url = photoOf(person);
        return url ? `<img alt="" src="${esc(url)}">` : `<span>${esc(initials(person && person.name))}</span>`;
    }

    /** tone: ok (saved) | dup (already done) | warn | bad */
    function showResult(tone, title, person, info, msg) {
        clearTimeout(st.resultTimer);
        const el = $('res'); el.hidden = false; el.className = 'qrs-res is-' + tone;
        el.querySelector('.qrs-res-ph').innerHTML = person ? avatar(person) : ICON.card;
        el.querySelector('.qrs-res-ic').innerHTML = tone === 'ok' || tone === 'dup' ? ICON.ok : tone === 'bad' ? ICON.bad : ICON.warn;
        el.querySelector('.qrs-res-t').textContent = title;
        el.querySelector('.qrs-res-n').textContent = person ? person.name || ('#' + person.id) : '';
        el.querySelector('.qrs-res-i').textContent = info || '';
        el.querySelector('.qrs-res-m').textContent = msg || '';
        const big = $('big');
        big.className = 'qrs-big'; big.innerHTML = '';
        if (tone === 'ok' || tone === 'dup') {
            big.innerHTML = '<svg viewBox="0 0 120 120"><circle cx="60" cy="60" r="52"/><path d="M36 62l16 16 32-36"/></svg>';
            void big.offsetWidth; big.classList.add('is-show', 'is-' + tone);
        }
        root.classList.remove('flash-ok', 'flash-bad', 'flash-warn', 'flash-dup'); void root.offsetWidth; root.classList.add('flash-' + tone);
        st.resultTimer = setTimeout(() => { el.hidden = true; big.className = 'qrs-big'; const hero = $('hero'); if (hero) { hero.hidden = true; hero.innerHTML = ''; } restoreHint(); }, RESULT_MS);
        // the person's real photo: asked once per person, then kept (initials meanwhile / when there is none)
        if (person && opts.photo && !photoOf(person) && navigator.onLine) {
            const key = person.t + ':' + person.id;
            if (!st.photoAsked) st.photoAsked = new Set();
            if (!st.photoAsked.has(key)) {
                st.photoAsked.add(key);
                opts.photo(person.t, person.id).then(url => {
                    if (!url) return;
                    st.photos.set(key, url);
                    if (!el.hidden && el.dataset.key === key) el.querySelector('.qrs-res-ph').innerHTML = avatar(person);
                    const hero = $('hero'); if (hero && !hero.hidden && hero.dataset.key === key) hero.querySelector('.qrs-hero-ph').innerHTML = heroPhoto(person) + hero.querySelector('.qrs-hero-bd').outerHTML;
                    renderRecent();
                }, () => st.photoAsked.delete(key));
            }
        }
        el.dataset.key = person ? person.t + ':' + person.id : '';
        showHero(tone, title, person, info, msg);
    }

    // landscape gate display: the scanned person's photo big over the whole camera panel (the photo is what should be noticed), the status badge on it,
    // title / name / class-roll / schedule and time below it; large initials on a coloured ground when there is no photo. Hidden outside landscape by CSS.
    const LANDSCAPE = matchMedia('(orientation: landscape) and (min-aspect-ratio: 5/4) and (min-width: 560px)');
    function heroPhoto(person) {
        const url = photoOf(person);
        return url ? `<img class="qrs-hero-bg" alt="" src="${esc(url)}"><img alt="" src="${esc(url)}">` : `<span class="qrs-hero-ini">${esc(initials(person && person.name))}</span>`;
    }
    function showHero(tone, title, person, info, msg) {
        const hero = $('hero');
        if (!hero) return;
        if (!person || !document.body.classList.contains('qrk') || !LANDSCAPE.matches) { hero.hidden = true; hero.innerHTML = ''; restoreHint(); return; }
        const icon = tone === 'ok' || tone === 'dup' ? ICON.ok : tone === 'bad' ? ICON.bad : ICON.warn;
        hero.className = 'qrs-hero is-' + tone;
        hero.innerHTML = `<div class="qrs-hero-ph">${heroPhoto(person)}<span class="qrs-hero-bd">${icon}</span></div>`
            + `<div class="qrs-hero-tx"><p class="qrs-hero-t">${esc(title)}</p><strong class="qrs-hero-n">${esc(person.name || ('#' + person.id))}</strong>`
            + `<p class="qrs-hero-l">${info ? `<span>${esc(info)}</span>` : ''}${info && msg ? '<i>\u00b7</i>' : ''}${msg ? `<span>${esc(msg)}</span>` : ''}</p></div>`;
        hero.dataset.key = person.t + ':' + person.id;
        hero.hidden = false;
        // the right prompt bar stays visible and shows the short status (icon + title) while the big photo is up
        const hint = root.querySelector('.qrs-hint') || document.querySelector('.qrs-hint');
        if (hint) {
            if (hintNormal === null) hintNormal = hint.innerHTML;
            hint.innerHTML = `<span class="qrs-hint-st is-${tone}">${icon}</span><span>${esc(title)}</span>`;
            hint.classList.add('is-status');
        }
    }
    let hintNormal = null;
    function restoreHint() {
        const hint = root.querySelector('.qrs-hint') || document.querySelector('.qrs-hint');
        if (hint && hintNormal !== null) { hint.innerHTML = hintNormal; hint.classList.remove('is-status'); }
    }

    // ---------------------------------------------------------------- "attendance done today" slider
    const TAG = { Pre: ['ok', 'j.sPre'], Late: ['warn', 'j.sLate'], 'Late Abs': ['bad', 'j.sLateAbs'], Exit: ['exit', 'j.sExit'], Queued: ['warn', 'j.queued'] };
    function renderRecent() {
        const list = st.recent;
        $('count').textContent = String(list.length);
        const track = $('track'), belt = $('belt');
        if (!list.length) { track.innerHTML = `<p class="qrs-empty">${esc(T('j.none'))}</p>`; belt.classList.remove('is-moving'); return; }
        const card = x => {
            const [cls, key] = TAG[x.state] || TAG.Pre;
            return `<div class="qrs-rc is-${cls}${x.fresh ? ' is-fresh' : ''}" title="${esc(x.name + (x.info ? ' \u00b7 ' + x.info : ''))}">
<div class="qrs-rc-top"><em class="qrs-rc-st">${esc(T(key))}</em><i>${esc(x.sch || '')}</i></div>
<span class="qrs-rc-ph">${avatar(x)}</span><b>${esc(x.name || '#' + x.id)}</b><small>${esc(x.info || '')}</small>
<div class="qrs-rc-bot"><span title="In">${ICON.inT}${esc(x.inT || '--')}</span><span title="Out">${ICON.outT}${esc(x.outT || '--')}</span></div></div>`;
        };
        const html = list.map(card).join('');
        track.innerHTML = html;
        // more cards than fit: the belt moves by itself (like the face kiosk), so the page never scrolls inside
        requestAnimationFrame(() => {
            const moving = track.scrollWidth > belt.clientWidth + 4;
            belt.classList.toggle('is-moving', moving);
            if (moving) {
                track.innerHTML = html + html.replace(/class="qrs-rc /g, 'aria-hidden="true" class="qrs-rc ');
                track.style.setProperty('--belt-s', Math.max(12, list.length * 3) + 's');
            }
        });
    }
    const hm12 = time => { const m = /(\d{2}):(\d{2})/.exec(time || ''); if (!m) return ''; const d = new Date(); d.setHours(+m[1], +m[2], 0, 0); return clock12(d); };
    async function loadRecent() {
        if (!opts.recent || !navigator.onLine || st.disposed) return;
        let r;
        try { r = await opts.recent(); } catch { return; }
        if (!r || r.status !== 200 || !r.json || r.json.error) return;
        for (const [k, v] of Object.entries(r.json.photos || {})) st.photos.set(k, v);
        const fresh = new Set(st.recent.filter(x => x.fresh).map(x => x.t + ':' + x.id));
        const items = (r.json.items || []).map(i => ({ t: i.t, id: i.id, name: i.name, info: i.info || '', state: i.state || 'Pre', hm: hm12(i.time), sch: i.schName || '', inT: hm12(i.in), outT: hm12(i.out), ts: Date.parse(i.time) || 0, fresh: fresh.has(i.t + ':' + i.id) }));
        const local = st.recent.filter(x => x.local && !items.some(i => i.t === x.t && i.id === x.id));
        st.recent = [...local, ...items].slice(0, RECENT_MAX);
        renderRecent();
    }
    function scheduleRecent() { clearTimeout(st.recentTimer); st.recentTimer = setTimeout(loadRecent, 1500); }
    function addRecent(person, state, sch) {
        if (!person) return;
        const old = st.recent.find(r => r.t === person.t && r.id === person.id);
        const now = clock12(new Date());
        const x = { t: person.t, id: person.id, name: person.name || '', info: person.info || '', state, hm: now, ts: Date.now(), fresh: true, local: true,
            sch: sch || (old && old.sch) || '', inT: state === 'Exit' ? ((old && old.inT) || '') : now, outT: state === 'Exit' ? now : '' };
        st.recent = [x, ...st.recent.filter(r => !(r.t === x.t && r.id === x.id))].slice(0, RECENT_MAX);
        renderRecent();
        if (state !== 'Queued') scheduleRecent();
    }

    // ---------------------------------------------------------------- roster (names offline)
    async function loadRoster() {
        let data = null;
        try {
            const r = await opts.roster();
            if (r.status === 401) { opts.onAuth?.(); message(T('j.revoked'), 'bad'); }
            if (r.status === 200 && r.json && !r.json.error) { data = r.json; kvPut('roster', data).catch(() => { }); }
        } catch { /* offline */ }
        if (!data) { try { data = await kvGet('roster'); } catch { data = null; } }
        if (!data) return;
        st.cfg = data;
        if (neural && !opts.neural) neural.configure({ provider: data.voiceProvider || '', tag: data.voiceTag || '', warm: false });
        st.people.clear();
        for (const p of data.people || []) st.people.set(p.userType + ':' + p.personID, { t: p.userType, id: p.personID, name: p.name, info: p.info, code: p.code });
        if (!data.enabled) message(T('j.off'), 'bad');
        else if (data.latitude == null) message(T('j.noGeo'), 'bad');
        else message('');
    }

    // ---------------------------------------------------------------- queue
    async function sendOne(rec) {
        const body = {
            clientPunchId: rec.id, qrToken: rec.token, userType: rec.t, personID: rec.pid, image: rec.image,
            capturedAt: rec.capturedAt, sentAt: new Date().toISOString(),
            latitude: rec.lat, longitude: rec.lon, accuracyM: rec.acc, mockLocation: rec.mock, constantFix: rec.constant
        };
        let r;
        try { r = await opts.send(body); } catch { r = { status: 0 }; }
        if (r.status === 401) { opts.onAuth?.(); return { kind: 'auth' }; }
        if (!r.status || r.status === 429 || r.status >= 500) return { kind: 'retry' };
        await qDel(rec.id);
        st.queue = Math.max(0, st.queue - 1); updateQueue();
        return { kind: 'done', result: r.json || { outcome: 'Rejected' } };
    }
    async function flush() {
        if (st.flushing || !navigator.onLine) return;
        st.flushing = true;
        try {
            const items = ((await qAll()) || []).sort((a, b) => a.capturedAt.localeCompare(b.capturedAt));
            st.queue = items.length; updateQueue();
            for (const rec of items) {
                if (Date.now() - Date.parse(rec.capturedAt) > MAX_QUEUE_AGE_MS) { await qDel(rec.id); st.queue--; continue; }
                const o = await sendOne(rec);
                if (o.kind !== 'done') break;
                const person = st.people.get(rec.t + ':' + rec.pid) || { t: rec.t, id: rec.pid, name: rec.name };
                const r = o.result;
                st.recent = st.recent.filter(x => !(x.state === 'Queued' && x.t === rec.t && x.id === rec.pid));
                if (r.outcome === 'Applied') addRecent(person, r.reason === 'Exit' ? 'Exit' : (r.attendance || 'Pre'));
                else renderRecent();
            }
        } finally {
            st.flushing = false; updateQueue(); scheduleRecent();
        }
    }

    // ---------------------------------------------------------------- one card
    async function onCard(text) {
        const card = parseCard(text);
        const now = Date.now();
        if (!card) {
            if (now - (st.unknownAt.get(text) || 0) > UNKNOWN_REPEAT_MS) {
                st.unknownAt.set(text, now);
                showResult('bad', T('j.unknown'), null, '', ''); announce('bad', null);
            }
            return;
        }
        const key = card.t + ':' + card.id;
        const person = st.people.get(key) || { t: card.t, id: card.id, name: '', info: '' };
        const until = st.cooldown.get(key) || 0;
        if (now < until) {
            if (now - (st.lastOk.get(key) || 0) < SAME_CARD_QUIET_MS) return;
            if (now - (st.unknownAt.get(key) || 0) > UNKNOWN_REPEAT_MS) { st.unknownAt.set(key, now); showResult('dup', T('j.already'), person, person.info, ''); announce('dup', person); }
            return;
        }
        if (st.cfg && !st.cfg.enabled) { showResult('bad', T('j.bad'), person, person.info, T('j.off')); announce('bad', person); return; }
        const g = gpsState();
        if (!g.ok) { showResult('warn', T('j.bad'), person, person.info, T('j.gpsWait')); return; }
        const coolMs = Math.max(20000, ((st.cfg && st.cfg.cooldownMinutes) || 0) * 60000);
        st.cooldown.set(key, now + coolMs);
        const vw = video.videoWidth || 640, vh = video.videoHeight || 480, side = Math.min(vw, vh) * 0.9;
        let image = null;
        try { image = core.proofJpeg(video, { x: (vw - side) / 2, y: (vh - side) / 2, width: side, height: side }); } catch { image = null; }
        const rec = {
            id: core.newGuid(), token: card.token, t: card.t, pid: card.id, name: person.name, image,
            capturedAt: new Date().toISOString(), lat: st.fix.latitude, lon: st.fix.longitude, acc: st.fix.accuracy,
            mock: core.nativeMockLocation(), constant: st.fix.constantFix === true
        };
        await qPut(rec); st.queue++; updateQueue();
        const o = await sendOne(rec);
        if (o.kind === 'done') {
            const r = o.result;
            if (r.name && !person.name) person.name = r.name;
            const vopts = { schedule: r.scheduleName || '', exit: r.reason === 'Exit', state: r.attendance };
            const time = r.time ? r.time : '';
            if (r.outcome === 'Applied') {
                const onTime = r.reason === 'Exit' || r.attendance === 'Pre';
                const title = r.reason === 'Exit' ? T('j.exit') : onTime ? T('j.ok') : T('j.late');
                st.lastOk.set(key, Date.now());
                showResult('ok', title, person, person.info, (r.scheduleName ? r.scheduleName + ' \u00b7 ' : '') + clock12(new Date()));
                announce(onTime ? 'ok' : 'late', person, vopts);
                addRecent(person, r.reason === 'Exit' ? 'Exit' : (r.attendance || 'Pre'), r.scheduleName || '');
            } else if (r.outcome === 'Duplicate') {
                // already present today, or scanned again within the cool-down: not an error
                st.lastOk.set(key, Date.now());
                showResult('dup', T('j.already'), person, person.info, time);
                announce('dup', person);
            } else {
                st.cooldown.set(key, now + 6000);
                showResult('bad', T('j.bad'), person, person.info, r.message || '');
                announce('bad', person);
            }
        } else if (o.kind === 'auth') {
            showResult('bad', T('j.bad'), person, person.info, T('j.revoked'));
        } else {
            st.lastOk.set(key, Date.now());
            showResult('ok', T('j.queued'), person, person.info, clock12(new Date()));
            announce('ok', person);
            addRecent(person, 'Queued');
        }
    }

    // ---------------------------------------------------------------- camera loop
    async function decodeFrame() {
        if (!video.videoWidth) return null;
        if (st.detector) {
            const codes = await st.detector.detect(video);
            return codes && codes.length ? codes[0].rawValue : null;
        }
        const jsQR = await loadJsQr();
        const scale = Math.min(1, 640 / video.videoWidth);
        const w = Math.round(video.videoWidth * scale), h = Math.round(video.videoHeight * scale);
        st.canvas.width = w; st.canvas.height = h;
        const ctx = st.canvas.getContext('2d', { willReadFrequently: true });
        ctx.drawImage(video, 0, 0, w, h);
        const found = jsQR(ctx.getImageData(0, 0, w, h).data, w, h, { inversionAttempts: 'dontInvert' });
        return found ? found.data : null;
    }
    async function loop() {
        if (!st.running) return;
        if (!st.busy) {
            st.busy = true;
            try {
                const text = await decodeFrame();
                if (text) await onCard(text);
            } catch { /* one bad frame */ }
            st.busy = false;
        }
        st.timer = setTimeout(loop, SCAN_EVERY_MS);
    }

    async function start() {
        if (st.running) return;
        voice.unlock();
        message('');
        try {
            if ('BarcodeDetector' in window) {
                try {
                    const formats = await window.BarcodeDetector.getSupportedFormats();
                    if (formats.includes('qr_code')) st.detector = new window.BarcodeDetector({ formats: ['qr_code'] });
                } catch { st.detector = null; }
            }
            if (!st.detector) await loadJsQr();
            await core.startCamera(video, 'environment');
        } catch {
            message(T('j.camErr'), 'bad');
            return;
        }
        if (navigator.geolocation) {
            st.stopGps = core.watchPosition(fix => { st.fix = fix; updateGps(); }, () => { chip('gps', T('j.gpsErr'), 'bad'); });
        } else chip('gps', T('j.gpsErr'), 'bad');
        st.running = true; updateToggle();
        loop();
    }
    function stop() {
        st.running = false; clearTimeout(st.timer);
        try { core.stopCamera(video); } catch { /* ignore */ }
        if (st.stopGps) { st.stopGps(); st.stopGps = null; }
        updateToggle();
    }

    btn('toggle').addEventListener('click', () => (st.running ? stop() : start()));
    btn('sync').addEventListener('click', () => { flush(); loadRecent(); });
    btn('info').addEventListener('click', () => { $('pop').hidden = false; });
    btn('close').addEventListener('click', () => { $('pop').hidden = true; });
    $('pop').addEventListener('click', e => { if (e.target === $('pop')) $('pop').hidden = true; });
    if (opts.onBack) btn('back').addEventListener('click', () => opts.onBack());
    btn('voice').addEventListener('click', () => { const on = !(voice.cfg.on && !voice.cfg.muted); voice.setMuted(!on); voice.setOn(on); voice.unlock(); updateVoiceBtn(); });
    const onOnline = () => { updateNet(); loadRoster().then(flush).then(loadRecent); };
    const onOffline = () => updateNet();
    window.addEventListener('online', onOnline);
    window.addEventListener('offline', onOffline);
    const gpsTick = setInterval(updateGps, 10000);

    updateToggle(); updateVoiceBtn(); updateNet(); chip('gps', '\u2026', 'warn', true, T('j.gpsWait')); renderRecent();
    try { st.queue = ((await qAll()) || []).length; } catch { st.queue = 0; }
    updateQueue();
    await loadRoster();
    flush();
    st.syncTimer = setInterval(() => { flush(); }, SYNC_MS);
    loadRecent();
    st.recentTick = setInterval(loadRecent, RECENT_EVERY_MS);

    return {
        start, stop, flush,
        dispose() {
            st.disposed = true; stop(); clearInterval(st.syncTimer); clearInterval(gpsTick); clearInterval(st.recentTick); clearTimeout(st.recentTimer);
            window.removeEventListener('online', onOnline); window.removeEventListener('offline', onOffline);
            try { voice.stop(); } catch { /* ignore */ }
        }
    };
}

// ---------------------------------------------------------------- Blazor page bridge (/attendance/qr-scan)
const pages = new Map();
export async function mountPage(root, dotnet, lang, about) {
    document.body.classList.add('qrs-full');        // no app header / notice line on this page: the scanner gets the screen
    const ctl = await mount(root, {
        mode: 'page', lang, about,
        onBack: () => { if (history.length > 1) history.back(); else location.href = './dashboard'; },
        speakLine: async (text, l, warm) => JSON.parse(await dotnet.invokeMethodAsync('Speak', text, l, !!warm)),
        recent: async () => JSON.parse(await dotnet.invokeMethodAsync('Recent')),
        photo: async (t, id) => await dotnet.invokeMethodAsync('Photo', t, id),
        send: async body => JSON.parse(await dotnet.invokeMethodAsync('Send', JSON.stringify(body))),
        roster: async () => JSON.parse(await dotnet.invokeMethodAsync('Roster'))
    });
    pages.set(root, ctl);
}
export function unmountPage(root) {
    const ctl = pages.get(root);
    if (ctl) { ctl.dispose(); pages.delete(root); }
    if (!pages.size) document.body.classList.remove('qrs-full');
}