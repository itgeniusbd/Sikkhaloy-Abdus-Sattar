// Face + GPS attendance: shared browser helpers (enrolment page, teacher phone page, gate kiosk).
// Everything runs on the device: face-api.js (MIT, bundled in this folder) + its 3 model files. No cloud, no CDN.
// Only the 128-number face descriptor, a small face crop and the GPS fix are sent to the school's own server.

const BASE = new URL('.', import.meta.url).href;
let libPromise = null;

// Texts of the errors thrown here. The host page calls setLang('en' | 'bn') (the app language, or the kiosk's own switch).
const TEXT = {
    en: {
        lib: 'face-api.js did not load',
        noCamera: 'This browser cannot use the camera (https is required)',
        noGps: 'This device has no location support',
        gpsDenied: 'Location permission was not given (allow it in settings)',
        gpsLost: 'Location not found, go to an open place and try again'
    },
    bn: {
        lib: 'face-api.js লোড হয়নি',
        noCamera: 'এই ব্রাউজারে ক্যামেরা চলে না (https প্রয়োজন)',
        noGps: 'এই ডিভাইসে লোকেশন সুবিধা নেই',
        gpsDenied: 'লোকেশনের অনুমতি দেওয়া হয়নি (সেটিংস থেকে অনুমতি দিন)',
        gpsLost: 'লোকেশন পাওয়া যায়নি, খোলা জায়গায় গিয়ে আবার চেষ্টা করুন'
    }
};
let lang = 'en';

export function setLang(code) { lang = code === 'bn' ? 'bn' : 'en'; }

const tx = key => TEXT[lang][key];

function loadScript(src) {
    return new Promise((resolve, reject) => {
        const el = document.createElement('script');
        el.src = src;
        el.onload = resolve;
        el.onerror = () => reject(new Error(tx('lib')));
        document.head.appendChild(el);
    });
}

/** Loads face-api.js and the three nets once. Safe to call many times. */
export function loadLib() {
    if (!libPromise) {
        libPromise = (async () => {
            if (!window.faceapi) await loadScript(BASE + 'face-api.js?v=1.7.15');
            const faceapi = window.faceapi;
            try {
                await faceapi.tf.setBackend('webgl');
            } catch { /* falls back to the default backend */ }
            await faceapi.tf.ready();
            const models = BASE + 'models';
            await Promise.all([
                faceapi.nets.tinyFaceDetector.loadFromUri(models),
                faceapi.nets.faceLandmark68Net.loadFromUri(models),
                faceapi.nets.faceRecognitionNet.loadFromUri(models)
            ]);
            return faceapi;
        })().catch(error => { libPromise = null; throw error; });
    }
    return libPromise;
}

// ---------------------------------------------------------------- camera

let streams = new WeakMap();

export async function startCamera(video, facing = 'user') {
    stopCamera(video);
    if (!navigator.mediaDevices || !navigator.mediaDevices.getUserMedia)
        throw new Error(tx('noCamera'));
    const stream = await navigator.mediaDevices.getUserMedia({
        video: { facingMode: facing, width: { ideal: 640 }, height: { ideal: 480 } },
        audio: false
    });
    if (!video.isConnected || (video.closest('.fc-modal') && !modalState)) {   // the popup was closed while the browser was asking for the camera: do not keep it on
        stream.getTracks().forEach(track => track.stop());
        throw new Error('closed');
    }
    streams.set(video, stream);
    video.srcObject = stream;
    video.muted = true;
    video.setAttribute('playsinline', '');
    await video.play();
    return { width: video.videoWidth, height: video.videoHeight };
}

export function stopCamera(video) {
    const stream = streams.get(video) || video.srcObject;
    if (stream && stream.getTracks) stream.getTracks().forEach(track => track.stop());
    streams.delete(video);
    video.srcObject = null;
}

// ---------------------------------------------------------------- detection

const DETECTOR = () => new window.faceapi.TinyFaceDetectorOptions({ inputSize: 320, scoreThreshold: 0.5 });

/** All faces in the frame, largest first: [{ box, score, landmarks, descriptor }]. */
export async function detectAll(input) {
    const faceapi = await loadLib();
    const found = await faceapi.detectAllFaces(input, DETECTOR()).withFaceLandmarks().withFaceDescriptors();
    return found
        .map(f => ({
            box: f.detection.box,
            score: f.detection.score,
            landmarks: f.landmarks.positions,
            descriptor: f.descriptor
        }))
        .sort((a, b) => b.box.width * b.box.height - a.box.width * a.box.height);
}

export function descriptorToBase64(descriptor) {
    const bytes = new Uint8Array(new Float32Array(descriptor).buffer);
    let text = '';
    for (let i = 0; i < bytes.length; i++) text += String.fromCharCode(bytes[i]);
    return btoa(text);
}

export function base64ToDescriptor(b64) {
    const text = atob(b64);
    const bytes = new Uint8Array(text.length);
    for (let i = 0; i < text.length; i++) bytes[i] = text.charCodeAt(i);
    return new Float32Array(bytes.buffer);
}

export function distance(a, b) {
    let sum = 0;
    for (let i = 0; i < a.length; i++) {
        const d = a[i] - b[i];
        sum += d * d;
    }
    return Math.sqrt(sum);
}

// ---------------------------------------------------------------- crops, thumbnails, picture hash

function cropToCanvas(source, box, size, margin = 0.35) {
    const sw = source.videoWidth || source.naturalWidth || source.width;
    const sh = source.videoHeight || source.naturalHeight || source.height;
    const side = Math.max(box.width, box.height) * (1 + margin);
    const cx = box.x + box.width / 2;
    const cy = box.y + box.height / 2;
    const sx = Math.max(0, Math.min(sw - side, cx - side / 2));
    const sy = Math.max(0, Math.min(sh - side, cy - side / 2));
    const s = Math.min(side, sw, sh);
    const canvas = document.createElement('canvas');
    canvas.width = size;
    canvas.height = size;
    canvas.getContext('2d').drawImage(source, sx, sy, s, s, 0, 0, size, size);
    return canvas;
}

function canvasToBase64(canvas, quality) {
    return canvas.toDataURL('image/jpeg', quality).split(',')[1];
}

/** Bytes of a base64 string. */
function bytesOf(b64) {
    const pad = b64.endsWith('==') ? 2 : b64.endsWith('=') ? 1 : 0;
    return Math.floor(b64.length * 3 / 4) - pad;
}

/** JPEG of the canvas that fits maxBytes: the quality steps down until it does (the last step is returned if nothing fits). */
function jpegWithin(canvas, qualities, maxBytes) {
    let out = '';
    for (const quality of qualities) {
        out = canvasToBase64(canvas, quality);
        if (bytesOf(out) <= maxBytes) break;
    }
    return out;
}

export function cropJpeg(source, box, size = 320, quality = 0.82) {
    return canvasToBase64(cropToCanvas(source, box, size), quality);
}

// Pictures are shrunk HERE, before they are sent or queued offline: the server only keeps small files.
//   proof of a punch : face crop 160 px, JPEG q 0.5, at most 8 KB (then 128 px)    ~ 3-5 KB   (was 320 px, 10-15 KB)
//   gate thumbnail   : face crop 128 px, JPEG q 0.6, at most 8 KB                   ~ 3-5 KB
// The server still accepts a proof up to 48 KB (older kiosks) and decides by itself whether to keep it (FaceProofPolicy).
export const PROOF_SIDE = 160;
export const PROOF_MAX_BYTES = 8 * 1024;
export const THUMB_MAX_BYTES = 8 * 1024;

/** Compressed proof picture of one punch (base64 JPEG, no data: prefix). */
export function proofJpeg(source, box) {
    let out = jpegWithin(cropToCanvas(source, box, PROOF_SIDE), [0.5, 0.42, 0.34, 0.26], PROOF_MAX_BYTES);
    if (bytesOf(out) > PROOF_MAX_BYTES)
        out = jpegWithin(cropToCanvas(source, box, 128), [0.4, 0.3], PROOF_MAX_BYTES);
    return out;
}

/**
 * The audit sample, the same rule as the server (FaceProofPolicy.IsSampled): the first 8 hex digits of the punch id as a share of 100 against
 * the percentage. A device and the server always agree on which clean punches are in the sample.
 */
export function sampleHit(punchId, percent) {
    if (!(percent > 0)) return false;
    const hex = String(punchId || '').replace(/-/g, '').slice(0, 8);
    if (hex.length < 8 || /[^0-9a-f]/i.test(hex)) return false;
    return parseInt(hex, 16) / 4294967296 * 100 < percent;
}

/**
 * Does this punch need a proof picture sent? Only when the device is NOT clearly confident: unknown skip score (old / cached config, 0), a risky
 * punch (weak GPS, edge of the area, mock location, liveness not proven), a score above the skip score, or the punch is in the audit sample.
 * The server decides again; sending less just saves bandwidth and storage. score / skipScore are face distances (lower is better).
 */
export function proofNeeded(punchId, score, skipScore, samplePercent, risky) {
    if (!(skipScore > 0)) return true;
    if (risky) return true;
    if (typeof score !== 'number' || !(score <= skipScore)) return true;
    return sampleHit(punchId, samplePercent);
}

/** Small face thumbnail shown on the gate screen (base64 JPEG). */
export function thumbJpeg(source, box) {
    return jpegWithin(cropToCanvas(source, box, 128), [0.6, 0.5, 0.4], THUMB_MAX_BYTES);
}

/** 256-bit difference hash of the face crop (hex, 64 chars). Two shots of one printed photo give near-identical hashes. */
export function faceHash(source, box) {
    const small = document.createElement('canvas');
    small.width = 17;
    small.height = 16;
    const ctx = small.getContext('2d', { willReadFrequently: true });
    ctx.drawImage(cropToCanvas(source, box, 64, 0.1), 0, 0, 17, 16);
    const data = ctx.getImageData(0, 0, 17, 16).data;
    const gray = [];
    for (let i = 0; i < data.length; i += 4) gray.push(data[i] * 0.299 + data[i + 1] * 0.587 + data[i + 2] * 0.114);
    let hex = '';
    let nibble = 0;
    let count = 0;
    for (let y = 0; y < 16; y++) {
        for (let x = 0; x < 16; x++) {
            nibble = (nibble << 1) | (gray[y * 17 + x] > gray[y * 17 + x + 1] ? 1 : 0);
            if (++count === 4) {
                hex += nibble.toString(16);
                nibble = 0;
                count = 0;
            }
        }
    }
    return hex;
}

// ---------------------------------------------------------------- enrolment samples

function framesWidth(source) {
    return source.videoWidth || source.naturalWidth || source.width;
}

/** One enrolment sample from the live camera: { ok, reason?, Thumb, Descriptor } (no full photo: the server keeps the 128 numbers and one small thumbnail). Needs exactly one clear face. */
export async function captureSample(video) {
    const faces = await detectAll(video);
    return sampleFrom(video, faces);
}

/** The same for a stored profile photo (base64 JPEG/PNG from the school database). */
export async function describeImage(base64, mime = 'image/jpeg') {
    const img = new Image();
    img.src = 'data:' + mime + ';base64,' + base64;
    await img.decode();
    const faces = await detectAll(img);
    return sampleFrom(img, faces);
}

function sampleFrom(source, faces) {
    if (faces.length === 0) return { ok: false, reason: 'noFace' };
    if (faces.length > 1) return { ok: false, reason: 'manyFaces' };
    const face = faces[0];
    if (face.score < 0.6) return { ok: false, reason: 'weak' };
    if (face.box.width < framesWidth(source) * 0.2) return { ok: false, reason: 'small' };
    return {
        ok: true,
        Thumb: thumbJpeg(source, face.box),
        Descriptor: descriptorToBase64(face.descriptor)
    };
}

// ---------------------------------------------------------------- popup (modal) helpers for the enrolment page

let modalState = null;

function lockPage(on) {
    document.documentElement.classList.toggle('fc-noscroll', !!on);
    document.body.classList.toggle('fc-noscroll', !!on);
}

function focusables(root) {
    return [...root.querySelectorAll('button, input, select, textarea, a[href], [tabindex]:not([tabindex="-1"])')]
        .filter(el => !el.disabled && el.offsetParent !== null);
}

/** Opens the popup: page scroll locked, focus moved inside and kept there (Tab), Escape closes through .NET (OnModalEscape). */
export function openModal(modal, dotnet, firstSelector, video) {
    closeModal();
    const previous = document.activeElement;
    const onKey = event => {
        if (event.key === 'Escape') {
            event.preventDefault();
            event.stopPropagation();
            if (dotnet) dotnet.invokeMethodAsync('OnModalEscape').catch(() => { });
            return;
        }
        if (event.key !== 'Tab') return;
        const items = focusables(modal);
        if (items.length === 0) { event.preventDefault(); modal.focus(); return; }
        const first = items[0];
        const last = items[items.length - 1];
        if (!modal.contains(document.activeElement)) { event.preventDefault(); first.focus(); }
        else if (event.shiftKey && document.activeElement === first) { event.preventDefault(); last.focus(); }
        else if (!event.shiftKey && document.activeElement === last) { event.preventDefault(); first.focus(); }
    };
    document.addEventListener('keydown', onKey, true);
    lockPage(true);
    modalState = { onKey, previous, video };
    const target = (firstSelector && modal.querySelector(firstSelector)) || modal;
    target.focus({ preventScroll: true });
}

/** Closes the popup: camera stopped, page scroll back, focus back on the button that opened it. Safe to call when nothing is open. */
export function closeModal() {
    if (!modalState) return;
    document.removeEventListener('keydown', modalState.onKey, true);
    lockPage(false);
    const { previous, video } = modalState;
    modalState = null;
    if (video) { try { stopCamera(video); } catch { /* element is gone */ } }
    try { if (previous && previous.isConnected) previous.focus({ preventScroll: true }); } catch { /* element is gone */ }
}

// ---------------------------------------------------------------- liveness-lite (blink or head turn, from the 68 landmarks)

function dist(p, q) {
    return Math.hypot(p.x - q.x, p.y - q.y);
}

function eyeRatio(points, from) {
    const a = dist(points[from + 1], points[from + 5]);
    const b = dist(points[from + 2], points[from + 4]);
    const c = dist(points[from], points[from + 3]);
    return (a + b) / (2 * c);
}

/** Blink: eyes open → clearly closed → open again. Turn: head moves to one side, then comes back. */
export function createLiveness(mode) {
    const state = { mode, passed: false, open: 0, closed: false, side: false };
    return {
        get passed() { return state.passed; },
        reset() {
            state.passed = false;
            state.open = 0;
            state.closed = false;
            state.side = false;
        },
        feed(points) {
            if (state.passed || !points || points.length < 68) return state.passed;
            if (state.mode === 'Turn') {
                const left = points[0].x;
                const right = points[16].x;
                const ratio = (points[30].x - left) / Math.max(1, right - left);
                if (Math.abs(ratio - 0.5) > 0.17) state.side = true;
                else if (state.side && Math.abs(ratio - 0.5) < 0.08) state.passed = true;
            } else {
                const ear = (eyeRatio(points, 36) + eyeRatio(points, 42)) / 2;
                state.open = Math.max(state.open * 0.995, ear);
                if (state.open > 0.2) {
                    if (ear < state.open * 0.72) state.closed = true;
                    else if (state.closed && ear > state.open * 0.86) state.passed = true;
                }
            }
            return state.passed;
        }
    };
}

// ---------------------------------------------------------------- GPS

/** One GPS fix as { latitude, longitude, accuracy, timestamp } (rejects with a message in the current language). */
export function getPosition(timeout = 15000) {
    return new Promise((resolve, reject) => {
        if (!navigator.geolocation) {
            reject(new Error(tx('noGps')));
            return;
        }
        navigator.geolocation.getCurrentPosition(
            p => resolve(toFix(p)),
            e => reject(new Error(e.code === 1
                ? tx('gpsDenied')
                : tx('gpsLost'))),
            { enableHighAccuracy: true, timeout, maximumAge: 0 });
    });
}

function toFix(p) {
    return {
        latitude: p.coords.latitude,
        longitude: p.coords.longitude,
        accuracy: p.coords.accuracy,
        timestamp: p.timestamp
    };
}

/**
 * Keeps watching the position. A real GPS always jitters a little: many fixes at exactly the same coordinates and accuracy
 * over 30+ seconds look like a spoofing app, so that is reported as constantFix (the server flags it for review).
 */
export function watchPosition(onFix, onError) {
    const history = [];
    const id = navigator.geolocation.watchPosition(
        p => {
            const fix = toFix(p);
            history.push(fix);
            if (history.length > 10) history.shift();
            fix.constantFix = history.length >= 8
                && history[history.length - 1].timestamp - history[0].timestamp > 30000
                && history.every(h => h.latitude === fix.latitude && h.longitude === fix.longitude && h.accuracy === fix.accuracy);
            onFix(fix);
        },
        e => onError && onError(e),
        { enableHighAccuracy: true, maximumAge: 5000, timeout: 20000 });
    return () => navigator.geolocation.clearWatch(id);
}

/** "Mock location" answer from the Android app (when the page runs inside it); null in a plain browser. */
export function nativeMockLocation() {
    try {
        if (window.SikkhaloyNative && typeof window.SikkhaloyNative.isMockLocation === 'function')
            return !!window.SikkhaloyNative.isMockLocation();
    } catch { /* no bridge */ }
    return null;
}

export function newGuid() {
    if (crypto.randomUUID) return crypto.randomUUID();
    const bytes = crypto.getRandomValues(new Uint8Array(16));
    bytes[6] = (bytes[6] & 0x0f) | 0x40;
    bytes[8] = (bytes[8] & 0x3f) | 0x80;
    const h = [...bytes].map(b => b.toString(16).padStart(2, '0')).join('');
    return `${h.slice(0, 8)}-${h.slice(8, 12)}-${h.slice(12, 16)}-${h.slice(16, 20)}-${h.slice(20)}`;
}
