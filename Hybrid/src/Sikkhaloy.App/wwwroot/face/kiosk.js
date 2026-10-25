// Gate tablet kiosk: always-on camera, on-device face matching (face-api.js), server records the punch.
// Static page (no Blazor circuit). Talks to /face-api/kiosk/* (same origin) with the device token.
// Offline: punches wait in IndexedDB and are sent later; the server clock decides the time (see PunchAsync).
import * as core from '/_content/Sikkhaloy.App/face/face-core.js?v=2';
import { t, has, setLang, getLang } from '/_content/Sikkhaloy.App/face/kiosk-i18n.js?v=2';

const API = '/face-api/kiosk';
const TOKEN_KEY = 'face.kiosk.token';
const CONFIG_KEY = 'face.kiosk.config';
const LANG_KEY = 'face.kiosk.lang';
const MIN_FACE_WIDTH = 0.2;       // face must be at least 20 % of the frame width
const STABLE_FRAMES = 2;          // same person on N frames in a row before a punch
const AMBIGUOUS_GAP = 0.03;       // second-best person closer than this to the best one = do not guess
const COOLDOWN_OK_MS = 20000;
const COOLDOWN_BAD_MS = 6000;
const LIVENESS_TIMEOUT_MS = 10000;
const GPS_STALE_MS = 120000;
const MAX_QUEUE_AGE_MS = 36 * 3600 * 1000;

const $ = id => document.getElementById(id);
const el = {
    app: $('app'), video: $('video'), school: $('school'), clock: $('clock'), banner: $('banner'), hint: $('hint'),
    chipNet: $('chipNet'), chipGps: $('chipGps'), chipQueue: $('chipQueue'), chipRoster: $('chipRoster'),
    result: $('result'), photo: $('resultPhoto'), rName: $('resultName'), rMsg: $('resultMsg'), rSub: $('resultSub'),
    start: $('start'), startTitle: $('startTitle'), startText: $('startText'), startBtn: $('startBtn'), startNote: $('startNote'),
    tokenBox: $('tokenBox'), tokenInput: $('tokenInput'), tokenSave: $('tokenSave'),
    gear: $('gear'), settings: $('settings'), setInfo: $('setInfo')
};

const st = {
    token: '', cfg: null, people: [], rosterVersion: '', offset: 0, facing: 'user',
    fix: null, fixAt: 0, constantFix: false, inside: false, distance: null,
    running: false, busy: false, flushing: false, deviceBad: false,
    startKey: '', startArgs: [], cand: null, unknown: 0, cooldown: new Map(), resultTimer: 0, flashTimer: 0, queueCount: 0, audio: null, wake: null, started: false
};

// ---------------------------------------------------------------- IndexedDB (roster cache + punch queue)

let dbPromise = null;
function db() {
    dbPromise ??= new Promise((resolve, reject) => {
        const req = indexedDB.open('face-kiosk', 1);
        req.onupgradeneeded = () => {
            req.result.createObjectStore('kv');
            req.result.createObjectStore('queue', { keyPath: 'id' });
        };
        req.onsuccess = () => resolve(req.result);
        req.onerror = () => reject(req.error);
    });
    return dbPromise;
}
async function idb(store, mode, run) {
    const d = await db();
    return new Promise((resolve, reject) => {
        const t = d.transaction(store, mode);
        const request = run(t.objectStore(store));
        t.oncomplete = () => resolve(request ? request.result : undefined);
        t.onerror = () => reject(t.error);
        t.onabort = () => reject(t.error);
    });
}
const kvGet = key => idb('kv', 'readonly', s => s.get(key));
const kvSet = (key, value) => idb('kv', 'readwrite', s => s.put(value, key));
const qAll = () => idb('queue', 'readonly', s => s.getAll());
const qPut = rec => idb('queue', 'readwrite', s => s.put(rec));
const qDel = id => idb('queue', 'readwrite', s => s.delete(id));

// ---------------------------------------------------------------- small helpers

function setHint(text) { if (el.hint.textContent !== text) el.hint.textContent = text; }

function banner(text, kind) {
    if (!text) { el.banner.hidden = true; return; }
    el.banner.hidden = false;
    el.banner.className = kind || '';
    el.banner.textContent = text;
}

function chip(node, text, kind) { node.textContent = text; node.className = 'chip ' + (kind || ''); }

function haversine(lat1, lon1, lat2, lon2) {
    const R = 6371000, rad = Math.PI / 180;
    const dLat = (lat2 - lat1) * rad, dLon = (lon2 - lon1) * rad;
    const a = Math.sin(dLat / 2) ** 2 + Math.cos(lat1 * rad) * Math.cos(lat2 * rad) * Math.sin(dLon / 2) ** 2;
    return 2 * R * Math.asin(Math.sqrt(a));
}

function serverNow() { return new Date(Date.now() + st.offset); }

function beep(freqs, ms = 140, type = 'sine', gain = 0.25) {
    const ctx = st.audio;
    if (!ctx) return;
    let t = ctx.currentTime;
    for (const f of freqs) {
        const osc = ctx.createOscillator();
        const g = ctx.createGain();
        osc.type = type;
        osc.frequency.value = f;
        g.gain.setValueAtTime(gain, t);
        g.gain.exponentialRampToValueAtTime(0.001, t + ms / 1000);
        osc.connect(g).connect(ctx.destination);
        osc.start(t);
        osc.stop(t + ms / 1000);
        t += ms / 1000 * 0.9;
    }
}
const soundOk = () => beep([880, 1320], 140);
const soundDup = () => beep([660], 220);
const soundBad = () => beep([220, 180], 220, 'square', 0.18);

function flash(kind) {
    clearTimeout(st.flashTimer);
    el.app.classList.remove('flash-ok', 'flash-dup', 'flash-bad', 'flash-warn');
    el.app.classList.add('flash-' + kind);
    st.flashTimer = setTimeout(() => el.app.classList.remove('flash-' + kind), 1400);
}

function showResult(kind, person, message, sub) {
    clearTimeout(st.resultTimer);
    el.result.hidden = false;
    el.result.className = kind === 'ok' ? '' : kind;
    el.photo.src = person && person.thumb ? 'data:image/jpeg;base64,' + person.thumb : '';
    el.rName.textContent = person ? person.name : '';
    el.rMsg.textContent = message;
    el.rSub.textContent = sub || '';
    flash(kind);
    if (kind === 'ok') soundOk(); else if (kind === 'dup') soundDup(); else soundBad();
    st.resultTimer = setTimeout(() => { el.result.hidden = true; }, 3800);
}

// ---------------------------------------------------------------- server calls

async function api(path, options = {}) {
    const controller = new AbortController();
    const timer = setTimeout(() => controller.abort(), options.timeout || 20000);
    try {
        const response = await fetch(API + path, {
            method: options.method || 'GET',
            headers: { 'X-Face-Device': st.token, ...(options.body ? { 'Content-Type': 'application/json' } : {}) },
            body: options.body ? JSON.stringify(options.body) : undefined,
            cache: 'no-store',
            signal: controller.signal
        });
        let json = null;
        try { json = await response.json(); } catch { /* not JSON */ }
        return { status: response.status, json };
    } catch {
        return { status: 0, json: null };           // network down / timeout
    } finally {
        clearTimeout(timer);
    }
}

async function loadConfig() {
    const r = await api('/config', { timeout: 12000 });
    if (r.status === 401) {
        st.deviceBad = true;
        return false;
    }
    if (r.status === 200 && r.json && !r.json.error) {
        st.deviceBad = false;
        st.cfg = r.json;
        localStorage.setItem(CONFIG_KEY, JSON.stringify(r.json));
        const server = new Date(r.json.serverTime);
        if (!Number.isNaN(server.getTime())) st.offset = server.getTime() - Date.now();
        return true;
    }
    if (!st.cfg) {
        try { st.cfg = JSON.parse(localStorage.getItem(CONFIG_KEY) || 'null'); } catch { st.cfg = null; }
    }
    return false;
}

function decodeRoster(people) {
    return people.map(p => ({ ...p, ds: (p.d || []).map(core.base64ToDescriptor) }));
}

async function loadRoster(force) {
    const cached = await kvGet('roster');
    const wanted = st.cfg ? st.cfg.rosterVersion : '';
    if (cached && !force && (!wanted || cached.version === wanted)) {
        st.people = decodeRoster(cached.people);
        st.rosterVersion = cached.version;
        return;
    }
    const r = await api('/roster', { timeout: 60000 });
    if (r.status === 200 && r.json && !r.json.error) {
        await kvSet('roster', { version: r.json.version, people: r.json.people });
        st.people = decodeRoster(r.json.people);
        st.rosterVersion = r.json.version;
    } else if (cached) {
        st.people = decodeRoster(cached.people);
        st.rosterVersion = cached.version;
    }
}

// ---------------------------------------------------------------- language (own switch: this page is outside the Blazor app)

function pickLang() {
    const asked = new URLSearchParams(location.search).get('lang');
    if (asked === 'en' || asked === 'bn') localStorage.setItem(LANG_KEY, asked);
    setLang(localStorage.getItem(LANG_KEY) || 'bn');
}

/** Static texts of kiosk.html: data-i = text, data-i-ph = placeholder, data-i-aria = aria-label. */
function applyStatic() {
    document.documentElement.lang = getLang();
    document.title = t('k.title');
    document.querySelectorAll('[data-i]').forEach(node => { node.textContent = t(node.dataset.i); });
    document.querySelectorAll('[data-i-ph]').forEach(node => { node.placeholder = t(node.dataset.iPh); });
    document.querySelectorAll('[data-i-aria]').forEach(node => { node.setAttribute('aria-label', t(node.dataset.iAria)); });
    if (st.startKey) el.startText.textContent = t(st.startKey, ...st.startArgs);
    el.school.textContent = st.cfg?.schoolName || t('k.title');
    updateNet();
    updateGps();
    updateQueueChip();
    updateRosterChip();
    updateClock();
    if (!el.settings.hidden) openSettings();
}

function switchLang() {
    const next = getLang() === 'en' ? 'bn' : 'en';
    localStorage.setItem(LANG_KEY, next);
    setLang(next);
    core.setLang(next);
    applyStatic();
}

function setStartText(key, ...args) {
    st.startKey = key;
    st.startArgs = args;
    el.startText.textContent = t(key, ...args);
}

function updateRosterChip() { chip(el.chipRoster, t('k.chip.roster', st.people.length), ''); }

/** One line for a punch result, built from its fields so it follows the language (the server's Bangla message is the last fallback). */
function punchText(r, person) {
    const name = r.name || (person && person.name) || '';
    const time = r.time || '';
    if (r.outcome === 'Applied' || r.outcome === 'Duplicate') {
        const key = r.outcome === 'Duplicate' ? 'face.res.dup'
            : r.reason === 'Exit' ? 'face.res.exit'
            : r.attendance === 'Pre' ? 'face.res.pre'
            : r.attendance === 'Late' ? 'face.res.late' : 'face.res.lateAbs';
        const text = t(key, name, time);
        return time ? text : text.replace(' ()', '');
    }
    if (r.reason && has('face.r.' + r.reason)) return t('face.r.' + r.reason);
    return r.message || '';
}

// ---------------------------------------------------------------- GPS (UI gate only; the server re-checks the distance)

function updateGps() {
    const cfg = st.cfg;
    const fresh = st.fix && Date.now() - st.fixAt < GPS_STALE_MS;
    if (!fresh) {
        st.inside = false;
        chip(el.chipGps, t('k.gps.none'), 'warn');
        return;
    }
    if (!cfg || cfg.latitude == null || cfg.longitude == null) {
        st.inside = false;
        chip(el.chipGps, t('k.gps.noLoc'), 'warn');
        return;
    }
    st.distance = haversine(st.fix.latitude, st.fix.longitude, cfg.latitude, cfg.longitude);
    st.inside = st.distance - Math.min(st.fix.accuracy || 0, 30) <= cfg.radiusMeters;
    chip(el.chipGps, st.inside ? t('k.gps.in') : t('k.gps.out', Math.round(st.distance)), st.inside ? 'ok' : 'bad');
}

function startGps() {
    if (!navigator.geolocation) return;
    core.watchPosition(fix => {
        st.fix = fix;
        st.fixAt = Date.now();
        st.constantFix = !!fix.constantFix;
        updateGps();
    }, () => { updateGps(); });
}

function punchBlock() {
    const cfg = st.cfg;
    if (st.deviceBad) return t('k.b.revoked');
    if (!cfg) return t('k.b.noCfg');
    if (!cfg.enabled) return t('k.b.off');
    if (cfg.latitude == null) return t('k.b.noGeo');
    if (!st.fix || Date.now() - st.fixAt >= GPS_STALE_MS) return t('k.b.noFix');
    if (!st.inside) return t('k.b.outside');
    return '';
}

// ---------------------------------------------------------------- recognition

function match(descriptor) {
    let best = null, second = null;
    for (const person of st.people) {
        let d = Infinity;
        for (const stored of person.ds) {
            const x = core.distance(descriptor, stored);
            if (x < d) d = x;
        }
        if (!best || d < best.d) { second = best; best = { person, d }; }
        else if (!second || d < second.d) second = { person, d };
    }
    if (!best) return null;
    const limit = st.cfg && st.cfg.maxDistance ? st.cfg.maxDistance : 0.5;
    if (best.d > limit) return null;
    if (second && second.d <= limit && second.d - best.d < AMBIGUOUS_GAP) return null;
    return best;
}

const keyOf = p => p.t + ':' + p.id;
const needLiveness = p => (p.t === 'S' ? st.cfg.studentLiveness : st.cfg.teacherLiveness);

async function processFrame() {
    const faces = await core.detectAll(el.video);
    const block = punchBlock();
    banner(block, block ? 'bad' : '');
    if (faces.length === 0) {
        st.cand = null;
        st.unknown = 0;
        setHint(block ? '' : t('k.h.look'));
        return;
    }
    const face = faces[0];
    if (face.box.width < el.video.videoWidth * MIN_FACE_WIDTH) {
        st.cand = null;
        setHint(block ? '' : t('k.h.closer'));
        return;
    }
    if (block) { st.cand = null; setHint(''); return; }
    if (st.people.length === 0) { setHint(t('k.h.nobody')); return; }

    const found = match(face.descriptor);
    if (!found) {
        st.cand = null;
        st.unknown++;
        setHint(t('k.h.unknown'));
        if (st.unknown === 12) {
            showResult('warn', null, t('k.r.unknown'), t('k.r.unknownSub'));
        }
        return;
    }
    st.unknown = 0;
    const person = found.person;
    const key = keyOf(person);
    const until = st.cooldown.get(key);
    if (until && until > Date.now()) {
        setHint(t('k.h.marked', person.name));
        return;
    }
    if (!st.cand || st.cand.key !== key) {
        st.cand = { key, person, frames: 1, start: Date.now(), live: core.createLiveness(st.cfg.livenessMode || 'Blink') };
    } else {
        st.cand.frames++;
    }
    const cand = st.cand;
    const live = needLiveness(person);
    if (live) {
        cand.live.feed(face.landmarks);
        if (!cand.live.passed) {
            if (Date.now() - cand.start > LIVENESS_TIMEOUT_MS) {
                st.cand = null;
                setHint(t('k.h.again'));
            } else {
                setHint(t(st.cfg.livenessMode === 'Turn' ? 'k.h.turn' : 'k.h.blink', person.name));
            }
            return;
        }
    }
    if (cand.frames < STABLE_FRAMES) return;

    st.cand = null;
    st.busy = true;
    try {
        await submitPunch(person, face, live ? true : null);
    } finally {
        st.busy = false;
    }
}

async function tick() {
    if (!st.running) return;
    const t0 = performance.now();
    try {
        if (!st.busy && el.video.readyState >= 2) await processFrame();
    } catch (error) {
        console.warn('frame failed', error);
    }
    setTimeout(tick, Math.max(120, 350 - (performance.now() - t0)));
}

// ---------------------------------------------------------------- punches: queue first, then send

async function submitPunch(person, face, livenessPassed) {
    const rec = {
        id: core.newGuid(), t: person.t, pid: person.id, name: person.name,
        descriptor: core.descriptorToBase64(face.descriptor),
        image: core.cropJpeg(el.video, face.box, 320, 0.8),
        hash: core.faceHash(el.video, face.box),
        capturedAt: new Date().toISOString(),
        lat: st.fix.latitude, lon: st.fix.longitude, acc: st.fix.accuracy,
        live: livenessPassed, mock: core.nativeMockLocation(), constant: st.constantFix
    };
    await qPut(rec);                         // never lose a punch: it stays here until the server answered
    st.queueCount++;
    updateQueueChip();
    const outcome = await sendOne(rec);
    const sub = person.info || '';
    if (outcome.kind === 'done') {
        const r = outcome.result;
        const extra = r.lateArrived ? t('k.r.lateArrived') : '';
        const text = punchText(r, person);
        if (r.outcome === 'Applied') {
            showResult('ok', person, text || t('k.r.ok'), sub + extra);
            st.cooldown.set(keyOf(person), Date.now() + COOLDOWN_OK_MS);
        } else if (r.outcome === 'Duplicate') {
            showResult('dup', person, text || t('k.r.dup'), sub);
            st.cooldown.set(keyOf(person), Date.now() + COOLDOWN_OK_MS);
        } else {
            showResult('bad', person, text || t('k.r.fail'), sub);
            st.cooldown.set(keyOf(person), Date.now() + COOLDOWN_BAD_MS);
        }
    } else if (outcome.kind === 'auth') {
        banner(t('k.b.revoked'), 'bad');
        showResult('bad', person, t('k.r.revoked'), sub);
    } else {
        showResult('warn', person, t('k.r.queued'), t('k.r.queuedSub', sub, st.queueCount));
        st.cooldown.set(keyOf(person), Date.now() + COOLDOWN_OK_MS);
    }
}

/** kind: done (server decided, row removed from the queue) | retry (keep, try later) | auth (token refused, keep). */
async function sendOne(rec) {
    const body = {
        clientPunchId: rec.id, userType: rec.t, personID: rec.pid, descriptor: rec.descriptor, image: rec.image, faceHash: rec.hash,
        capturedAt: rec.capturedAt, sentAt: new Date().toISOString(),
        latitude: rec.lat, longitude: rec.lon, accuracyM: rec.acc,
        livenessPassed: rec.live, mockLocation: rec.mock, constantFix: rec.constant
    };
    const r = await api('/punch', { method: 'POST', body, timeout: 25000 });
    if (r.status === 401) { st.deviceBad = true; return { kind: 'auth' }; }
    if (r.status === 0 || r.status === 429 || r.status >= 500) return { kind: 'retry' };
    await qDel(rec.id);
    st.queueCount = Math.max(0, st.queueCount - 1);
    updateQueueChip();
    return { kind: 'done', result: r.json || { outcome: 'Rejected', message: t('k.r.badReply') } };
}

async function flush() {
    if (st.flushing || !st.token) return;
    st.flushing = true;
    try {
        const items = (await qAll()).sort((a, b) => a.capturedAt.localeCompare(b.capturedAt));
        st.queueCount = items.length;
        updateQueueChip();
        for (const rec of items) {
            if (Date.now() - Date.parse(rec.capturedAt) > MAX_QUEUE_AGE_MS) {
                await qDel(rec.id);
                st.queueCount = Math.max(0, st.queueCount - 1);
                continue;
            }
            const outcome = await sendOne(rec);
            if (outcome.kind !== 'done') break;
        }
    } finally {
        st.flushing = false;
        updateQueueChip();
    }
}

function updateQueueChip() {
    chip(el.chipQueue, t('k.chip.queue', st.queueCount), st.queueCount > 0 ? 'warn' : '');
}

// ---------------------------------------------------------------- start / housekeeping

function updateClock() {
    const now = serverNow();
    let text;
    try {
        text = now.toLocaleTimeString(getLang() === 'en' ? 'en-US' : 'bn-BD', { hour: '2-digit', minute: '2-digit', hour12: true });
    } catch {
        text = now.toTimeString().slice(0, 5);
    }
    el.clock.textContent = text;
    const skew = Math.abs(st.offset);
    el.clock.title = skew > 120000 ? t('k.clockSkew') : '';
}

function updateNet() {
    chip(el.chipNet, navigator.onLine ? t('k.chip.net') : t('k.chip.noNet'), navigator.onLine ? 'ok' : 'warn');
}

async function pollConfig() {
    if (!navigator.onLine) return;
    const previous = st.rosterVersion;
    const ok = await loadConfig();
    if (ok) {
        el.school.textContent = st.cfg.schoolName || t('k.title');
        if (st.cfg.rosterVersion && st.cfg.rosterVersion !== previous) await loadRoster(true);
        updateRosterChip();
        updateGps();
    }
}

async function keepAwake() {
    try {
        if ('wakeLock' in navigator && document.visibilityState === 'visible') st.wake = await navigator.wakeLock.request('screen');
    } catch { /* not supported */ }
}

function setStartNote(text) { el.startNote.textContent = text || ''; }

async function begin() {
    el.startBtn.disabled = true;
    try {
        setStartNote('');
        if (!st.token) {
            el.tokenBox.hidden = false;
            setStartText('k.s.needToken');
            return;
        }
        el.tokenBox.hidden = true;
        setStartText('k.s.starting');
        updateNet();
        const online = await loadConfig();
        if (st.deviceBad) {
            setStartNote(t('k.s.tokenBad'));
            el.tokenBox.hidden = false;
            setStartText('k.s.newToken');
            return;
        }
        if (!st.cfg) {
            setStartNote(online ? '' : t('k.s.needNet'));
            setStartText('k.s.noCfg');
            return;
        }
        el.school.textContent = st.cfg.schoolName || t('k.title');
        setStartText('k.s.camStart');
        try {
            await core.startCamera(el.video, st.facing);
        } catch (error) {
            setStartNote(error.message || t('k.s.camFail'));
            setStartText('k.s.camNone');
            return;
        }
        el.video.style.transform = st.facing === 'user' ? 'scaleX(-1)' : 'none';
        setStartText('k.s.model');
        await core.loadLib();
        setStartText('k.s.roster');
        await loadRoster(false);
        updateRosterChip();
        startGps();
        await keepAwake();
        el.start.hidden = true;
        el.app.classList.remove('state-boot');
        const waiting = await qAll();
        st.queueCount = waiting.length;
        updateQueueChip();
        if (!st.started) {
            st.started = true;
            setInterval(updateClock, 1000);
            setInterval(pollConfig, 60000);
            setInterval(flush, 20000);
            setInterval(updateGps, 5000);
        }
        st.running = true;
        updateClock();
        flush();
        tick();
    } catch (error) {
        console.error(error);
        setStartNote(t('k.s.failed', error.message || error));
        setStartText('k.s.retry');
    } finally {
        el.startBtn.disabled = false;
    }
}

function wireUi() {
    el.startBtn.addEventListener('click', async () => {
        try { st.audio ??= new (window.AudioContext || window.webkitAudioContext)(); await st.audio.resume(); } catch { /* no audio */ }
        try { await document.documentElement.requestFullscreen?.(); } catch { /* not allowed */ }
        begin();
    });
    el.tokenSave.addEventListener('click', () => {
        const value = el.tokenInput.value.trim();
        if (!value) return;
        st.token = value;
        localStorage.setItem(TOKEN_KEY, value);
        el.tokenInput.value = '';
        begin();
    });
    // first touch anywhere wakes the audio (autoplay rules) and goes full screen once
    document.addEventListener('pointerdown', async () => {
        try { st.audio ??= new (window.AudioContext || window.webkitAudioContext)(); if (st.audio.state !== 'running') await st.audio.resume(); } catch { /* no audio */ }
    }, { passive: true });

    // settings: long press on the gear (so a child cannot reset the tablet by accident)
    let pressTimer = 0;
    el.gear.addEventListener('pointerdown', () => { pressTimer = setTimeout(openSettings, 900); });
    ['pointerup', 'pointerleave', 'pointercancel'].forEach(e => el.gear.addEventListener(e, () => clearTimeout(pressTimer)));
    $('langBtn').addEventListener('click', switchLang);
    $('setLang').addEventListener('click', switchLang);
    $('setClose').addEventListener('click', () => { el.settings.hidden = true; });
    $('setFull').addEventListener('click', async () => { try { await document.documentElement.requestFullscreen?.(); } catch { /* ignore */ } });
    $('setCam').addEventListener('click', async () => {
        st.facing = st.facing === 'user' ? 'environment' : 'user';
        try {
            await core.startCamera(el.video, st.facing);
            el.video.style.transform = st.facing === 'user' ? 'scaleX(-1)' : 'none';
        } catch (error) { setHint(error.message); }
    });
    $('setRoster').addEventListener('click', async () => { await loadConfig(); await loadRoster(true); updateRosterChip(); openSettings(); });
    $('setFlush').addEventListener('click', async () => { await flush(); openSettings(); });
    $('setReset').addEventListener('click', () => {
        if (!confirm(t('k.confirmReset'))) return;
        localStorage.removeItem(TOKEN_KEY);
        localStorage.removeItem(CONFIG_KEY);
        location.reload();
    });
    window.addEventListener('online', () => { updateNet(); pollConfig(); flush(); });
    window.addEventListener('offline', updateNet);
    document.addEventListener('visibilitychange', () => {
        if (document.visibilityState === 'visible') {
            keepAwake();
            if (el.video.paused && el.video.srcObject) el.video.play().catch(() => { });
        }
    });
}

async function openSettings() {
    const items = await qAll();
    st.queueCount = items.length;
    updateQueueChip();
    const cfg = st.cfg || {};
    el.setInfo.textContent = t('k.info', cfg.deviceName || '', st.people.length, st.rosterVersion || '-', items.length, Math.round(st.offset / 1000))
        + (st.distance != null ? t('k.infoDist', Math.round(st.distance)) : '');
    el.settings.hidden = false;
}

(function boot() {
    pickLang();                 // before the token is taken out of the address: that also drops ?lang=
    const match = /[#&]t=([^&]+)/.exec(location.hash);
    if (match) {
        localStorage.setItem(TOKEN_KEY, decodeURIComponent(match[1]));
        history.replaceState(null, '', location.pathname);    // the token must not stay in the address bar
    }
    st.token = localStorage.getItem(TOKEN_KEY) || '';
    core.setLang(getLang());
    wireUi();
    applyStatic();
    if ('serviceWorker' in navigator) {
        navigator.serviceWorker.register('/attendance/gate-kiosk-sw.js', { scope: '/attendance/' }).catch(() => { });
    }
    if (!st.token) {
        el.tokenBox.hidden = false;
        setStartText('k.s.needToken');
    } else {
        begin();        // after a power cut the tablet starts by itself when the browser already has the permissions
    }
})();
