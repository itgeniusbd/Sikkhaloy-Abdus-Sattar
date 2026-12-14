// Gate tablet kiosk: always-on camera, on-device face matching (face-api.js), server records the punch.
// Static page (no Blazor circuit). Talks to /face-api/kiosk/* (same origin) with the device token.
// Offline: punches wait in IndexedDB and are sent later; the server clock decides the time (see PunchAsync).
import * as core from '/_content/Sikkhaloy.App/face/face-core.js?v=4';
import { t, tIn, has, setLang, getLang } from '/_content/Sikkhaloy.App/face/kiosk-i18n.js?v=16';
import { createVoice } from '/_content/Sikkhaloy.App/face/kiosk-voice.js?v=4';
import { createNeural } from '/_content/Sikkhaloy.App/face/kiosk-neural.js?v=2';

const API = '/face-api/kiosk';
const TOKEN_KEY = 'face.kiosk.token';
const CONFIG_KEY = 'face.kiosk.config';
const LANG_KEY = 'face.kiosk.lang';
const LOGO_KEY = 'face.kiosk.logo';     // { v: logo version from the server, url: small data URL } so the header logo also shows offline
const MIN_FACE_WIDTH = 0.2;       // face must be at least 20 % of the frame width
const STABLE_FRAMES = 2;          // same person on N frames in a row before a punch
const AMBIGUOUS_GAP = 0.03;       // second-best person closer than this to the best one = do not guess
const COOLDOWN_OK_MS = 20000;
const COOLDOWN_BAD_MS = 6000;
const LIVENESS_TIMEOUT_MS = 10000;
const GPS_STALE_MS = 120000;
// Geofence smoothing (the server re-checks every punch with the same distance rule, see FaceAttendanceService.Punch.cs). One raw GPS fix is never trusted on its own:
// a tablet that does not move still gets fixes that jump by tens of metres (Wi-Fi / cell fixes with a big error circle, a few satellites indoors).
const GEO_WINDOW_MS = 45000;      // the fixes of the last 45 s are averaged (the more accurate a fix, the more it counts), not simply the newest one
const GEO_BENEFIT_M = 30;         // accuracy given as benefit of the doubt: the same 30 m the server gives
const GEO_MAX_ACC_M = 150;        // a fix worse than this is never used (the server refuses it too)
const GEO_ENTER = 0.9;            // coming in needs to be 10 % inside the radius, going out needs to be really outside: no flapping on the border
const GEO_OUT_COUNT = 3;          // leaving: this many good fixes in a row outside ...
const GEO_OUT_MS = 15000;         // ... over at least this long
const MAX_QUEUE_AGE_MS = 36 * 3600 * 1000;
const CAM_WATCH_MS = 4000;          // camera watchdog: a stream that stops or freezes is restarted
const RESULT_MS = 4200;           // how long the person's card and the tick / cross stay on the screen
const RECENT_KEY = 'face.kiosk.recent';   // last list shown in the slider (so a reload while offline is not empty)
const RECENT_MAX = 30;
const RECENT_FETCH = 30;
const FILTER_KEY = 'face.kiosk.recentFilter';   // schedule + ticked states of the slider, kept per tablet
const CATS = ['P', 'A', 'L', 'LA'];            // present, absent, late, late-absent (order of the check boxes)

const $ = id => document.getElementById(id);
const el = {
    recSchedule: $('recSchedule'), recChecks: $('recChecks'),
    app: $('app'), video: $('video'), school: $('school'), logo: $('logo'), clock: $('clock'), clockHm: $('clockHm'), clockSec: $('clockSec'), clockAp: $('clockAp'), date: $('date'),
    banner: $('banner'), hint: $('hint'), hintIcon: $('hintIcon'), hintText: $('hintText'),
    chipNet: $('chipNet'), chipGps: $('chipGps'), chipQueue: $('chipQueue'), chipBat: $('chipBat'),
    result: $('result'), rTitle: $('resultTitle'), rName: $('resultName'), rMsg: $('resultMsg'), rSub: $('resultSub'), rDash: $('resultDash'), rLine: $('resultLine'), rIcon: $('resultIcon'),
    cam: $('cam'), disc: $('disc'), face: $('face'), facePct: $('facePct'), prog: document.querySelector('#ring .prog'),
    recent: $('recent'), slider: $('slider'), track: $('track'), belt: $('belt'), recPrev: $('recPrev'), recNext: $('recNext'), recDots: $('recDots'),
    installBox: $('installBox'), installBtn: $('installBtn'), fsBtn: $('fsBtn'), tapStart: $('tapStart'), revoked: $('revoked'), revNote: $('revNote'),
    start: $('start'), startTitle: $('startTitle'), startText: $('startText'), startBtn: $('startBtn'), startNote: $('startNote'),
    tokenBox: $('tokenBox'), tokenInput: $('tokenInput'), tokenSave: $('tokenSave'),
    gear: $('gear'), settings: $('settings'), setInfo: $('setInfo'),
    muteBtn: $('muteBtn'), setVoice: $('setVoice'), setName: $('setName'), setTest: $('setTest'), setVol: $('setVol'), setVolLabel: $('setVolLabel'), voiceInfo: $('voiceInfo')
};

const st = {
    token: '', cfg: null, people: [], rosterVersion: '', offset: 0, facing: 'user',
    fix: null, fixAt: 0, constantFix: false, inside: false, distance: null, fixes: [], anchor: null, acc: 0, weak: false, outN: 0, outSince: 0, geoKey: '',
    running: false, busy: false, flushing: false, deviceBad: false, syncFail: null,
    startKey: '', startArgs: [], cand: null, unknown: 0, cooldown: new Map(), resultTimer: 0, flashTimer: 0, resultActive: false, queueCount: 0, lastBox: null, faceOn: false, progress: 0, installEvent: null, tapped: false, gpsOn: false, camBad: false, camTime: -1, camStall: 0, camRetry: 0, camRecovering: false, revokedShown: false, fsAsked: false, audio: null, wake: null, started: false,
    recent: [], rcounts: { P: 0, A: 0, L: 0, LA: 0 }, rall: null, rsched: [], rsel: { schedule: 0, cats: [...CATS] }, rtimer: 0, rseq: 0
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

// The device token is kept in localStorage AND IndexedDB: if the browser clears one of them the installed kiosk still starts by itself.
async function saveToken(value) {
    st.token = value;
    try { localStorage.setItem(TOKEN_KEY, value); } catch { /* private mode */ }
    try { await kvSet('token', value); } catch { /* ignore */ }
}
async function forgetToken() {
    st.token = '';
    try { localStorage.removeItem(TOKEN_KEY); localStorage.removeItem(CONFIG_KEY); localStorage.removeItem(LOGO_KEY); localStorage.removeItem(RECENT_KEY); } catch { /* ignore */ }
    try { await kvSet('token', ''); } catch { /* ignore */ }
}
async function restoreToken() {
    let value = '';
    try { value = localStorage.getItem(TOKEN_KEY) || ''; } catch { /* ignore */ }
    if (!value) {
        try { value = (await kvGet('token')) || ''; } catch { /* ignore */ }
        if (value) { try { localStorage.setItem(TOKEN_KEY, value); } catch { /* ignore */ } }
    }
    return value;
}

// ---------------------------------------------------------------- small helpers

const ICON = {
    scan: '<svg viewBox="0 0 24 24"><path d="M4 9V5a1 1 0 0 1 1-1h4M15 4h4a1 1 0 0 1 1 1v4M20 15v4a1 1 0 0 1-1 1h-4M9 20H5a1 1 0 0 1-1-1v-4"/><circle cx="12" cy="10" r="3"/><path d="M6.5 18c1-3 3-4 5.5-4s4.5 1 5.5 4"/></svg>',
    closer: '<svg viewBox="0 0 24 24"><path d="M4 9V5h4M20 9V5h-4M4 15v4h4M20 15v4h-4"/><circle cx="12" cy="12" r="3"/></svg>',
    blink: '<svg viewBox="0 0 24 24"><path d="M2 12s3.6-7 10-7 10 7 10 7-3.6 7-10 7S2 12 2 12z"/><circle cx="12" cy="12" r="3"/></svg>',
    turn: '<svg viewBox="0 0 24 24"><path d="M8 7l-5 5 5 5M16 7l5 5-5 5M3 12h18"/></svg>',
    unknown: '<svg viewBox="0 0 24 24"><circle cx="12" cy="12" r="9"/><path d="M9.5 9a2.5 2.5 0 1 1 3.5 2.3c-.7.4-1 .9-1 1.7M12 17h.01"/></svg>',
    check: '<svg viewBox="0 0 24 24"><path d="M5 12.5l4.5 4.5L19 7"/></svg>',
    cross: '<svg viewBox="0 0 24 24"><path d="M6 6l12 12M18 6L6 18"/></svg>',
    bang: '<svg viewBox="0 0 24 24"><path d="M12 5v9M12 19v.01"/></svg>',
    queued: '<svg viewBox="0 0 24 24"><path d="M4 15v4h16v-4M12 4v11M8 8l4-4 4 4"/></svg>'
};
const HINT_ICON = { scan: 'scan', closer: 'closer', blink: 'blink', turn: 'turn', unknown: 'unknown', marked: 'check', again: 'unknown', hold: 'scan', sending: 'scan' };

/** The prompt above the picture (kind picks icon and colour): scan | closer | unknown | marked | again | blink | turn | hold | sending. */
function setHint(text, kind = 'scan') {
    if (el.hintText.textContent !== text) el.hintText.textContent = text;
    if (el.hint.dataset.kind !== kind) {
        el.hint.dataset.kind = kind;
        el.hintIcon.innerHTML = ICON[HINT_ICON[kind] || 'scan'];
    }
    // the prompt and the person's card share one place: the card wins while it is shown
    el.hint.hidden = !text || !el.result.hidden;
}

function banner(text, kind) {
    if (!text) { el.banner.hidden = true; return; }
    el.banner.hidden = false;
    el.banner.className = kind || '';
    el.banner.textContent = text;
}

function chip(node, text, kind) { node.querySelector('.t').textContent = text; node.className = 'chip ' + (kind || ''); }

/** Counters follow the language's digits (Bangla digits in bn). */
function num(n) { try { return Number(n).toLocaleString(getLang() === 'en' ? 'en-US' : 'bn-BD', { useGrouping: false }); } catch { return String(n); } }

function haversine(lat1, lon1, lat2, lon2) {
    const R = 6371000, rad = Math.PI / 180;
    const dLat = (lat2 - lat1) * rad, dLon = (lon2 - lon1) * rad;
    const a = Math.sin(dLat / 2) ** 2 + Math.cos(lat1 * rad) * Math.cos(lat2 * rad) * Math.sin(dLon / 2) ** 2;
    return 2 * R * Math.asin(Math.sqrt(a));
}

function serverNow() { return new Date(Date.now() + st.offset); }

/** Spoken announcements (see kiosk-voice.js); the beeps below are the fallback when no voice can speak. */
/** The natural voice (Azure neural / ElevenLabs incl. a cloned voice / VoiceStudio): the server makes and keeps the MP3 of each sentence, this tablet keeps what it heard (works offline). Off unless the school chose it. */
async function fetchLine(text, lang, warm) {
    const controller = new AbortController();
    const timer = setTimeout(() => controller.abort(), warm ? 20000 : 12000);
    try {
        const response = await fetch(API + '/tts', {
            method: 'POST',
            headers: { 'X-Face-Device': st.token, 'Content-Type': 'application/json' },
            body: JSON.stringify({ text, lang, warm: !!warm }),
            cache: 'no-store',
            signal: controller.signal
        });
        if (response.status === 200 && !warm) return { status: 200, blob: await response.blob(), fallback: response.headers.get('X-Voice-Fallback') === '1' };
        return { status: response.status };
    } catch {
        return { status: 0 };                  // offline / timeout
    } finally {
        clearTimeout(timer);
    }
}
const neural = createNeural({ fetchLine });
const voice = createVoice({
    getLang, tIn, storage: localStorage, neural,
    fallback: kind => (kind === 'ok' || kind === 'late' ? soundOk() : kind === 'dup' ? soundDup() : soundBad())
});

const WARM_KEY = 'face.kiosk.voiceWarm';
let warming = false;
/** The natural voice follows the config (also the cached one, so it keeps working offline); the fixed sentences (and, when the school wants it, everybody's name) are prepared in the background. */
function applyVoiceConfig() {
    const c = st.cfg || {};
    neural.configure({ provider: c.voiceProvider || '', tag: c.voiceTag || '', warm: !!c.voiceWarm });
    try { updateVoiceUi(); } catch { /* page not ready yet */ }
    warmVoice();
}
/** Asks the server to make the lines, one by one and slowly: the fixed sentences once per voice + language, the "thank you, name" lines once per roster version. */
async function warmVoice() {
    if (warming || !neural.active || !voice.cfg.on || !navigator.onLine || !st.token) return;
    warming = true;
    const tag = neural.tag, lang = getLang();
    let done = {};
    try { done = JSON.parse(localStorage.getItem(WARM_KEY) || '{}') || {}; } catch { /* corrupt: start again */ }
    const stop = () => neural.tag !== tag || !navigator.onLine || !voice.cfg.on || st.busy;
    const recent = at => at && Date.now() - at < 30 * 60000;          // an unfinished run is not repeated for half an hour
    try {
        const fixedMark = tag + '|' + lang;
        if (done.fixed !== fixedMark && !(done.fixedTry && done.fixedFor === fixedMark && recent(done.fixedTry))) {
            const lines = [], seen = new Set();
            for (const kind of ['ok', 'late', 'dup', 'bad', 'batLow']) { const l = voice.lineFor(kind, null); if (l && !seen.has(l.text)) { seen.add(l.text); lines.push(l); } }
            done.fixedTry = Date.now(); done.fixedFor = fixedMark;
            if (await neural.warm(lines, { gapMs: 400, shouldStop: stop }) === lines.length) done.fixed = fixedMark;
        }
        if (neural.warmNames && voice.cfg.name && st.people.length) {
            const nameMark = [tag, lang, st.rosterVersion].join('|');
            if (done.names !== nameMark && !(done.namesTry && done.namesFor === nameMark && recent(done.namesTry))) {
                const lines = [], seen = new Set();
                for (const p of st.people) {
                    const l = voice.lineFor('ok', p);
                    if (l && !seen.has(l.text)) { seen.add(l.text); lines.push(l); if (lines.length >= 1500) break; }
                }
                done.namesTry = Date.now(); done.namesFor = nameMark;
                if (await neural.warm(lines, { gapMs: 300, shouldStop: stop }) === lines.length) done.names = nameMark;
            }
        }
    } catch { /* the lines are made on demand anyway */ } finally {
        try { localStorage.setItem(WARM_KEY, JSON.stringify(done)); } catch { /* storage full */ }
        warming = false;
    }
}
/** A person is recognised: the "thank you, name" line is fetched now, so it is on the tablet by the time the punch is answered. */
function prefetchVoice(person) {
    if (!person || !voice.cfg.on || voice.cfg.muted || !neural.active) return;
    const k = person.t + ':' + person.id;
    if (st.preKey === k && Date.now() - st.preAt < 30000) return;
    st.preKey = k;
    st.preAt = Date.now();
    const line = voice.lineFor('ok', person);
    if (line) neural.prefetch(line.text, line.lang);
}

function beep(freqs, ms = 140, type = 'sine', gain = 0.25) {
    const ctx = st.audio;
    if (!ctx || voice.cfg.muted || voice.cfg.vol <= 0) return;
    gain *= voice.cfg.vol;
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

/** Colour of a result card / ring: ok = green, warn = amber (late, already marked, queued, unknown), bad = red. */
const TONE = { ok: 'ok', dup: 'warn', warn: 'warn', bad: 'bad' };

/** The banner: big icon, headline, the name in capitals, then class / role and the status. */
function showCard(tone, person, title, sub, message, icon) {
    el.result.hidden = false;
    el.result.className = 'tone-' + tone;
    el.rTitle.textContent = title || '';
    el.rName.textContent = person ? person.name : '';
    el.rSub.textContent = sub || '';
    el.rMsg.textContent = message || '';
    el.rSub.hidden = !sub;
    el.rMsg.hidden = !message;
    el.rDash.hidden = !(sub && message);
    el.rIcon.innerHTML = icon ? ICON[icon] : '';
    el.hint.hidden = true;
    fitResult();
}

function hideCard() {
    el.result.hidden = true;
    el.hint.hidden = !el.hintText.textContent;
}

/** A person is recognised and we wait (blink / turn / hold still): the card shows who it is and what to do. */
function showPending(person, message, icon) {
    if (st.resultActive) return;
    prefetchVoice(person);
    showCard('live', person, message, person.info || '', '', icon);
}

function clearPending() {
    if (st.resultActive || el.result.hidden) return;
    hideCard();
}

/** Voice for a result (or the beep when no voice is available). kind: ok | dup | warn | bad; warn with a person = saved offline = a success. */
function announce(kind, tone, person, opts) {
    const say = kind === 'ok' ? (tone === 'warn' ? 'late' : 'ok') : kind === 'dup' ? 'dup' : kind === 'bad' ? 'bad' : person ? 'ok' : '';
    if (say && voice.announce(say, person, opts)) return;
    if (voice.cfg.muted) return;
    if (kind === 'ok') soundOk(); else if (kind === 'dup') soundDup(); else soundBad();
}

/** title = the headline of the banner; message = the status after the dash (e.g. "present (09:12)"). late: the punch worked but it is not an on-time present (amber tick). */
function showResult(kind, person, title, sub, message, late, voiceOpts) {
    clearTimeout(st.resultTimer);
    const tone = kind === 'ok' && late ? 'warn' : TONE[kind] || 'bad';
    st.resultActive = true;
    showCard(tone, person, title, sub, message, tone === 'ok' ? 'check' : tone === 'bad' ? 'cross' : kind === 'warn' ? 'bang' : 'check');
    el.result.classList.toggle('shake', tone === 'bad');
    ringResult(tone, kind === 'warn' ? 'bang' : tone === 'bad' ? 'cross' : 'tick');
    flash(tone === 'warn' ? 'warn' : kind === 'ok' ? 'ok' : kind);
    announce(kind, tone, person, voiceOpts);
    st.resultTimer = setTimeout(() => {
        st.resultActive = false;
        hideCard();
        if (!st.faceOn) ringHide(); else ringMode('scan');
    }, RESULT_MS);
}

// ---------------------------------------------------------------- face ring (follows the face; fills with the recognition progress)

/** The brackets sit on the face inside the round window (the picture is cropped like object-fit: cover). */
function ringPlace(box) {
    if (!box || !el.video.videoWidth) return;
    st.lastBox = box;
    const W = el.disc.clientWidth, H = el.disc.clientHeight, vw = el.video.videoWidth, vh = el.video.videoHeight;
    if (!W || !H) return;
    const scale = Math.max(W / vw, H / vh);                       // object-fit: cover
    let cx = (box.x + box.width / 2) * scale + (W - vw * scale) / 2;
    const cy = (box.y + box.height / 2) * scale + (H - vh * scale) / 2;
    if (el.video.style.transform.includes('-1')) cx = W - cx;     // the front camera is mirrored
    const w = Math.min(box.width * scale * 1.5, W * 0.9), h = Math.min(box.height * scale * 1.6, H * 0.9);
    const f = el.face;
    f.style.width = w.toFixed(0) + 'px';
    f.style.height = h.toFixed(0) + 'px';
    f.style.left = Math.max(0, Math.min(W - w, cx - w / 2)).toFixed(0) + 'px';
    f.style.top = Math.max(0, Math.min(H - h, cy - h / 2)).toFixed(0) + 'px';
    f.classList.add('show');
}

function ringHide() { el.face.classList.remove('show'); st.lastBox = null; }

function camClass(add) { el.cam.className = el.cam.className.replace(/\b(m|mk)-\S+/g, '').trim() + ' ' + add; }

/** mode: scan (searching) | progress (pct) | unknown | marked. A result (green / amber / red) keeps the ring until its timer ends. */
function ringMode(mode, pct = 0) {
    if (st.resultActive) return;
    camClass('m-' + mode);
    if (!el.face.classList.contains('show') && st.lastBox) el.face.classList.add('show');
    if (mode === 'progress') {
        const p = Math.max(0, Math.min(100, Math.round(pct)));
        st.progress = p;
        el.prog.style.strokeDashoffset = String(100 - p);
        el.facePct.textContent = num(p) + '%';
    } else {
        el.prog.style.strokeDashoffset = '';
    }
}

function ringResult(tone, mark) {
    camClass('m-' + (tone === 'ok' ? 'ok' : tone === 'bad' ? 'bad' : 'warn') + ' mk-' + mark);
    el.prog.style.strokeDashoffset = '';
    el.facePct.textContent = num(100) + '%';
    if (st.lastBox) el.face.classList.add('show');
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
        applyVoiceConfig();
        syncLogo(r.json.logoVersion || '');
        const server = new Date(r.json.serverTime);
        if (!Number.isNaN(server.getTime())) st.offset = server.getTime() - Date.now();
        return true;
    }
    if (!st.cfg) {
        try { st.cfg = JSON.parse(localStorage.getItem(CONFIG_KEY) || 'null'); } catch { st.cfg = null; }
        if (st.cfg) applyVoiceConfig();           // offline start: the saved lines of the natural voice still play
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
    fitSchool();
    updateNet();
    updateBattery();
    updateGps();
    updateQueueChip();
    updateClock();
    renderRecent();
    updateVoiceUi();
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

function todayKey() { const d = serverNow(); return d.getFullYear() + '-' + String(d.getMonth() + 1).padStart(2, '0') + '-' + String(d.getDate()).padStart(2, '0'); }

/** One line for a punch result, built from its fields so it follows the language (the server's Bangla message is the last fallback). */
function punchText(r, person, statusOnly) {
    const name = statusOnly ? '' : r.name || (person && person.name) || '';
    const time = fmt12(r.time || '');
    if (r.outcome === 'Applied' || r.outcome === 'Duplicate') {
        const key = r.outcome === 'Duplicate' ? 'face.res.dup'
            : r.reason === 'Exit' ? 'face.res.exit'
            : r.attendance === 'Pre' ? 'face.res.pre'
            : r.attendance === 'Late' ? 'face.res.late' : 'face.res.lateAbs';
        let text = t(key, name, time);
        if (!time) text = text.replace(' ()', '');
        return statusOnly ? text.replace(/^\s*[—-]\s*/, '') : text;
    }
    if (r.reason && has('face.r.' + r.reason)) return t('face.r.' + r.reason);
    return r.message || '';
}

/** The schedule name of a punch (what the voice says), or empty when the server sent none (older server / offline queue). */
const scheduleName = r => (r.scheduleName || '').trim();

/** The schedule of a punch for the card: "Schedule: Night teacher", or with withKind "Schedule: Night teacher · Entry 6:36 PM" (same wording as My Punch). Empty when there is no name. */
function scheduleLine(r, withKind) {
    const sch = scheduleName(r);
    if (!sch) return '';
    const label = t('k.sch.label', sch);
    if (!withKind) return label;
    const time = fmt12(r.time || '');
    return label + ' · ' + t(r.reason === 'Exit' ? 'k.res.out' : 'k.res.in') + (time ? ' ' + time : '');
}

// ---------------------------------------------------------------- GPS (UI gate only; the server re-checks the distance)

/** The decision for one new fix. The accuracy-weighted average position of the last 45 s is measured (a tablet that stands still converges, a wild Wi-Fi fix hardly counts); going in is easy, going out needs proof (see the constants). */
function geoStep(fix) {
    const cfg = st.cfg;
    const now = Date.now();
    st.fixes.push({ latitude: fix.latitude, longitude: fix.longitude, accuracy: fix.accuracy, timestamp: fix.timestamp, at: fix.at || now });
    st.fixes = st.fixes.filter(f => now - f.at <= GEO_WINDOW_MS).slice(-40);
    if (!cfg || cfg.latitude == null || cfg.longitude == null) return;
    const usable = st.fixes.filter(f => (f.accuracy || 0) <= GEO_MAX_ACC_M);
    if (!usable.length) { st.weak = true; return; }       // only useless fixes: nothing new is decided
    let sw = 0, sla = 0, slo = 0, minAcc = Infinity;
    for (const f of usable) {
        const a = Math.max(f.accuracy || 0, 5), w = 1 / (a * a);
        sw += w; sla += w * f.latitude; slo += w * f.longitude;
        minAcc = Math.min(minAcc, a);
    }
    const radius = cfg.radiusMeters, acc = minAcc;      // the accuracy claimed is that of the best fix (errors of Wi-Fi / cell fixes repeat, so averaging does not make it better)
    const best = { latitude: sla / sw, longitude: slo / sw, accuracy: acc, timestamp: fix.timestamp };
    st.distance = haversine(best.latitude, best.longitude, cfg.latitude, cfg.longitude);
    st.acc = acc;
    st.weak = minAcc > Math.max(50, radius);      // every fix of the window is poor
    const gap = st.distance - Math.min(acc, GEO_BENEFIT_M);          // what the server measures
    if (gap <= radius && (st.inside || gap <= radius * GEO_ENTER)) {
        st.inside = true; st.anchor = best; st.outN = 0; st.outSince = 0;
        return;
    }
    if (gap <= radius || !st.inside) { st.outN = 0; st.outSince = 0; return; }     // between the two lines while outside: stay outside
    if (st.weak && st.distance - acc <= radius) return;             // weak fixes alone cannot prove that the tablet left, unless even the best case is outside
    st.outN++;
    st.outSince ||= now;
    if (st.outN >= GEO_OUT_COUNT && now - st.outSince >= GEO_OUT_MS) { st.inside = false; st.anchor = null; }
}

function updateGps() {
    const cfg = st.cfg;
    const fresh = st.fix && Date.now() - st.fixAt < GPS_STALE_MS;
    if (!fresh) {
        st.inside = false; st.anchor = null; st.fixes = [];
        chip(el.chipGps, t('k.gps.none'), 'warn');
        el.chipGps.title = '';
        return;
    }
    if (!cfg || cfg.latitude == null || cfg.longitude == null) {
        st.inside = false;
        chip(el.chipGps, t('k.gps.noLoc'), 'warn');
        el.chipGps.title = '';
        return;
    }
    const key = cfg.latitude + '|' + cfg.longitude + '|' + cfg.radiusMeters;
    if (key !== st.geoKey) {            // first run or the office moved the school point / changed the radius: decide again from the recent fixes
        st.geoKey = key; st.inside = false; st.anchor = null; st.outN = 0; st.outSince = 0;
        const recent = st.fixes; st.fixes = [];
        for (const f of recent) geoStep(f);
    }
    if (st.distance == null) { chip(el.chipGps, t('k.gps.none'), 'warn'); return; }
    const d = num(Math.round(st.distance)), a = num(Math.round(st.acc));
    chip(el.chipGps, st.inside ? t('k.gps.in', a) : t('k.gps.out', d, a), st.inside ? (st.weak ? 'warn' : 'ok') : 'bad');
    el.chipGps.title = t('k.gps.tip', d, a, num(Math.round(cfg.radiusMeters))) + (st.weak ? ' - ' + t('k.gps.weak') : '');
}

function startGps() {
    if (!navigator.geolocation || st.gpsOn) return;
    st.gpsOn = true;
    core.watchPosition(fix => {
        st.fix = fix;
        st.fixAt = Date.now();
        st.constantFix = !!fix.constantFix;
        geoStep(fix);
        updateGps();
    }, () => { updateGps(); });
}

/** The position a punch is sent with: the fix that put the tablet inside while it is inside (the server measures the very same fix), else the newest one. */
function punchFix() { return st.inside && st.anchor ? st.anchor : st.fix; }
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

// ---------------------------------------------------------------- revoked device: stop everything and say so clearly

function showRevoked() {
    if (st.revokedShown) return;
    st.revokedShown = true;
    st.running = false;
    st.cand = null;
    core.stopCamera(el.video);
    ringHide();
    banner('');
    el.revNote.textContent = '';
    el.revoked.hidden = false;
    el.tapStart.hidden = true;
    el.settings.hidden = true;
}

async function revokedRetry() {
    el.revNote.textContent = '';
    const ok = await loadConfig();
    if (st.deviceBad) { el.revNote.textContent = t('k.rev.still'); return; }
    st.revokedShown = false;
    el.revoked.hidden = true;
    if (ok || st.cfg) begin();
}

async function revokedNew() {
    if (!confirm(t('k.confirmReset'))) return;
    await forgetToken();
    location.reload();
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

/** How far recognition is, 0-100: a little for a face, more for a close match, the rest while the same person is held steady (and the live-face check). */
function progressOf(cand, distance, live) {
    const limit = st.cfg && st.cfg.maxDistance ? st.cfg.maxDistance : 0.5;
    const conf = Math.max(0, Math.min(1, 1 - distance / limit));
    const hold = Math.min(1, cand.frames / STABLE_FRAMES);
    const steady = live ? (hold + (cand.live.passed ? 1 : 0.15)) / 2 : hold;
    return 8 + 22 * conf + 70 * steady * (0.85 + 0.15 * conf) - (live && !cand.live.passed ? 6 : 0);
}

function noFace() {
    st.faceOn = false;
    st.cand = null;
    st.unknown = 0;
    clearPending();
    if (!st.resultActive) ringHide();
    el.app.classList.toggle('scanning', !st.resultActive && !punchBlock());
}

async function processFrame() {
    const faces = await core.detectAll(el.video);
    const block = punchBlock();
    banner(block, block ? 'bad' : '');
    if (faces.length === 0) {
        noFace();
        setHint(block ? '' : t('k.h.align'), 'scan');
        return;
    }
    const face = faces[0];
    st.faceOn = true;
    el.app.classList.remove('scanning');
    ringPlace(face.box);
    if (face.box.width < el.video.videoWidth * MIN_FACE_WIDTH) {
        st.cand = null;
        clearPending();
        ringMode('scan');
        setHint(block ? '' : t('k.h.closer'), 'closer');
        return;
    }
    if (block) { st.cand = null; clearPending(); ringHide(); setHint(''); return; }
    if (st.people.length === 0) { clearPending(); ringMode('unknown'); setHint(t('k.h.nobody'), 'unknown'); return; }

    const found = match(face.descriptor);
    if (!found) {
        st.cand = null;
        st.unknown++;
        clearPending();
        ringMode('unknown');
        setHint(t('k.h.unknown'), 'unknown');
        if (st.unknown === 12) {
            showResult('warn', null, t('k.r.unknown'), t('k.r.unknownSub'), '');
        }
        return;
    }
    st.unknown = 0;
    const person = found.person;
    const key = keyOf(person);
    const until = st.cooldown.get(key);
    if (until && until > Date.now()) {
        clearPending();
        ringMode('marked');
        setHint(t('k.h.marked', person.name), 'marked');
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
                clearPending();
                ringMode('scan');
                setHint(t('k.h.again'), 'again');
            } else {
                const turn = st.cfg.livenessMode === 'Turn';
                ringMode('progress', progressOf(cand, found.d, true));
                showPending(person, t(turn ? 'k.p.turn' : 'k.p.blink'), turn ? 'turn' : 'blink');
                setHint(t(turn ? 'k.h.turn' : 'k.h.blink', person.name), turn ? 'turn' : 'blink');
            }
            return;
        }
    }
    if (cand.frames < STABLE_FRAMES) {
        ringMode('progress', progressOf(cand, found.d, live));
        showPending(person, t('k.p.hold'), 'scan');
        setHint(t('k.h.found', person.name), 'hold');
        return;
    }

    st.cand = null;
    st.busy = true;
    ringMode('progress', 96);
    showPending(person, t('k.p.sending'), 'scan');
    try {
        await submitPunch(person, face, live ? true : null, found.d);
    } finally {
        st.busy = false;
    }
}

async function tick() {
    if (!st.running) return;
    if (st.deviceBad) { showRevoked(); return; }
    if (st.camBad) banner(t('k.cam.recover'), 'warn');
    const t0 = performance.now();
    try {
        if (!st.busy && el.video.readyState >= 2) await processFrame();
    } catch (error) {
        console.warn('frame failed', error);
    }
    setTimeout(tick, Math.max(120, 350 - (performance.now() - t0)));
}

// ---------------------------------------------------------------- punches: queue first, then send

async function submitPunch(person, face, livenessPassed, score) {
    const id = core.newGuid();
    const cfg = st.cfg || {};
    const mock = core.nativeMockLocation();
    // a clearly confident punch needs no picture (the server decides again and keeps one for a small audit sample); an old / cached config never skips
    const needImage = core.proofNeeded(id, score, cfg.proofSkipScore, cfg.proofSamplePercent, st.constantFix === true || mock === true);
    const rec = {
        id, t: person.t, pid: person.id, name: person.name,
        descriptor: core.descriptorToBase64(face.descriptor),
        image: needImage ? core.proofJpeg(el.video, face.box) : null,
        hash: core.faceHash(el.video, face.box),
        capturedAt: new Date().toISOString(),
        lat: punchFix().latitude, lon: punchFix().longitude, acc: punchFix().accuracy,
        live: livenessPassed, mock, constant: st.constantFix
    };
    await qPut(rec);                         // never lose a punch: it stays here until the server answered
    st.queueCount++;
    updateQueueChip();
    const outcome = await sendOne(rec);
    const sub = person.info || '';
    if (outcome.kind === 'done') {
        const r = outcome.result;
        const extra = r.lateArrived ? t('k.r.lateArrived') : '';
        const text = punchText(r, person, true);
        if (r.outcome === 'Applied') {
            const onTime = r.reason === 'Exit' || r.attendance === 'Pre';
            const sl = scheduleLine(r, false);
            showResult('ok', person, t(onTime ? 'k.scan.ok' : 'k.scan.late'), sub + extra, (sl ? sl + ' · ' : '') + (text || t('k.r.ok')), !onTime, { schedule: scheduleName(r), exit: r.reason === 'Exit', state: r.attendance });
            addRecent(person, r.reason === 'Exit' ? 'Exit' : onTime ? 'Pre' : 'Late', scheduleName(r));
            st.cooldown.set(keyOf(person), Date.now() + COOLDOWN_OK_MS);
        } else if (r.outcome === 'Duplicate') {
            showResult('dup', person, t('k.scan.dup'), sub, scheduleLine(r, true), false, { schedule: scheduleName(r), exit: r.reason === 'Exit', state: r.attendance });
            st.cooldown.set(keyOf(person), Date.now() + COOLDOWN_OK_MS);
        } else {
            showResult('bad', person, t('k.scan.bad'), sub, text || t('k.r.fail'));
            st.cooldown.set(keyOf(person), Date.now() + COOLDOWN_BAD_MS);
        }
    } else if (outcome.kind === 'auth') {
        banner(t('k.b.revoked'), 'bad');
        showResult('bad', person, t('k.scan.bad'), sub, t('k.r.revoked'));
    } else {
        showResult('warn', person, t('k.scan.queued'), t('k.r.queuedSub', sub, st.queueCount), failLabel(outcome.status === undefined ? st.syncFail : { status: outcome.status, reason: outcome.reason }));
        addRecent(person, 'Queued');
        st.cooldown.set(keyOf(person), Date.now() + COOLDOWN_OK_MS);
    }
}

/** Why the punches wait: no connection (0), too many requests (429) or the server failed (5xx / DbError / NoSchema). Shown on the chip and the queued card. */
function noteSyncFail(rec, status, reason) {
    st.syncFail = { status, reason };
    rec.tries = (rec.tries || 0) + 1;
    rec.lastStatus = status;
    qPut(rec).catch(() => { /* the punch stays as it was */ });
    updateQueueChip();
}
function failLabel(f) {
    if (!f) return '';
    if (f.status === 0) return t('k.fail.net');
    if (f.status === 429) return t('k.fail.busy');
    if (f.reason === 'NoSchema') return t('k.fail.schema');
    if (f.reason === 'DbError') return t('k.fail.db');
    return t('k.fail.server', num(f.status));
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
    if (r.status === 0 || r.status === 429 || r.status >= 500) {
        const reason = (r.json && r.json.reason) || '';
        noteSyncFail(rec, r.status, reason);
        return { kind: 'retry', status: r.status, reason };
    }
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
        let serverErrors = 0;
        st.syncFail = null;                       // this round tells why the rest still waits (set again by the first failure)
        for (const rec of items) {
            if (Date.now() - Date.parse(rec.capturedAt) > MAX_QUEUE_AGE_MS) {
                await qDel(rec.id);
                st.queueCount = Math.max(0, st.queueCount - 1);
                continue;
            }
            const outcome = await sendOne(rec);
            if (outcome.kind === 'done') continue;
            // no connection, rate limit or a refused token stop the round; a server error on one punch must not hold back the
            // punches behind it (one bad record used to block the whole queue), but three in a row mean the server is failing.
            if (outcome.kind === 'auth' || outcome.status === 0 || outcome.status === 429) break;
            if (++serverErrors >= 3) break;
        }
    } finally {
        st.flushing = false;
        updateQueueChip();
    }
}

/** The queue / failure badge exists only while something is wrong: punches waiting for the server. */
function updateQueueChip() {
    const waiting = st.queueCount > 0;
    el.chipQueue.hidden = !waiting;
    if (!waiting) { st.syncFail = null; el.chipQueue.querySelector('.t').textContent = ''; return; }
    const why = failLabel(st.syncFail);
    chip(el.chipQueue, why ? t('k.chip.queueErr', num(st.queueCount), why) : t('k.chip.queue', num(st.queueCount)), 'warn');
}

// ---------------------------------------------------------------- institution logo (header)

/**
 * One line of text that always fills its box: the font shrinks (down to minK x its CSS size) when the text is long and grows
 * (up to maxK x) when it is short; only when even the smallest size does not fit, the CSS ellipsis cuts it.
 * The node must be a nowrap block (overflow hidden) whose width does not depend on its text.
 */
function fitText(node, minK, maxK) {
    if (!node || node.hidden) return;
    node.style.fontSize = '';
    const base = parseFloat(getComputedStyle(node).fontSize) || 16;
    if (!node.clientWidth || !node.textContent) return;
    const fits = px => { node.style.fontSize = px + 'px'; return node.scrollWidth <= node.clientWidth; };
    let lo = Math.max(base * minK, Math.min(10, base)), hi = base * maxK;   // never below a readable 10px
    if (fits(hi)) { if (maxK === 1) node.style.fontSize = ''; return; }   // short: the biggest size fits
    if (!fits(lo)) return;                // very long: the smallest size stays, the ellipsis cuts the rest
    for (let i = 0; i < 8; i++) {         // longest size that still fits
        const mid = (lo + hi) / 2;
        if (fits(mid)) lo = mid; else hi = mid;
    }
    node.style.fontSize = (Math.floor(lo * 100) / 100) + 'px';
}

/** The institution name stays on ONE line: it shrinks (down to 62% of its CSS size) before it would be cut with an ellipsis. */
function fitSchool() { fitText(el.school, 0.62, 1); }

/** The three lines of the result banner (headline, name, class / role + status) each stay on ONE line, as large as they can be. */
function fitResult() {
    if (el.result.hidden) return;
    fitText(el.rTitle, 0.45, 1.25);
    fitText(el.rName, 0.4, 1.25);
    fitText(el.rLine, 0.45, 1.25);
}

function applyLogo() {
    let url = '';
    try { url = (JSON.parse(localStorage.getItem(LOGO_KEY) || 'null') || {}).url || ''; } catch { /* corrupt: no logo */ }
    if (!url) { el.logo.hidden = true; el.logo.removeAttribute('src'); return; }
    el.logo.src = url;
    el.logo.hidden = false;
}

/** The logo comes once per change (config carries only a version); it is shrunk to a small round-friendly picture and kept for offline starts. */
async function syncLogo(version) {
    if (st.logoBusy) return;
    st.logoBusy = true;
    try { await loadLogo(version); } finally { st.logoBusy = false; }
}

async function loadLogo(version) {
    let saved = null;
    try { saved = JSON.parse(localStorage.getItem(LOGO_KEY) || 'null'); } catch { /* corrupt */ }
    if (!version) {
        if (saved) { try { localStorage.removeItem(LOGO_KEY); } catch { /* ignore */ } applyLogo(); }
        return;
    }
    if (saved && saved.v === version && saved.url) return;
    try {
        const response = await fetch(API + '/logo', { headers: { 'X-Face-Device': st.token }, cache: 'no-store' });
        if (!response.ok) return;
        const bitmap = await createImageBitmap(await response.blob());
        const side = 192, scale = Math.min(1, side / Math.max(bitmap.width, bitmap.height));
        const canvas = document.createElement('canvas');
        canvas.width = Math.max(1, Math.round(bitmap.width * scale));
        canvas.height = Math.max(1, Math.round(bitmap.height * scale));
        canvas.getContext('2d').drawImage(bitmap, 0, 0, canvas.width, canvas.height);
        localStorage.setItem(LOGO_KEY, JSON.stringify({ v: version, url: canvas.toDataURL('image/png') }));
        applyLogo();
    } catch { /* no usable logo: the header shows the name only */ }
}

// ---------------------------------------------------------------- recent attendance marquee

const pad2 = n => String(n).padStart(2, '0');
const stateOf = v => (v === 'Exit' ? 'Exit' : v === 'Late' ? 'Late' : v === 'Late Abs' || v === 'LateAbs' ? 'LateAbs' : v === 'Abs' ? 'Abs' : v === 'Queued' ? 'Queued' : 'Pre');
const CAT_OF = { Pre: 'P', Exit: 'P', Queued: 'P', Late: 'L', LateAbs: 'LA', Abs: 'A' };
const TAG = { Pre: ['', 'k.tag.present'], Late: ['late', 'k.tag.late'], LateAbs: ['lateabs', 'k.tag.lateabs'], Abs: ['abs', 'k.tag.abs'], Exit: ['exit', 'k.tag.exit'], Queued: ['queued', 'k.tag.queued'] };

function loadFilter() {
    try {
        const f = JSON.parse(localStorage.getItem(FILTER_KEY) || 'null');
        if (f && Number.isInteger(f.schedule) && f.schedule >= 0 && Array.isArray(f.cats)) return { schedule: f.schedule, cats: CATS.filter(c => f.cats.includes(c)) };
    } catch { /* corrupt: defaults */ }
    return { schedule: 0, cats: [...CATS] };
}
function saveFilter() {
    try { localStorage.setItem(FILTER_KEY, JSON.stringify(st.rsel)); } catch { /* storage full */ }
}
const fmtNum = n => Number(n || 0).toLocaleString(getLang() === 'en' ? 'en-US' : 'bn-BD');

/** 24 hour 'HH:mm[:ss]' -> '6:36 PM' (same in every language; text that is not a time is returned as it came). */
function fmt12(hm) {
    const m = /^(\d{1,2}):(\d{2})(?::(\d{2}))?$/.exec((hm || '').trim());
    if (!m || +m[1] > 23 || +m[2] > 59) return hm || '';
    const h = +m[1];
    return (h % 12 || 12) + ':' + m[2] + (m[3] && m[3] !== '00' ? ':' + m[3] : '') + (h < 12 ? ' AM' : ' PM');
}

function fmtHm(hm) {
    const m = /^(\d{1,2}):(\d{2})/.exec(hm || '');
    if (!m) return '';
    try {
        return new Date(2000, 0, 1, +m[1], +m[2]).toLocaleTimeString(getLang() === 'en' ? 'en-US' : 'bn-BD', { hour: 'numeric', minute: '2-digit', hour12: true }).replace(/[\s\u202f]+/g, ' ');
    } catch { return m[1] + ':' + m[2]; }
}

function loadRecentCache() {
    try {
        const saved = JSON.parse(localStorage.getItem(RECENT_KEY) || 'null');
        if (saved && saved.d === todayKey() && Array.isArray(saved.items)) {
            st.recent = saved.items.slice(0, RECENT_MAX);
            if (saved.counts && saved.sel && saved.sel.schedule === st.rsel.schedule) st.rcounts = saved.counts;
            if (Array.isArray(saved.sched)) st.rsched = saved.sched;
            if (saved.all) st.rall = saved.all;
            return;
        }
    } catch { /* corrupt: start empty */ }
    st.recent = [];
}

function saveRecent() {
    try {
        localStorage.setItem(RECENT_KEY, JSON.stringify({ d: todayKey(), items: st.recent.map(({ fresh, ...rest }) => rest), counts: st.rcounts, sel: st.rsel, sched: st.rsched, all: st.rall }));
    } catch { /* storage full */ }
}

/** A successful punch at this gate goes to the front of the slider at once (the server list only refreshes it later). */
function addRecent(person, state, scheduleName) {
    const now = serverNow();
    const item = { key: keyOf(person), t: person.t, id: person.id, name: person.name, info: person.info || '', state, cat: CAT_OF[state] || 'P', sch: -1, schName: scheduleName || '', local: true, ts: now.getTime(), hm: pad2(now.getHours()) + ':' + pad2(now.getMinutes()), fresh: true };
    st.recent = dedupeRecent([item, ...st.recent.filter(x => x.key !== item.key)]);   // one card per person: the latest state replaces the earlier one
    saveRecent();
    renderRecent(true);
    if (state !== 'Queued') scheduleRecentReload();     // the server list and the counts catch up a moment later
}

function scheduleRecentReload() {
    clearTimeout(st.rtimer);
    st.rtimer = setTimeout(loadRecent, 1500);
}

/** Query of the slider: the selected schedule (0 = all) and the ticked states (nothing ticked = '-'; all four = no filter). */
function recentQuery() {
    const sel = st.rsel;
    return '/recent?take=' + RECENT_FETCH + '&schedule=' + sel.schedule + (sel.cats.length === CATS.length ? '' : '&states=' + (sel.cats.length ? sel.cats.join(',') : '-'));
}

const normCounts = c => ({ P: +(c && c.p) || +(c && c.P) || 0, A: +(c && c.a) || +(c && c.A) || 0, L: +(c && c.l) || +(c && c.L) || 0, LA: +(c && c.la) || +(c && c.LA) || 0 });

/** Today's attendance of the whole institution by schedule (this gate, other gates, phones, the server's auto-absent) with real counts. Names come with it, photos from the roster. */
async function loadRecent() {
    if (!st.token || !navigator.onLine) return;
    const seq = ++st.rseq;
    const asked = st.rsel.schedule;
    const r = await api(recentQuery(), { timeout: 12000 });
    if (seq !== st.rseq || r.status !== 200 || !r.json || r.json.error) return;   // a newer request is on its way / failed
    const merged = new Map();
    for (const i of r.json.items || []) {
        const key = i.t + ':' + i.id;
        const state = stateOf(i.state);
        merged.set(key, { key, t: i.t, id: i.id, name: i.name, info: i.info || '', state, cat: CATS.includes(i.cat) ? i.cat : (CAT_OF[state] || 'P'), sch: i.sch || 0, ts: Date.parse(i.time) || 0, hm: ((/T(\d{2}:\d{2})/.exec(i.time || '')) || [])[1] || '' });
    }
    if (asked === 0) {
        for (const x of st.recent) {
            if (!x.local) continue;      // only this gate's own just-added cards outlive a server answer, and only while they are newer
            const y = merged.get(x.key);
            if (!y || (x.ts > y.ts + 120000 && x.state !== 'Queued')) merged.set(x.key, x);   // the server row of the same punch is within seconds of it and wins
        }
    }
    st.recent = dedupeRecent([...merged.values()]);
    const counts = r.json.counts ? normCounts(r.json.counts) : (() => { const c = { P: 0, A: 0, L: 0, LA: 0 }; for (const x of st.recent) c[x.cat]++; return c; })();
    st.rcounts = counts;
    if (asked === 0) st.rall = counts;
    st.rsched = (r.json.schedules || []).map(x => ({ id: x.id, name: x.name || '', start: x.start || '', counts: normCounts(x.counts) }));
    if (st.rsel.schedule !== 0 && !st.rsched.some(x => x.id === st.rsel.schedule)) {
        st.rsel.schedule = 0;            // the schedule is gone (new day, changed): back to all
        saveFilter();
        saveRecent();
        loadRecent();
        return;
    }
    saveRecent();
    renderRecent(false);
}

/** One card per person (type + id): the latest punch of the person decides the tag and the time. */
function dedupeRecent(list) {
    const byPerson = new Map();
    for (const x of list) {
        const known = byPerson.get(x.key);
        if (!known || x.ts >= known.ts) byPerson.set(x.key, x);
    }
    return [...byPerson.values()].sort((a, b) => b.ts - a.ts).slice(0, RECENT_MAX);
}

function recentCard(x) {
    const [cls, key] = TAG[x.state] || TAG.Pre;
    const card = document.createElement('div');
    card.className = 'rc ' + cls + (x.fresh ? ' fresh' : '');
    card.title = x.name + (x.info ? ' · ' + x.info : '');
    const ph = document.createElement('div');
    ph.className = 'ph';
    const person = st.people.find(p => p.t === x.t && p.id === x.id);
    if (person && person.thumb) {
        const img = document.createElement('img');
        img.alt = '';
        img.src = 'data:image/jpeg;base64,' + person.thumb;
        ph.append(img);
    } else {
        const ini = document.createElement('span');
        ini.className = 'ini';
        ini.textContent = Array.from(x.name.trim())[0] || '?';
        ph.append(ini);
    }
    const tag = document.createElement('span');
    tag.className = 'tag';
    tag.textContent = t(key);
    const tm = document.createElement('span');
    tm.className = 'tm';
    tm.textContent = fmtHm(x.hm);
    ph.append(tag, tm);
    const nm = document.createElement('div');
    nm.className = 'nm';
    nm.textContent = x.name;
    card.append(ph, nm);
    if (x.info) {                              // landscape / TV layout: the class / role line under the name
        const inf = document.createElement('div');
        inf.className = 'inf';
        inf.textContent = x.info;
        card.append(inf);
    }
    // the schedule, as small text, only when the school has more than one (a single schedule says nothing)
    const schName = x.schName || (st.rsched.find(s => s.id === x.sch) || {}).name || '';
    if (schName && st.rsched.length > 1) {
        const sc = document.createElement('div');
        sc.className = 'sc';
        sc.textContent = t('k.sch.label', schName);
        card.append(sc);
        card.title += ' · ' + t('k.sch.label', schName);
    }
    return card;
}

const MARQUEE_PX_PER_S = 38;      // slow enough to read a name, fast enough to feel alive
const MARQUEE_RESUME_MS = 2500;   // after a touch / hold the belt waits a moment, then moves on
const reduceMotion = window.matchMedia ? window.matchMedia('(prefers-reduced-motion: reduce)') : { matches: false, addEventListener() { } };
const mq = { off: 0, period: 0, count: 0, dot: -1, sign: -1, held: false, resumeAt: 0, last: 0, raf: 0 };
const DOTS_MAX = 8;

/** The ticked states and the selected schedule (a card of this gate that the server has not confirmed yet only belongs to "all schedules"). */
function visibleRecent(x) {
    const sel = st.rsel;
    return sel.cats.includes(x.cat || CAT_OF[x.state] || 'P') && (sel.schedule === 0 || x.sch === sel.schedule);
}

function renderRecentFilters() {
    const options = [{ id: 0, label: t('k.rf.all') }, ...st.rsched.map(x => ({ id: x.id, label: (x.name || ('#' + x.id)) + (x.start ? ' · ' + fmtHm(x.start) : '') }))];
    const key = getLang() + '|' + options.map(o => o.id + ':' + o.label).join('|');
    if (el.recSchedule.dataset.key !== key) {
        el.recSchedule.replaceChildren(...options.map(o => { const op = document.createElement('option'); op.value = String(o.id); op.textContent = o.label; return op; }));
        el.recSchedule.dataset.key = key;
    }
    el.recSchedule.value = String(st.rsel.schedule);
    el.recSchedule.setAttribute('aria-label', t('k.rf.schedule'));
    const sch = st.rsched.find(x => x.id === st.rsel.schedule);
    const counts = st.rsel.schedule === 0 ? (st.rall || st.rcounts) : (sch && sch.counts) || st.rcounts;
    for (const box of el.recChecks.querySelectorAll('input[data-cat]')) {
        const cat = box.dataset.cat;
        box.checked = st.rsel.cats.includes(cat);
        const badge = box.parentElement.querySelector('.fn');
        badge.textContent = fmtNum(counts[cat]);
        box.parentElement.setAttribute('title', t('k.rf.' + cat.toLowerCase()) + ': ' + fmtNum(counts[cat]));
    }
}

function onFilterChange() {
    st.rsel = { schedule: +el.recSchedule.value || 0, cats: CATS.filter(c => el.recChecks.querySelector('input[data-cat="' + c + '"]').checked) };
    saveFilter();
    saveRecent();
    mq.off = 0;
    renderRecent(true);
    loadRecent();
}

function renderRecent(toStart) {
    const all = st.recent = dedupeRecent(st.recent);
    const list = all.filter(visibleRecent);
    renderRecentFilters();
    el.belt.replaceChildren();
    if (!list.length) {
        const empty = document.createElement('div');
        empty.className = 'recEmpty';
        empty.textContent = t(all.length || st.rcounts.P + st.rcounts.A + st.rcounts.L + st.rcounts.LA ? 'k.recent.none' : 'k.recent.empty');
        el.belt.append(empty);
    } else {
        for (const x of list) el.belt.append(recentCard(x));
    }
    const note = document.getElementById('recNote');          // landscape / TV layout: the empty-state pill in the filters card
    if (note) { const none = el.belt.querySelector('.recEmpty'); note.hidden = !none; note.textContent = none ? none.textContent : ''; }
    if (toStart) mq.off = 0;                 // a new punch is at the front: show it from the start
    layoutMarquee();
    if (list.some(x => x.fresh)) setTimeout(() => list.forEach(x => { x.fresh = false; }), 1800);
}

/**
 * The belt always moves while there is at least one card: the row is repeated until it is wider than the track plus one row,
 * and the belt travels exactly one row length before it wraps, so the loop has no seam with 1, 3 or 30 cards.
 * (Reduced-motion phones, e.g. with animations switched off, still get it, only slower: a gate display has to stay alive.)
 */
function layoutMarquee() {
    el.belt.querySelectorAll('.rc.copy').forEach(node => node.remove());
    const cards = Array.from(el.belt.querySelectorAll('.rc'));
    mq.count = cards.length;
    mq.sign = getComputedStyle(document.documentElement).direction === 'rtl' ? 1 : -1;   // against the reading direction
    el.belt.style.transform = '';
    mq.period = 0;
    mq.count = 0;
    el.track.classList.toggle('still', !cards.length);
    if (!cards.length) return;
    const gap = parseFloat(getComputedStyle(el.belt).columnGap) || 8;
    const trackW = el.track.clientWidth;
    const probe = cards[0].getBoundingClientRect();
    const row = cards.length * (probe.width + gap);
    const copies = Math.max(1, Math.ceil(trackW / row));     // extra rows so the track is always full
    for (let i = 0; i < copies; i++) {
        for (const card of cards) {
            const copy = card.cloneNode(true);
            copy.classList.add('copy');
            copy.classList.remove('fresh');
            copy.setAttribute('aria-hidden', 'true');
            el.belt.append(copy);
        }
    }
    // the exact distance between a card and its copy (fractional widths included), so the wrap-around is pixel-perfect
    mq.period = Math.abs(el.belt.querySelector('.rc.copy').getBoundingClientRect().left - cards[0].getBoundingClientRect().left);
    mq.off = mq.off % mq.period;
    applyMarquee();
    updateDots();
}

/** Big-screen (TV) layout only, the buttons are hidden elsewhere: one card forward / back, then the belt runs on again. */
function nudgeMarquee(dir) {
    if (!mq.period || !mq.count) return;
    const step = mq.period / mq.count;
    mq.off = (((mq.off + dir * step) % mq.period) + mq.period) % mq.period;
    mq.resumeAt = performance.now() + MARQUEE_RESUME_MS;
    applyMarquee();
    updateDots();
}

/** The dots show where the belt is (at most 8 dots; with more cards each dot stands for a group). */
function updateDots() {
    const n = mq.period ? Math.min(mq.count, DOTS_MAX) : 0;
    const box = el.recDots;
    if (!box) return;
    if (box.childElementCount !== n) {
        box.replaceChildren(...Array.from({ length: n }, () => document.createElement('i')));
        mq.dot = -1;
    }
    if (!n) return;
    const idx = Math.min(n - 1, Math.floor((mq.off / mq.period) * n));
    if (idx === mq.dot) return;
    mq.dot = idx;
    Array.from(box.children).forEach((d, i) => d.classList.toggle('on', i === idx));
}

function applyMarquee() { el.belt.style.transform = 'translate3d(' + (mq.sign * mq.off).toFixed(2) + 'px,0,0)'; }

function marqueeFrame(ts) {
    mq.raf = requestAnimationFrame(marqueeFrame);
    const dt = Math.min(0.1, (ts - (mq.last || ts)) / 1000);
    mq.last = ts;
    if (!mq.period || mq.held || document.hidden || ts < mq.resumeAt) return;
    mq.off = (mq.off + (reduceMotion.matches ? MARQUEE_PX_PER_S * 0.6 : MARQUEE_PX_PER_S) * dt) % mq.period;
    applyMarquee();
    updateDots();
}

function wireSlider() {
    const hold = () => { mq.held = true; };
    const release = () => { mq.held = false; mq.resumeAt = performance.now() + MARQUEE_RESUME_MS; };
    el.track.addEventListener('pointerdown', hold);
    el.track.addEventListener('touchstart', hold, { passive: true });
    el.track.addEventListener('pointerenter', e => { if (e.pointerType === 'mouse') hold(); });
    ['pointerup', 'pointercancel', 'pointerleave', 'touchend', 'touchcancel'].forEach(name => el.track.addEventListener(name, release));
    el.recPrev.addEventListener('click', () => nudgeMarquee(-1));
    el.recNext.addEventListener('click', () => nudgeMarquee(1));
    if ('ResizeObserver' in window) new ResizeObserver(layoutMarquee).observe(el.track);
    window.addEventListener('resize', layoutMarquee);
    if (reduceMotion.addEventListener) reduceMotion.addEventListener('change', layoutMarquee);
    if (!mq.raf) mq.raf = requestAnimationFrame(marqueeFrame);
}

// ---------------------------------------------------------------- start / housekeeping

function updateClock() {
    const now = serverNow();
    const locale = getLang() === 'en' ? 'en-US' : 'bn-BD';
    try {
        const parts = new Intl.DateTimeFormat(locale, { hour: '2-digit', minute: '2-digit', second: '2-digit', hour12: true }).formatToParts(now);
        const get = type => (parts.find(p => p.type === type) || { value: '' }).value;
        el.clockHm.textContent = get('hour') + ':' + get('minute');
        el.clockSec.textContent = ':' + get('second');
        el.clockAp.textContent = get('dayPeriod');
        el.date.textContent = now.toLocaleDateString(locale, { weekday: 'long', day: 'numeric', month: 'long', year: 'numeric' }).replace(/^([^,]+,)\s+/, '$1\n');
    } catch {
        el.clockHm.textContent = now.toTimeString().slice(0, 5);
        el.clockSec.textContent = ':' + now.toTimeString().slice(6, 8);
        el.clockAp.textContent = '';
        el.date.textContent = now.toDateString();
    }
    const skew = Math.abs(st.offset);
    el.clock.title = skew > 120000 ? t('k.clockSkew') : '';
}

function updateNet() {
    chip(el.chipNet, navigator.onLine ? t('k.chip.net') : t('k.chip.noNet'), navigator.onLine ? 'ok' : 'warn');
}

/**
 * Battery chip (Battery Status API: Chrome / Edge / Android). Without the API (iOS / Safari / Firefox) or when the browser refuses it the chip simply stays hidden.
 * Green while charging or above 30 %, amber at 30 % or less, red with a gentle pulse at 15 % or less when not charging. One spoken warning (the voice honours the sound toggle)
 * when it falls to 15 % unplugged; it is armed again after charging or once the level is back above 20 %.
 */
const BAT_WARN = 0.30, BAT_LOW = 0.15, BAT_REARM = 0.20;
const bat = { api: null, warned: false };
function updateBattery() {
    const b = bat.api, node = el.chipBat;
    if (!node) return;
    if (!b || typeof b.level !== 'number' || !isFinite(b.level)) { node.hidden = true; node.parentElement?.classList.remove('has-bat'); return; }
    const level = Math.max(0, Math.min(1, b.level));
    const pct = Math.round(level * 100), charging = !!b.charging;
    const kind = charging ? 'ok' : level <= BAT_LOW ? 'bad' : level <= BAT_WARN ? 'warn' : 'ok';
    node.hidden = false;
    node.parentElement?.classList.add('has-bat');
    node.className = 'chip bat ' + kind + (charging ? ' chg' : '') + (kind === 'bad' ? ' crit' : '');
    node.querySelector('.t').textContent = num(pct) + '%';
    node.querySelector('.lvl')?.setAttribute('width', (level > 0 ? Math.max(1.2, 13.4 * level) : 0).toFixed(2));
    node.title = t(charging ? 'k.bat.charging' : kind === 'ok' ? 'k.bat.title' : 'k.bat.low', num(pct));
    if (charging || level > BAT_REARM) bat.warned = false;
    else if (kind === 'bad' && !bat.warned) { bat.warned = true; try { voice.announce('batLow', null); } catch { /* voice is optional */ } }
}
async function initBattery() {
    try {
        if (typeof navigator.getBattery !== 'function') return;
        bat.api = await navigator.getBattery();
        bat.api.addEventListener('levelchange', updateBattery);
        bat.api.addEventListener('chargingchange', updateBattery);
        updateBattery();
    } catch { /* not allowed / not supported: no chip */ }
}

async function pollConfig() {
    if (!navigator.onLine) return;
    const previous = st.rosterVersion;
    const ok = await loadConfig();
    if (st.deviceBad && st.running) showRevoked();
    if (!st.wake || st.wake.released) keepAwake();
    if (ok) {
        el.school.textContent = st.cfg.schoolName || t('k.title');
        fitSchool();
        if (st.cfg.rosterVersion && st.cfg.rosterVersion !== previous) await loadRoster(true);
        updateGps();
        loadRecent();
    }
}

async function keepAwake() {
    try {
        if ('wakeLock' in navigator && document.visibilityState === 'visible') {
            st.wake = await navigator.wakeLock.request('screen');
            st.wake.addEventListener('release', () => { if (document.visibilityState === 'visible') setTimeout(keepAwake, 1000); });
        }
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
            el.start.hidden = true;
            st.revokedShown = false;
            showRevoked();
            return;
        }
        if (!st.cfg) {
            setStartNote(online ? '' : t('k.s.needNet'));
            setStartText('k.s.noCfg');
            return;
        }
        el.school.textContent = st.cfg.schoolName || t('k.title');
        fitSchool();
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
        watchCamera();
        await core.loadLib();
        setStartText('k.s.roster');
        await loadRoster(false);
        renderRecent(false);          // photos come from the roster
        loadRecent();
        warmVoice();                  // natural voice: prepare the fixed lines / the names in the background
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
            setInterval(updateBattery, 30000);
            setInterval(cameraWatchdog, CAM_WATCH_MS);
        }
        st.running = true;
        setHint(t('k.h.align'), 'scan');
        el.app.classList.add('scanning');
        updateFsUi();
        updateClock();
        flush();
        tick();
        needGesture();
    } catch (error) {
        console.error(error);
        setStartNote(t('k.s.failed', error.message || error));
        setStartText('k.s.retry');
    } finally {
        el.startBtn.disabled = false;
    }
}

// ---------------------------------------------------------------- camera watchdog (a stream that ends or freezes is restarted by itself)

function watchCamera() {
    const stream = el.video.srcObject;
    const track = stream && stream.getVideoTracks && stream.getVideoTracks()[0];
    if (track) track.addEventListener('ended', () => { if (st.running) recoverCamera(); });
}

async function recoverCamera() {
    if (st.camRecovering || !st.running) return;
    st.camRecovering = true;
    st.camBad = true;
    try {
        await core.startCamera(el.video, st.facing);
        el.video.style.transform = st.facing === 'user' ? 'scaleX(-1)' : 'none';
        watchCamera();
        st.camBad = false;
        st.camRetry = 0;
        st.camStall = 0;
        banner('');
    } catch (error) {
        st.camRetry++;           // the next watchdog round tries again
        console.warn('camera restart failed', error);
    } finally {
        st.camRecovering = false;
    }
}

function cameraWatchdog() {
    if (!st.running || st.camRecovering) return;
    const stream = el.video.srcObject;
    const track = stream && stream.getVideoTracks && stream.getVideoTracks()[0];
    const live = track && track.readyState === 'live';
    const moved = el.video.currentTime !== st.camTime;
    st.camTime = el.video.currentTime;
    st.camStall = live && !el.video.paused && moved ? 0 : st.camStall + 1;
    if (!live || st.camStall >= 2) recoverCamera();
    else if (el.video.paused) el.video.play().catch(() => { });
}

// ---------------------------------------------------------------- full screen, sound and install

const isInstalled = () => ['fullscreen', 'standalone'].some(m => window.matchMedia && window.matchMedia(`(display-mode: ${m})`).matches) || navigator.standalone === true;
const isFull = () => !!document.fullscreenElement || isInstalled();

async function goFull() {
    st.tapped = true;
    voice.unlock();
    try { st.audio ??= new (window.AudioContext || window.webkitAudioContext)(); if (st.audio.state !== 'running') await st.audio.resume(); } catch { /* no audio */ }
    if (!document.fullscreenElement) { try { await document.documentElement.requestFullscreen?.({ navigationUI: 'hide' }); } catch { /* not allowed */ } }
    updateFsUi();
}

function updateFsUi() {
    const full = isFull();
    el.fsBtn.hidden = full || !st.running;
    const soundOff = !st.audio || st.audio.state !== 'running' || (voice.usable() && voice.cfg.on && !voice.cfg.muted && !voice.unlocked);
    el.tapStart.hidden = !st.running || st.tapped || (full && !soundOff) || st.revokedShown;
}

/** After an automatic start: one big tap is shown only when the browser still wants a gesture (full screen / sound). */
function needGesture() {
    try { st.audio ??= new (window.AudioContext || window.webkitAudioContext)(); } catch { /* no audio */ }
    updateFsUi();
}

function updateInstallUi() {
    el.installBox.hidden = isInstalled();
    el.installBtn.hidden = !st.installEvent;
}

function wireInstall() {
    window.addEventListener('beforeinstallprompt', event => {
        event.preventDefault();
        st.installEvent = event;
        updateInstallUi();
    });
    window.addEventListener('appinstalled', () => {
        st.installEvent = null;
        el.installBox.hidden = false;
        el.installBtn.hidden = true;
        setStartNote(t('k.installed'));
    });
    el.installBtn.addEventListener('click', async () => {
        const event = st.installEvent;
        if (!event) return;
        event.prompt();
        try { await event.userChoice; } catch { /* ignore */ }
        st.installEvent = null;
        updateInstallUi();
    });
    updateInstallUi();
}

// ---------------------------------------------------------------- voice settings (gear) and the speaker button

function updateVoiceUi() {
    const c = voice.cfg;
    el.app.classList.toggle('muted', c.muted);
    el.muteBtn.title = c.muted ? t('k.v.muted') : t('k.v.mute');
    el.muteBtn.setAttribute('aria-pressed', String(c.muted));
    el.setVoice.textContent = t(c.on ? 'k.v.on' : 'k.v.off');
    el.setVoice.classList.toggle('off', !c.on);
    el.setName.textContent = t(c.name ? 'k.v.nameOn' : 'k.v.nameOff');
    el.setName.classList.toggle('off', !c.name);
    el.setVol.value = String(Math.round(c.vol * 100));
    el.setVolLabel.textContent = t('k.v.vol', num(Math.round(c.vol * 100)));
    const d = voice.describe();
    const provider = { azure: 'Azure', elevenlabs: 'ElevenLabs', voicestudio: 'VoiceStudio' }[d.neural] || d.neural;
    el.voiceInfo.textContent = c.muted ? t('k.v.muted')
        : d.neural ? t(d.neuralStatus === 'down' ? 'k.v.neuralDown' : 'k.v.neural', provider)
        : !d.supported || d.count === 0 ? t('k.v.none')
        : getLang() === 'bn' && !d.bn ? t('k.v.noBn') + (d.en ? ' (' + d.en + ')' : '')
        : t('k.v.using', getLang() === 'bn' ? d.bn : d.en);
}

function wireVoice() {
    el.muteBtn.addEventListener('click', () => { voice.unlock(); voice.setMuted(!voice.cfg.muted); updateVoiceUi(); });
    el.setVoice.addEventListener('click', () => { voice.setOn(!voice.cfg.on); updateVoiceUi(); });
    el.setName.addEventListener('click', () => { voice.setName(!voice.cfg.name); updateVoiceUi(); });
    el.setVol.addEventListener('input', () => { voice.setVol(Number(el.setVol.value) / 100); updateVoiceUi(); });
    el.setTest.addEventListener('click', () => {
        voice.unlock();
        const r = voice.test({ t: 'S', id: 0, name: t('k.v.testName') });
        if (!r.ok) { soundOk(); }
        updateVoiceUi();
    });
    // the voice list of some browsers arrives a moment after the page
    try { speechSynthesis.addEventListener('voiceschanged', updateVoiceUi); } catch { /* no speech */ }
}

function wireUi() {
    wireVoice();
    el.startBtn.addEventListener('click', async () => {
        await goFull();
        begin();
    });
    el.tapStart.addEventListener('click', goFull);
    el.fsBtn.addEventListener('click', goFull);
    document.addEventListener('fullscreenchange', updateFsUi);
    $('revRetry').addEventListener('click', revokedRetry);
    $('revNew').addEventListener('click', revokedNew);
    wireInstall();
    el.tokenSave.addEventListener('click', async () => {
        const value = el.tokenInput.value.trim();
        if (!value) return;
        await saveToken(value);
        el.tokenInput.value = '';
        st.deviceBad = false;
        begin();
    });
    // first tap anywhere wakes the audio (autoplay rules) and asks for full screen once
    document.addEventListener('pointerup', async () => {
        voice.unlock();
        try { st.audio ??= new (window.AudioContext || window.webkitAudioContext)(); if (st.audio.state !== 'running') await st.audio.resume(); } catch { /* no audio */ }
        if (!st.fsAsked && st.running && !isFull()) { st.fsAsked = true; await goFull(); } else updateFsUi();
    }, { passive: true });

    // settings: long press on the gear (so a child cannot reset the tablet by accident)
    let pressTimer = 0;
    el.gear.addEventListener('pointerdown', () => { pressTimer = setTimeout(openSettings, 900); });
    ['pointerup', 'pointerleave', 'pointercancel'].forEach(e => el.gear.addEventListener(e, () => clearTimeout(pressTimer)));
    $('langBtn').addEventListener('click', switchLang);
    $('setLang').addEventListener('click', switchLang);
    $('setClose').addEventListener('click', () => { el.settings.hidden = true; });
    $('setFull').addEventListener('click', goFull);
    $('setCam').addEventListener('click', async () => {
        st.facing = st.facing === 'user' ? 'environment' : 'user';
        try {
            await core.startCamera(el.video, st.facing);
            el.video.style.transform = st.facing === 'user' ? 'scaleX(-1)' : 'none';
        } catch (error) { setHint(error.message, 'unknown'); }
    });
    $('setRoster').addEventListener('click', async () => { await loadConfig(); await loadRoster(true); await loadRecent(); openSettings(); });
    $('setFlush').addEventListener('click', async () => { await flush(); openSettings(); });
    $('setReset').addEventListener('click', async () => {
        if (!confirm(t('k.confirmReset'))) return;
        await forgetToken();
        location.reload();
    });
    window.addEventListener('online', () => { updateNet(); pollConfig(); flush(); });
    window.addEventListener('offline', updateNet);
    document.addEventListener('visibilitychange', () => {
        if (document.visibilityState === 'visible') {
            keepAwake();
            if (el.video.paused && el.video.srcObject) el.video.play().catch(() => { });
            cameraWatchdog();
        }
    });
}

async function openSettings() {
    if (st.revokedShown) return;
    const items = await qAll();
    st.queueCount = items.length;
    updateQueueChip();
    const cfg = st.cfg || {};
    el.setInfo.textContent = t('k.info', cfg.deviceName || '', st.people.length, st.rosterVersion || '-', items.length, Math.round(st.offset / 1000))
        + (st.distance != null ? t('k.infoDist', Math.round(st.distance)) + (st.cfg && st.cfg.radiusMeters ? ' / ' + Math.round(st.cfg.radiusMeters) + ' m' : '') : '');
    el.settings.hidden = false;
}

(async function boot() {
    pickLang();                 // before the token is taken out of the address: that also drops ?lang=
    const match = /[#&]t=([^&]+)/.exec(location.hash);
    if (match) {
        await saveToken(decodeURIComponent(match[1]));      // first open from the setup link / QR: keep the token on this device
        history.replaceState(null, '', location.pathname);    // the token must not stay in the address bar
    } else {
        st.token = await restoreToken();                      // every later launch (home-screen icon) has no token in the address
    }
    core.setLang(getLang());
    st.rsel = loadFilter();
    loadRecentCache();
    el.recSchedule.addEventListener('change', onFilterChange);
    el.recChecks.addEventListener('change', onFilterChange);
    applyLogo();
    el.logo.addEventListener('error', () => { el.logo.hidden = true; fitSchool(); });
    el.logo.addEventListener('load', fitSchool);
    window.addEventListener('resize', () => { fitSchool(); fitResult(); });
window.addEventListener('orientationchange', () => setTimeout(() => { fitSchool(); fitResult(); }, 200));
    if (document.fonts?.ready) document.fonts.ready.then(() => { fitSchool(); fitResult(); }).catch(() => { });
    wireUi();
    wireSlider();
    applyStatic();
    initBattery();
    if ('serviceWorker' in navigator) {
        navigator.serviceWorker.register('/attendance/gate-kiosk-sw.js', { scope: '/attendance/' }).catch(() => { });
    }
    if (!st.token) {
        el.tokenBox.hidden = false;
        setStartText('k.s.needToken');
    } else {
        begin();        // permissions already granted: camera, location and screen-on start by themselves
    }
})();
