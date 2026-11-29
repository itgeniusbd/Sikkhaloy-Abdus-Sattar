// Sikkhaloy AI assistant: voice input. Web Speech API only; nothing is recorded or uploaded by this module.
// Browsers/WebViews without SpeechRecognition report supported() = false and the mic button stays hidden.
//
// Recording continues until the user taps the mic again (or maxSeconds). Speech engines end a session on their own
// after a pause / a few seconds of silence / ~60 s even with continuous = true (Chrome, Edge WebView2), so while the
// session is active a new recognition is started on every 'end'. Final text is kept across those restarts and the whole
// transcript since the tap is reported, so the panel appends it to what was already typed.
let session = null;

// Composer keys (installed once on import, delegated so it survives the panel re-rendering its textarea):
// Enter = send (form submit -> Blazor @onsubmit), Shift+Enter = new line. Never during IME composition (Bengali
// keyboards / phonetic IMEs commit text with Enter), never when the box is empty or disabled (busy).
if (!window.__skAiEnter) {
    window.__skAiEnter = true;
    document.addEventListener('keydown', (e) => {
        if (e.key !== 'Enter' || e.shiftKey || e.altKey || e.isComposing || e.keyCode === 229) return;
        const el = e.target;
        if (!el || el.tagName !== 'TEXTAREA' || !el.closest || !el.closest('.ai-compose')) return;
        e.preventDefault();
        if (el.disabled || !(el.value || '').trim()) return;
        const form = el.closest('form');
        if (!form) return;
        // let Blazor see the last input event first, then submit through the form (same path as the send button)
        setTimeout(() => {
            try {
                if (typeof form.requestSubmit === 'function') form.requestSubmit();
                else form.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
            } catch { /* form gone */ }
        }, 0);
    }, true);
}

function api() {
    return window.SpeechRecognition || window.webkitSpeechRecognition || null;
}

export function supported() {
    return !!api() && (window.isSecureContext !== false);
}

/** Ask the browser for the microphone now, so the permission popup appears on this PC. Returns a short reason code. */
export async function prepareMic() {
    if (window.isSecureContext === false) return 'insecure';
    if (!api()) return 'no-api';
    if (!navigator.mediaDevices || !navigator.mediaDevices.getUserMedia) return 'no-mic-api';
    let stream = null;
    try {
        stream = await navigator.mediaDevices.getUserMedia({ audio: true });
        return 'ok';
    } catch (e) {
        const name = (e && e.name) || '';
        if (name === 'NotFoundError' || name === 'OverconstrainedError' || name === 'DevicesNotFoundError') return 'no-device';
        if (name === 'NotReadableError' || name === 'TrackStartError') return 'busy';
        if (name === 'NotAllowedError' || name === 'PermissionDeniedError' || name === 'SecurityError') return 'denied';
        return name ? ('error:' + name) : 'error';
    } finally {
        if (stream) {
            try { stream.getTracks().forEach(t => t.stop()); } catch { }
        }
    }
}

function notify(s, method, ...args) {
    try { s.dotnet.invokeMethodAsync(method, ...args).catch(() => { }); } catch { /* circuit gone */ }
}

function finish(s, reason) {
    if (s.done) return;
    s.done = true;
    s.active = false;
    clearTimeout(s.maxTimer);
    clearTimeout(s.restartTimer);
    if (session === s) session = null;
    notify(s, 'OnVoiceText', s.finalText.trim(), true);
    notify(s, 'OnVoiceEnded', reason || 'user');
}

function begin(s) {
    const SR = api();
    const r = new SR();
    r.lang = s.lang;
    r.interimResults = true;
    r.continuous = true;
    r.maxAlternatives = 1;
    r.onresult = (e) => {
        if (s.done) return;
        s.heard = Date.now();
        s.quickEnds = 0;
        let interim = '';
        for (let i = e.resultIndex; i < e.results.length; i++) {
            const res = e.results[i];
            if (res.isFinal) s.finalText += res[0].transcript.trim() + ' ';
            else interim += res[0].transcript;
        }
        notify(s, 'OnVoiceText', (s.finalText + interim).trim(), false);
    };
    r.onerror = (e) => {
        const err = (e && e.error) || 'error';
        // silence / our own restart: keep going; the 'end' handler restarts
        if (err === 'no-speech' || err === 'aborted') return;
        s.fatal = err;
    };
    r.onend = () => {
        if (s.rec === r) s.rec = null;
        if (s.done) return;
        if (s.fatal) {
            notify(s, 'OnVoiceError', s.fatal);
            finish(s, 'error');
            return;
        }
        if (!s.active) { finish(s, s.endReason || 'user'); return; }
        if (Date.now() - s.startedAt >= s.maxMs) { finish(s, 'max'); return; }
        // ended by the browser: restart, unless it keeps ending at once (engine refuses)
        const quick = Date.now() - s.sessionStart < 1500;
        s.quickEnds = quick ? s.quickEnds + 1 : 0;
        if (s.quickEnds >= 4) { finish(s, 'browser'); return; }
        s.restartTimer = setTimeout(() => {
            if (!s.active || s.done) return;
            try { begin(s); } catch { finish(s, 'browser'); }
        }, quick ? 400 : 120);
    };
    s.sessionStart = Date.now();
    r.start();
    s.rec = r;
}

/** Starts listening; returns false when the browser cannot. */
export function start(dotnet, lang, maxSeconds) {
    if (!api()) return false;
    discard();
    const s = {
        dotnet, lang: lang || 'bn-BD', active: true, done: false, fatal: null, endReason: null, finalText: '',
        startedAt: Date.now(), sessionStart: Date.now(), heard: 0, quickEnds: 0, rec: null,
        maxMs: Math.max(10, Math.min(600, maxSeconds || 180)) * 1000, maxTimer: 0, restartTimer: 0
    };
    try {
        begin(s);
    } catch (err) {
        return false;
    }
    session = s;
    s.maxTimer = setTimeout(() => {
        if (s.done) return;
        s.active = false;
        s.endReason = 'max';
        if (s.rec) { try { s.rec.stop(); } catch { finish(s, 'max'); } }
        else finish(s, 'max');
        // 'end' arrives after stop(); report the limit even if the engine is slow
        setTimeout(() => finish(s, 'max'), 1500);
    }, s.maxMs);
    return true;
}

/** Drops an old session without callbacks (a new one is starting). */
function discard() {
    const s = session;
    session = null;
    if (!s) return;
    s.done = true;
    s.active = false;
    clearTimeout(s.maxTimer);
    clearTimeout(s.restartTimer);
    if (s.rec) { try { s.rec.abort(); } catch { } }
}

/** User tapped the mic again (or the message was sent): stop; the last final text still arrives. */
export function stop() {
    const s = session;
    if (!s) return;
    s.active = false;
    clearTimeout(s.restartTimer);
    if (s.rec) {
        try { s.rec.stop(); } catch { finish(s, 'user'); }
        setTimeout(() => finish(s, 'user'), 1500);
    } else {
        finish(s, 'user');
    }
}

// ------------------------------------------------------------------ conversation mode (talk to the assistant)
// listen(): one utterance (push-to-talk) or a loop (wake-name mode). An utterance ends after `silenceMs` without new words;
// the text goes to .NET OnUtterance(text). The loop only runs while the page is visible and is paused while the assistant speaks.
let conv = null;
let player = null;

function convEnd(c, reason) {
    if (c.done) return;
    c.done = true;
    clearTimeout(c.silence);
    clearTimeout(c.restart);
    clearTimeout(c.maxTimer);
    clearInterval(c.watch);
    if (c.rec) { try { c.rec.abort(); } catch { } c.rec = null; }
    if (conv === c) conv = null;
    notify(c, 'OnConverseEnded', reason || 'user');
}

function convFlush(c) {
    clearTimeout(c.silence);
    const text = (c.finalText + ' ' + c.interim).trim();
    c.finalText = ''; c.interim = '';
    if (!text) return;
    notify(c, 'OnUtterance', text);
    if (c.mode === 'once') convEnd(c, 'utterance');
}

/** Watchdog (loop mode): if no recognizer runs for 10 s while not paused, start one again. */
function convWatch(c) {
    clearInterval(c.watch);
    c.watch = setInterval(() => {
        if (c.done) { clearInterval(c.watch); return; }
        if (!c.paused && !c.rec && !document.hidden && !c.restart) { try { convBegin(c); } catch { } }
    }, 10000);
}

function convBegin(c) {
    const SR = api();
    const r = new SR();
    r.lang = c.lang;
    r.interimResults = true;
    r.continuous = true;
    r.maxAlternatives = 1;
    r.onresult = (e) => {
        if (c.done || c.paused) return;
        let interim = '';
        for (let i = e.resultIndex; i < e.results.length; i++) {
            const res = e.results[i];
            if (res.isFinal) c.finalText += res[0].transcript.trim() + ' ';
            else interim += res[0].transcript;
        }
        c.interim = interim;
        notify(c, 'OnConverseHeard', (c.finalText + interim).trim());
        clearTimeout(c.silence);
        c.silence = setTimeout(() => convFlush(c), c.silenceMs);
    };
    r.onstart = () => {
        if (c.done) return;
        c.okSince = Date.now();
        notify(c, 'OnConverseStatus', 'live', '');
    };
    r.onerror = (e) => {
        const err = (e && e.error) || 'error';
        if (err === 'no-speech' || err === 'aborted') return;   // silence / our own restart
        c.lastError = err;
        // mic blocked / no mic: stop and say why. Network / engine hiccups: the loop retries with backoff.
        if (err === 'not-allowed' || err === 'service-not-allowed' || err === 'audio-capture') c.fatal = err;
        else if (c.mode === 'once') c.fatal = err;
        else notify(c, 'OnConverseStatus', 'retry', err);
    };
    r.onend = () => {
        if (c.rec === r) c.rec = null;
        if (c.done) return;
        if (c.fatal) { notify(c, 'OnVoiceError', c.fatal); notify(c, 'OnConverseStatus', 'error', c.fatal); convEnd(c, 'error'); return; }
        if (c.finalText.trim() || c.interim.trim()) convFlush(c);
        if (c.done) return;
        if (c.mode === 'once' && Date.now() - c.startedAt > c.maxMs) { convEnd(c, 'silence'); return; }
        if (c.paused || document.hidden) return;   // resumed by resumeListen() / visibilitychange
        // Chrome ends a continuous session after silence / ~60 s: restart at once; if it keeps ending at once, back off (max 8 s), never give up in loop mode
        const quick = Date.now() - c.sessionStart < 2000;
        c.fails = quick ? (c.fails || 0) + 1 : 0;
        const wait = c.fails === 0 ? 150 : Math.min(8000, 300 * Math.pow(2, c.fails - 1));
        if (c.fails >= 3) notify(c, 'OnConverseStatus', 'retry', c.lastError || 'restart');
        c.restart = setTimeout(() => {
            c.restart = 0;
            if (c.done || c.paused || document.hidden) return;
            try { convBegin(c); } catch { c.restart = setTimeout(() => { if (!c.done && !c.paused) { try { convBegin(c); } catch { convEnd(c, 'browser'); } } }, 2000); }
        }, wait);
    };
    c.sessionStart = Date.now();
    r.start();
    c.rec = r;
}

if (!window.__skAiConvVis) {
    window.__skAiConvVis = true;
    document.addEventListener('visibilitychange', () => {
        const c = conv;
        if (!c || c.done) return;
        if (document.hidden) {
            if (c.mode === 'once') { convEnd(c, 'hidden'); return; }
            if (c.rec) { try { c.rec.abort(); } catch { } c.rec = null; }
        } else if (!c.paused && !c.rec) {
            try { convBegin(c); } catch { }
        }
    });
}

/** mode 'once' = push-to-talk (ends after one utterance or maxSeconds of silence), 'loop' = wake-name listening. */
export function listen(dotnet, lang, mode, silenceMs, maxSeconds) {
    if (!api()) return false;
    discard();
    if (conv) convEnd(conv, 'replaced');
    const c = {
        dotnet, lang: lang || 'bn-BD', mode: mode === 'loop' ? 'loop' : 'once', silenceMs: Math.max(700, Math.min(4000, silenceMs || 1400)),
        finalText: '', interim: '', done: false, paused: false, fatal: null, rec: null, silence: 0, restart: 0,
        startedAt: Date.now(), maxMs: Math.max(5, Math.min(120, maxSeconds || 20)) * 1000, maxTimer: 0
    };
    conv = c;
    try { convBegin(c); } catch { conv = null; return false; }
    if (c.mode === 'loop') convWatch(c);
    if (c.mode === 'once') c.maxTimer = setTimeout(() => { if (!c.done) { convFlush(c); convEnd(c, 'silence'); } }, c.maxMs);
    return true;
}

export function stopListen() { if (conv) convEnd(conv, 'user'); }

/** While the assistant thinks / speaks: stop hearing (no echo of its own voice). */
export function pauseListen() {
    const c = conv;
    if (!c) return;
    c.paused = true;
    clearTimeout(c.silence);
    c.finalText = ''; c.interim = '';
    if (c.rec) { try { c.rec.abort(); } catch { } c.rec = null; }
}

export function resumeListen() {
    const c = conv;
    if (!c || c.done) return false;
    c.paused = false;
    if (!c.rec && !document.hidden) { try { convBegin(c); } catch { return false; } }
    return true;
}

export function isListening() { return !!conv && !conv.done && !conv.paused; }

function b64ToBlob(b64, type) {
    const bin = atob(b64);
    const bytes = new Uint8Array(bin.length);
    for (let i = 0; i < bin.length; i++) bytes[i] = bin.charCodeAt(i);
    return new Blob([bytes], { type: type || 'audio/mpeg' });
}

/** Plays the server audio parts in order. Resolves true when finished, false when stopped / failed. */
export async function speakAudio(parts, type) {
    stopSpeaking();
    const me = { stopped: false, audio: null, url: null };
    player = me;
    for (const p of parts || []) {
        if (me.stopped) return false;
        const url = URL.createObjectURL(b64ToBlob(p, type));
        me.url = url;
        const ok = await new Promise((resolve) => {
            const a = new Audio(url);
            me.audio = a;
            me.resolve = resolve;
            a.onended = () => resolve(true);
            a.onerror = () => resolve(false);
            a.play().catch(() => resolve(false));
        });
        URL.revokeObjectURL(url);
        if (!ok) { if (player === me) player = null; return false; }
    }
    if (player === me) player = null;
    return !me.stopped;
}

/** The browser's own voice (free): a Bangla voice when the device has one. */
export function speakBrowser(text, lang) {
    stopSpeaking();
    return new Promise((resolve) => {
        const ss = window.speechSynthesis;
        if (!ss || !text) { resolve(false); return; }
        const u = new SpeechSynthesisUtterance(text);
        u.lang = lang || 'bn-BD';
        const voices = ss.getVoices() || [];
        const v = voices.find(x => /^bn/i.test(x.lang)) || null;
        if (v) u.voice = v;
        u.rate = 1;
        u.onend = () => resolve(true);
        u.onerror = () => resolve(false);
        player = { browser: true, resolve };
        ss.speak(u);
    });
}

export function stopSpeaking() {
    const p = player;
    player = null;
    if (!p) { try { window.speechSynthesis && window.speechSynthesis.cancel(); } catch { } return; }
    p.stopped = true;
    if (p.browser) { try { window.speechSynthesis.cancel(); } catch { } }
    if (p.audio) { try { p.audio.pause(); } catch { } }
    if (p.resolve) { try { p.resolve(false); } catch { } }
}

export function getPref(key) { try { return localStorage.getItem('skAiConv.' + key); } catch { return null; } }
export function setPref(key, value) { try { localStorage.setItem('skAiConv.' + key, value ?? ''); } catch { } }
