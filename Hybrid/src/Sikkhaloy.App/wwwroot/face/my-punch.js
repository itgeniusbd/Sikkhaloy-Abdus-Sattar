// Teacher's own phone punch: camera + GPS + (optional) blink/turn check. Needs BOTH a face match and a GPS fix inside the school area.
// The server repeats every check (distance, face distance, clock), so this file only guides the person and gathers proof.
//
// One tap on the page runs: prepare() (permissions, GPS, camera, face model) -> capture() (look, match, liveness) -> the page sends it.

import * as core from './face-core.js?v=4';

const S = { video: null, cfg: null, fix: null, stopGps: null, cancelled: false, ref: null, last: '' };

function rad(x) { return x * Math.PI / 180; }

function haversine(lat1, lon1, lat2, lon2) {
    const dLat = rad(lat2 - lat1), dLon = rad(lon2 - lon1);
    const a = Math.sin(dLat / 2) ** 2 + Math.cos(rad(lat1)) * Math.cos(rad(lat2)) * Math.sin(dLon / 2) ** 2;
    return 6371000 * 2 * Math.atan2(Math.sqrt(a), Math.sqrt(1 - a));
}

function gpsState(fix) {
    const cfg = S.cfg;
    const distance = Math.round(haversine(fix.latitude, fix.longitude, cfg.latitude, cfg.longitude));
    const benefit = Math.min(30, Math.max(0, fix.accuracy || 0));
    return {
        distance,
        accuracy: Math.round(fix.accuracy || 0),
        inside: distance - benefit <= cfg.radius,
        poor: (fix.accuracy || 0) > 150
    };
}

// Texts come from the page (cfg.t) so they follow the app language.
function T(key) { return (S.cfg && S.cfg.t && S.cfg.t[key]) || ''; }

function say(kind, ...args) {
    if (S.ref) S.ref.invokeMethodAsync(kind, ...args).catch(() => { });
}

const sleep = ms => new Promise(r => setTimeout(r, ms));

/** What went wrong with the camera, as a short code the page turns into step-by-step help. */
function cameraError(e) {
    const name = e && e.name;
    if (e && e.message === 'closed') return 'closed';
    if (name === 'NotAllowedError' || name === 'SecurityError' || name === 'PermissionDeniedError') return 'camera-denied';
    if (name === 'NotFoundError' || name === 'DevicesNotFoundError' || name === 'OverconstrainedError') return 'camera-none';
    if (name === 'NotReadableError' || name === 'TrackStartError' || name === 'AbortError') return 'camera-busy';
    return 'camera-unsupported';
}

/** First GPS fix of the watch (the watch keeps running). Rejects with 'gps-denied' | 'gps-lost' | 'gps-unsupported'. */
function firstFix() {
    return new Promise((resolve, reject) => {
        if (!navigator.geolocation) { reject('gps-unsupported'); return; }
        let done = false;
        const timer = setTimeout(() => { if (!done) { done = true; reject('gps-lost'); } }, 60000);
        S.stopGps = core.watchPosition(
            fix => {
                S.fix = fix;
                if (!done) { done = true; clearTimeout(timer); resolve(fix); }
            },
            err => {
                if (!done) { done = true; clearTimeout(timer); reject(err && err.code === 1 ? 'gps-denied' : 'gps-lost'); }
            });
    });
}

/**
 * Asks for camera and location together, finds the GPS fix, starts the camera and loads the face model.
 * Returns { ok:true, distance, accuracy, inside, poor } or { ok:false, error } where error is
 * camera-denied | camera-none | camera-busy | camera-unsupported | gps-denied | gps-lost | gps-unsupported | lib | closed.
 * cfg = { latitude, longitude, radius, liveness, mode, maxDistance, proofSkipScore, proofSamplePercent, descriptors[], lang, t{} }.
 */
export async function prepare(video, cfg, ref) {
    close();
    core.setLang(cfg.lang);
    S.video = video; S.cfg = cfg; S.ref = ref; S.cancelled = false; S.fix = null; S.last = '';

    if (!navigator.mediaDevices || !navigator.mediaDevices.getUserMedia) return { ok: false, error: 'camera-unsupported' };

    say('OnStep', 'gps');
    // both permission questions are asked now, one after the other, before anything else happens
    const gpsP = firstFix().then(fix => ({ fix }), error => ({ error }));
    const camP = core.startCamera(video, 'user').then(() => ({}), e => ({ error: cameraError(e) }));
    const libP = core.loadLib().then(() => ({}), () => ({ error: 'lib' }));   // the face model loads while the person answers the questions
    const [gps, cam] = await Promise.all([gpsP, camP]);
    if (S.cancelled || S.video !== video) {   // cancelled while the phone was still asking: switch everything off
        try { core.stopCamera(video); } catch { }
        if (S.stopGps) { try { S.stopGps(); } catch { } S.stopGps = null; }
        return { ok: false, error: 'closed' };
    }
    if (cam.error) { close(); return { ok: false, error: cam.error }; }
    if (gps.error) { close(); return { ok: false, error: gps.error }; }

    say('OnHint', T('model'), '');
    const lib = await libP;
    if (lib.error) { close(); return { ok: false, error: lib.error }; }
    if (S.cancelled) return { ok: false, error: 'closed' };

    // a first fix is often rough: if it says "outside", give the phone a few seconds to settle before judging
    let state = gpsState(S.fix);
    for (let i = 0; i < 20 && !state.inside && state.accuracy > 40 && !S.cancelled; i++) {
        await sleep(300);
        state = gpsState(S.fix);
    }
    return { ok: true, distance: state.distance, accuracy: state.accuracy, inside: state.inside, poor: state.poor };
}

export function close() {
    S.cancelled = true;
    if (S.stopGps) { try { S.stopGps(); } catch { } S.stopGps = null; }
    if (S.video) { try { core.stopCamera(S.video); } catch { } }
    S.video = null; S.ref = null;
}

export function cancel() { S.cancelled = true; }

/** Average brightness (0-255) of the camera picture; about 55 or less is "too dark to see a face". */
function brightness(video) {
    try {
        const c = document.createElement('canvas');
        c.width = 32; c.height = 24;
        const g = c.getContext('2d', { willReadFrequently: true });
        g.drawImage(video, 0, 0, 32, 24);
        const d = g.getImageData(0, 0, 32, 24).data;
        let sum = 0;
        for (let i = 0; i < d.length; i += 4) sum += d[i] * 0.299 + d[i + 1] * 0.587 + d[i + 2] * 0.114;
        return sum / (d.length / 4);
    } catch { return 255; }
}

/**
 * Looks at the camera until it has one clear, matching, live face - then returns the proof.
 * { ok:false, reason } on timeout / cancel; for a timeout, `why` says what was wrong most of the time:
 * noface | dark | many | close | nomatch | liveness.  Never decides attendance: the server does.
 */
export async function capture() {
    const { video, cfg } = S;
    if (!video || !cfg) return { ok: false, reason: 'closed' };
    S.cancelled = false;
    say('OnStep', 'face');
    const mine = (cfg.descriptors || []).map(core.base64ToDescriptor);
    const liveness = cfg.liveness ? core.createLiveness(cfg.mode === 'Turn' ? 'Turn' : 'Blink') : null;
    const started = Date.now();
    let stable = 0, lastHint = '', noFace = 0, why = 'noface';
    // tone: what the ring on the page shows (the reason of a problem, or 'hold' while the picture is being taken)
    const hint = (text, reason, tone) => {
        if (reason) why = reason;
        if (text !== lastHint) { lastHint = text; say('OnHint', text, reason || tone || ''); }
    };

    while (!S.cancelled && Date.now() - started < 30000) {
        const faces = await core.detectAll(video);
        if (faces.length === 0) {
            stable = 0; noFace++;
            if (noFace >= 2 && brightness(video) < 55) hint(T('dark'), 'dark'); else hint(T('noFace'), 'noface');
            await sleep(250); continue;
        }
        noFace = 0;
        if (faces.length > 1) { stable = 0; hint(T('many'), 'many'); await sleep(250); continue; }
        const face = faces[0];
        if (face.score < 0.6 || face.box.width < video.videoWidth * 0.2) { stable = 0; hint(T('close'), 'close'); await sleep(250); continue; }

        const best = mine.length ? Math.min(...mine.map(m => core.distance(m, face.descriptor))) : 9;
        if (best > cfg.maxDistance) { stable = 0; hint(brightness(video) < 55 ? T('dark') : T('noMatch'), 'nomatch'); await sleep(300); continue; }

        if (liveness && !liveness.passed) {
            hint(T(cfg.mode === 'Turn' ? 'turn' : 'blink'), 'liveness');
            liveness.feed(face.landmarks);
            await sleep(60);
            continue;
        }

        stable++;
        hint(T('hold'), undefined, 'hold');
        if (stable < 2) { await sleep(150); continue; }

        const fix = S.fix;
        const state = gpsState(fix);
        const punchId = core.newGuid();
        const mock = core.nativeMockLocation();
        const liveOk = !cfg.liveness || !!(liveness && liveness.passed);
        // risky = anything the office might want to look at: near the edge of the area, weak GPS, mock location, liveness not proven
        const risky = !liveOk || mock === true || !!fix.constantFix || state.accuracy > 50 || state.distance > cfg.radius * 0.7;
        const needImage = core.proofNeeded(punchId, best, cfg.proofSkipScore, cfg.proofSamplePercent, risky);
        return {
            ok: true,
            ClientPunchId: punchId,
            Descriptor: core.descriptorToBase64(face.descriptor),
            Image: needImage ? core.proofJpeg(video, face.box) : null,
            FaceHash: core.faceHash(video, face.box),
            Latitude: fix.latitude,
            Longitude: fix.longitude,
            AccuracyM: fix.accuracy,
            LivenessPassed: liveOk,
            MockLocation: mock,
            ConstantFix: !!fix.constantFix,
            CapturedAt: new Date().toISOString(),
            Distance: state.distance
        };
    }
    return { ok: false, reason: S.cancelled ? 'cancelled' : 'timeout', why };
}

// ---------------------------------------------------------------- feedback (all optional, never throws)

/** Short buzz on the phone: success = one, failure = two. */
export function buzz(success) {
    try { if (navigator.vibrate) navigator.vibrate(success ? [220] : [120, 80, 120]); } catch { }
}

/** Reads the text aloud when the phone has a voice for the language (nothing happens otherwise). */
export function speak(text, lang) {
    try {
        if (!('speechSynthesis' in window) || !text) return;
        window.speechSynthesis.cancel();
        const u = new SpeechSynthesisUtterance(text);
        u.lang = lang === 'bn' ? 'bn-BD' : 'en-US';
        u.rate = 0.95;
        window.speechSynthesis.speak(u);
    } catch { }
}

// ---------------------------------------------------------------- "add to home screen"

const MANIFEST = '_content/Sikkhaloy.App/face/my-punch.webmanifest';
let deferredInstall = null;
let savedManifest = null;
let installRef = null;

window.addEventListener('beforeinstallprompt', e => {
    e.preventDefault();
    deferredInstall = e;
    if (installRef) installRef.invokeMethodAsync('OnInstallable').catch(() => { });
});
window.addEventListener('appinstalled', () => {
    deferredInstall = null;
    if (installRef) installRef.invokeMethodAsync('OnInstalled').catch(() => { });
});

/**
 * Makes this page installable as its own small app that opens straight on the punch page (own manifest, start_url /attendance/my-punch).
 * Returns { standalone, ios, mobile, canPrompt }. The site's normal manifest is put back by installDone().
 */
export function installInit(ref) {
    installRef = ref;
    const link = document.querySelector('link[rel="manifest"]');
    if (link && !savedManifest) {
        savedManifest = link.getAttribute('href');
        link.setAttribute('href', new URL(MANIFEST, document.baseURI).href);
    } else if (!link) {
        const el = document.createElement('link');
        el.rel = 'manifest';
        el.href = new URL(MANIFEST, document.baseURI).href;
        el.dataset.mp = '1';
        document.head.appendChild(el);
    }
    const standalone = (window.matchMedia && window.matchMedia('(display-mode: standalone)').matches) || window.navigator.standalone === true;
    const ios = /iphone|ipad|ipod/i.test(navigator.userAgent) || (navigator.platform === 'MacIntel' && navigator.maxTouchPoints > 1);
    const mobile = /android|iphone|ipad|ipod|mobile/i.test(navigator.userAgent) || ios;
    return { standalone, ios, mobile, canPrompt: !!deferredInstall };
}

export function installDone() {
    installRef = null;
    const link = document.querySelector('link[rel="manifest"]');
    if (link && link.dataset.mp) link.remove();
    else if (link && savedManifest) link.setAttribute('href', savedManifest);
    savedManifest = null;
}

/** Shows the browser's own "Add to home screen" box. */
export async function installPrompt() {
    if (!deferredInstall) return 'none';
    const e = deferredInstall;
    deferredInstall = null;
    e.prompt();
    try { return (await e.userChoice).outcome; } catch { return 'none'; }
}

export function isIos() {
    return /iphone|ipad|ipod/i.test(navigator.userAgent) || (navigator.platform === 'MacIntel' && navigator.maxTouchPoints > 1);
}