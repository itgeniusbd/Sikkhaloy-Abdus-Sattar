// Teacher's own phone punch: camera + GPS + (optional) blink/turn check. Needs BOTH a face match and a GPS fix inside the school area.
// The server repeats every check (distance, face distance, clock), so this file only guides the person and gathers proof.

import * as core from './face-core.js?v=2';

const S = { video: null, cfg: null, fix: null, stopGps: null, cancelled: false, ref: null };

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

function say(kind, value) {
    if (S.ref) S.ref.invokeMethodAsync(kind, value).catch(() => { });
}

/** Camera + model + GPS watch. cfg = { latitude, longitude, radius, liveness, mode, maxDistance, descriptors[] }. */
export async function open(video, cfg, ref) {
    close();
    core.setLang(cfg.lang);
    S.video = video; S.cfg = cfg; S.ref = ref; S.cancelled = false; S.fix = null;
    S.stopGps = core.watchPosition(
        fix => { S.fix = fix; say('OnGps', gpsState(fix)); },
        err => say('OnGpsError', err && err.code === 1 ? T('gpsDenied') : T('gpsLost')));
    await core.startCamera(video, 'user');
    await core.loadLib();
}

export function close() {
    S.cancelled = true;
    if (S.stopGps) { try { S.stopGps(); } catch { } S.stopGps = null; }
    if (S.video) { try { core.stopCamera(S.video); } catch { } }
    S.video = null; S.ref = null;
}

export function cancel() { S.cancelled = true; }

const sleep = ms => new Promise(r => setTimeout(r, ms));

/**
 * Looks at the camera until it has one clear, matching, live face - then returns the proof.
 * { ok:false, reason } on timeout / cancel / no GPS. Never decides attendance: the server does.
 */
export async function capture() {
    const { video, cfg } = S;
    if (!video || !cfg) return { ok: false, reason: 'closed' };
    S.cancelled = false;
    const mine = (cfg.descriptors || []).map(core.base64ToDescriptor);
    const liveness = cfg.liveness ? core.createLiveness(cfg.mode === 'Turn' ? 'Turn' : 'Blink') : null;
    const started = Date.now();
    let stable = 0, lastHint = '';
    const hint = text => { if (text !== lastHint) { lastHint = text; say('OnHint', text); } };

    while (!S.cancelled && Date.now() - started < 30000) {
        if (!S.fix) { hint(T('lookGps')); await sleep(400); continue; }
        const faces = await core.detectAll(video);
        if (faces.length === 0) { stable = 0; hint(T('noFace')); await sleep(250); continue; }
        if (faces.length > 1) { stable = 0; hint(T('many')); await sleep(250); continue; }
        const face = faces[0];
        if (face.score < 0.6 || face.box.width < video.videoWidth * 0.2) { stable = 0; hint(T('close')); await sleep(250); continue; }

        const best = mine.length ? Math.min(...mine.map(m => core.distance(m, face.descriptor))) : 9;
        if (best > cfg.maxDistance) { stable = 0; hint(T('noMatch')); await sleep(300); continue; }

        if (liveness && !liveness.passed) {
            hint(T(cfg.mode === 'Turn' ? 'turn' : 'blink'));
            liveness.feed(face.landmarks);
            await sleep(60);
            continue;
        }

        stable++;
        hint(T('hold'));
        if (stable < 2) { await sleep(150); continue; }

        const fix = S.fix;
        const state = gpsState(fix);
        return {
            ok: true,
            Descriptor: core.descriptorToBase64(face.descriptor),
            Image: core.cropJpeg(video, face.box, 320, 0.82),
            FaceHash: core.faceHash(video, face.box),
            Latitude: fix.latitude,
            Longitude: fix.longitude,
            AccuracyM: fix.accuracy,
            LivenessPassed: !cfg.liveness || (liveness && liveness.passed),
            MockLocation: core.nativeMockLocation(),
            ConstantFix: !!fix.constantFix,
            CapturedAt: new Date().toISOString(),
            Distance: state.distance
        };
    }
    return { ok: false, reason: S.cancelled ? 'cancelled' : 'timeout' };
}
