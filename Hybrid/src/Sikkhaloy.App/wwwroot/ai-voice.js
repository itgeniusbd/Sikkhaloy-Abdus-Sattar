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
