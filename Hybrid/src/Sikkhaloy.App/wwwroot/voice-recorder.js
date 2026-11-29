// In-browser voice recorder for the push page (voice announcements): MediaRecorder -> decode -> 16 kHz mono WAV.
// WAV is stored through the same upload as a picked file and plays everywhere (browser, Android ExoPlayer/MediaPlayer, iOS).
// Needs HTTPS or localhost (getUserMedia). Errors come back as short codes; the page shows the Bengali text.
const MAX_SECONDS = 120;          // 16 kHz * 16-bit mono = 32 KB/s -> 120 s = ~3.84 MB, under the 4 MB upload limit
const RATE = 16000;
const MAX_BYTES = 4000000;

let live = null;

function pickType() {
    if (typeof MediaRecorder === 'undefined' || !MediaRecorder.isTypeSupported) return '';
    const list = ['audio/webm;codecs=opus', 'audio/webm', 'audio/mp4', 'audio/ogg;codecs=opus'];
    for (const t of list) { if (MediaRecorder.isTypeSupported(t)) return t; }
    return '';
}

function release(s) {
    if (!s) return;
    try { s.stream.getTracks().forEach(function (t) { t.stop(); }); } catch (e) { }
}

export async function start() {
    if (live) return 'busy';
    if (!window.isSecureContext) return 'insecure';
    if (!navigator.mediaDevices || !navigator.mediaDevices.getUserMedia || typeof MediaRecorder === 'undefined') return 'unsupported';
    let stream;
    try {
        stream = await navigator.mediaDevices.getUserMedia({ audio: { channelCount: 1, echoCancellation: true, noiseSuppression: true, autoGainControl: true } });
    } catch (e) {
        const n = e && e.name;
        if (n === 'NotAllowedError' || n === 'SecurityError' || n === 'PermissionDeniedError') return 'denied';
        if (n === 'NotFoundError' || n === 'OverconstrainedError' || n === 'DevicesNotFoundError') return 'nomic';
        if (n === 'NotReadableError' || n === 'AbortError' || n === 'TrackStartError') return 'busy';
        return 'other';
    }
    try {
        const type = pickType();
        const rec = type ? new MediaRecorder(stream, { mimeType: type }) : new MediaRecorder(stream);
        const s = { stream: stream, rec: rec, chunks: [], type: rec.mimeType || type || '' };
        rec.ondataavailable = function (e) { if (e.data && e.data.size > 0) s.chunks.push(e.data); };
        rec.start(250);
        live = s;
        return 'ok';
    } catch (e) {
        release({ stream: stream });
        return 'unsupported';
    }
}

export function cancel() {
    const s = live;
    live = null;
    if (!s) return;
    try { s.rec.ondataavailable = null; if (s.rec.state !== 'inactive') s.rec.stop(); } catch (e) { }
    release(s);
}

function decode(ctx, buffer) {
    return new Promise(function (resolve, reject) {
        const p = ctx.decodeAudioData(buffer, resolve, reject);   // Safari: callback style; others: promise
        if (p && p.then) p.then(resolve, reject);
    });
}

async function toWav(blob) {
    const Ctx = window.AudioContext || window.webkitAudioContext;
    const ctx = new Ctx();
    let decoded;
    try { decoded = await decode(ctx, await blob.arrayBuffer()); }
    finally { try { await ctx.close(); } catch (e) { } }
    const seconds = Math.min(decoded.duration, MAX_SECONDS);
    const frames = Math.max(1, Math.floor(seconds * RATE));
    const Off = window.OfflineAudioContext || window.webkitOfflineAudioContext;
    const off = new Off(1, frames, RATE);
    const src = off.createBufferSource();
    src.buffer = decoded;
    src.connect(off.destination);
    src.start(0);
    const rendered = await new Promise(function (resolve, reject) {
        const p = off.startRendering();
        if (p && p.then) p.then(resolve, reject); else off.oncomplete = function (e) { resolve(e.renderedBuffer); };
    });
    const pcm = rendered.getChannelData(0);
    const out = new DataView(new ArrayBuffer(44 + pcm.length * 2));
    const text = function (at, s) { for (let i = 0; i < s.length; i++) out.setUint8(at + i, s.charCodeAt(i)); };
    text(0, 'RIFF'); out.setUint32(4, 36 + pcm.length * 2, true); text(8, 'WAVE'); text(12, 'fmt ');
    out.setUint32(16, 16, true); out.setUint16(20, 1, true); out.setUint16(22, 1, true);
    out.setUint32(24, RATE, true); out.setUint32(28, RATE * 2, true); out.setUint16(32, 2, true); out.setUint16(34, 16, true);
    text(36, 'data'); out.setUint32(40, pcm.length * 2, true);
    let peak = 0;
    for (let i = 0; i < pcm.length; i++) {
        const v = Math.max(-1, Math.min(1, pcm[i]));
        if (Math.abs(v) > peak) peak = Math.abs(v);
        out.setInt16(44 + i * 2, v < 0 ? v * 0x8000 : v * 0x7fff, true);
    }
    return { blob: new Blob([out.buffer], { type: 'audio/wav' }), seconds: seconds, peak: peak };
}

function base64Of(blob) {
    return new Promise(function (resolve, reject) {
        const reader = new FileReader();
        reader.onload = function () { const r = String(reader.result || ''); resolve(r.substring(r.indexOf(',') + 1)); };
        reader.onerror = function () { reject(reader.error); };
        reader.readAsDataURL(blob);
    });
}

function extOf(type) {
    if (type.indexOf('mp4') >= 0) return 'm4a';
    if (type.indexOf('ogg') >= 0) return 'ogg';
    return 'webm';
}

// Stops and returns { error, data (base64), ext, seconds }. error is '' on success.
export async function stop() {
    const s = live;
    live = null;
    if (!s) return { error: 'empty', data: '', ext: '', seconds: 0 };
    await new Promise(function (resolve) {
        if (s.rec.state === 'inactive') { resolve(); return; }
        s.rec.onstop = function () { resolve(); };
        try { s.rec.stop(); } catch (e) { resolve(); }
    });
    release(s);
    const raw = new Blob(s.chunks, { type: s.type || 'audio/webm' });
    if (raw.size === 0) return { error: 'empty', data: '', ext: '', seconds: 0 };
    try {
        const wav = await toWav(raw);
        if (wav.peak < 0.004) return { error: 'silent', data: '', ext: '', seconds: wav.seconds };
        if (wav.blob.size > MAX_BYTES) return { error: 'toolong', data: '', ext: '', seconds: wav.seconds };
        return { error: '', data: await base64Of(wav.blob), ext: 'wav', seconds: wav.seconds };
    } catch (e) {
        // This browser could not decode its own recording: send the recorded file as it is (still webm / m4a / ogg, which the server accepts).
        if (raw.size > MAX_BYTES) return { error: 'toolong', data: '', ext: '', seconds: 0 };
        return { error: '', data: await base64Of(raw), ext: extOf(s.type || ''), seconds: 0 };
    }
}