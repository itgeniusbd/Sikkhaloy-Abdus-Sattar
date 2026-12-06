// নেট কল: in-app internet voice call (WebRTC audio) between the office page and the guardian's school app.
// Signaling: /netcall-api/{id}/{action} on this origin (forwarded to SyncApi), each side with its own per-call key.
// Offer / answer carry all ICE candidates (gathered before sending), so no separate candidate exchange is needed.
// Media goes peer to peer, or through the school's own TURN server (coturn) when a direct path is blocked.

const API = '/netcall-api/';
const AUDIO = { echoCancellation: true, noiseSuppression: true, autoGainControl: true };
const TERMINAL = ['ended', 'rejected', 'missed', 'cancelled', 'failed'];
const SPECIAL = ['oldapp', 'guardian-mic'];   // guardian side could not take the call (old app / no microphone)
const ICE_WAIT_MS = 4000;
const CONNECT_TIMEOUT_MS = 30000;

export function supported() {
    return !!(window.RTCPeerConnection && navigator.mediaDevices && navigator.mediaDevices.getUserMedia);
}

export async function api(id, key, action, body, method, keepalive) {
    method = method || 'POST';
    const headers = { 'X-NetCall-Key': key };
    if (method === 'POST') headers['Content-Type'] = 'application/json';
    const res = await fetch(API + id + '/' + action, {
        method,
        headers,
        body: method === 'POST' ? JSON.stringify(body || {}) : undefined,
        cache: 'no-store',
        keepalive: !!keepalive
    });
    let data = null;
    try { data = await res.json(); } catch { /* empty */ }
    if (!res.ok) {
        const error = new Error((data && data.error) || ('HTTP ' + res.status));
        error.status = res.status;
        throw error;
    }
    return data || {};
}

export async function openMic() {
    if (window.isSecureContext === false) throw codeError('insecure');
    if (!supported()) throw codeError('nosupport');
    try {
        return await navigator.mediaDevices.getUserMedia({ audio: AUDIO, video: false });
    } catch (e) {
        throw codeError(micCode(e));
    }
}

/** Why the browser did not give the microphone: micDenied / micNone / micBusy / mic. */
export function micCode(e) {
    const name = (e && e.name) || '';
    if (name === 'NotAllowedError' || name === 'PermissionDeniedError' || name === 'SecurityError') return 'micDenied';
    if (name === 'NotFoundError' || name === 'DevicesNotFoundError' || name === 'OverconstrainedError') return 'micNone';
    if (name === 'NotReadableError' || name === 'TrackStartError' || name === 'AbortError') return 'micBusy';
    return 'mic';
}

function codeError(code) {
    const e = new Error(code);
    e.code = code;
    return e;
}

export function iceConfig(servers) {
    return {
        iceServers: (servers || []).map(s => {
            const item = { urls: s.urls };
            if (s.username) item.username = s.username;
            if (s.credential) item.credential = s.credential;
            return item;
        }),
        bundlePolicy: 'max-bundle'
    };
}

/** Wait until ICE gathering completes (or a time limit), so the SDP already carries every candidate. */
export function waitIce(pc, ms) {
    return new Promise(resolve => {
        if (pc.iceGatheringState === 'complete') { resolve(); return; }
        let timer = 0;
        const done = () => {
            clearTimeout(timer);
            pc.removeEventListener('icegatheringstatechange', check);
            resolve();
        };
        const check = () => { if (pc.iceGatheringState === 'complete') done(); };
        timer = setTimeout(done, ms || ICE_WAIT_MS);
        pc.addEventListener('icegatheringstatechange', check);
    });
}

export function remoteAudio() {
    const el = document.createElement('audio');
    el.autoplay = true;
    el.setAttribute('playsinline', '');
    el.style.display = 'none';
    document.body.appendChild(el);
    return el;
}

/** Soft ringback tone (425 Hz, 1 s on / 3 s off) while the guardian's phone rings. */
function ringback() {
    let ctx = null, osc = null, gain = null, timer = 0, stopped = false;
    try {
        ctx = new (window.AudioContext || window.webkitAudioContext)();
        osc = ctx.createOscillator();
        gain = ctx.createGain();
        osc.frequency.value = 425;
        gain.gain.value = 0;
        osc.connect(gain).connect(ctx.destination);
        osc.start();
        const beat = () => {
            if (stopped) return;
            const t = ctx.currentTime;
            gain.gain.setValueAtTime(0.08, t);
            gain.gain.setValueAtTime(0, t + 1);
            timer = setTimeout(beat, 4000);
        };
        beat();
    } catch { /* no audio context: silent ringing */ }
    return () => {
        stopped = true;
        clearTimeout(timer);
        try { osc && osc.stop(); } catch { }
        try { ctx && ctx.close(); } catch { }
    };
}

// ------------------------------------------------------------------ office side (Blazor page)

let current = null;
let pendingMic = null;

/** Ask for the microphone before ringing the guardian. Returns '' or an error code (mic / nosupport). */
export async function prepare() {
    releasePendingMic();
    try {
        pendingMic = await openMic();
        return '';
    } catch (e) {
        return e.code || 'mic';
    }
}

function releasePendingMic() {
    if (pendingMic) pendingMic.getTracks().forEach(t => t.stop());
    pendingMic = null;
}

/**
 * Start the caller side. start = NetCallStartResult (callId, callerKey, iceServers, ringSeconds).
 * dotnet.invokeMethodAsync('OnNetCallState', state, reason): ringing / connecting / connected / ended.
 */
export async function dial(start, dotnet) {
    const prepared = pendingMic;   // keep the microphone that prepare() opened
    pendingMic = null;
    hangup('replaced');
    const emit = (state, reason) => { try { dotnet.invokeMethodAsync('OnNetCallState', state, reason || null); } catch { } };
    let micError = 'mic';
    const stream = prepared || await openMic().catch(e => { micError = (e && e.code) || 'mic'; return null; });
    if (!stream) { emit('ended', micError); return; }
    const call = {
        id: start.callId, key: start.callerKey, stream, pc: null, audio: remoteAudio(),
        done: false, accepted: false, answered: false, connected: false,
        stopRing: null, poll: 0, ringTimer: 0, connectTimer: 0, dropTimer: 0, emit
    };
    current = call;

    const finish = async (status, reason, tell) => {
        if (call.done) return;
        call.done = true;
        clearTimeout(call.poll); clearTimeout(call.ringTimer); clearTimeout(call.connectTimer); clearTimeout(call.dropTimer);
        if (call.stopRing) call.stopRing();
        if (tell) { try { await api(call.id, call.key, 'end', { reason: tell }, 'POST', true); } catch { } }
        call.stream.getTracks().forEach(t => t.stop());
        try { call.pc && call.pc.close(); } catch { }
        try { call.audio.srcObject = null; call.audio.remove(); } catch { }
        if (current === call) current = null;
        emit('ended', reason || status);
    };
    call.finish = finish;

    try {
        const pc = call.pc = new RTCPeerConnection(iceConfig(start.iceServers));
        stream.getTracks().forEach(t => pc.addTrack(t, stream));
        pc.ontrack = e => {
            call.audio.srcObject = e.streams[0] || new MediaStream([e.track]);
            call.audio.play().catch(() => { });
        };
        pc.onconnectionstatechange = () => {
            const s = pc.connectionState;
            if (s === 'connected') {
                clearTimeout(call.dropTimer);
                clearTimeout(call.connectTimer);
                if (!call.connected) { call.connected = true; emit('connected'); }
            } else if (s === 'failed') {
                finish('failed', call.connected ? 'lost' : 'failed', 'failed');
            } else if (s === 'disconnected') {
                clearTimeout(call.dropTimer);
                call.dropTimer = setTimeout(() => {
                    if (pc.connectionState !== 'connected') finish('failed', 'lost', 'lost');
                }, 10000);
            }
        };
        const offer = await pc.createOffer({ offerToReceiveAudio: true });
        await pc.setLocalDescription(offer);
        await waitIce(pc);
        if (call.done) return;
        await api(call.id, call.key, 'offer', { sdp: pc.localDescription.sdp });
    } catch (e) {
        finish('failed', e && e.status === 404 ? 'lost' : 'failed', 'failed');
        return;
    }

    emit('ringing');
    call.stopRing = ringback();
    call.ringTimer = setTimeout(() => { if (!call.accepted) finish('missed', 'missed', 'missed'); }, (start.ringSeconds || 45) * 1000);

    const tick = async () => {
        if (call.done) return;
        try {
            const s = await api(call.id, call.key, 'state', null, 'GET');
            if (call.done) return;
            if (s.status === 'accepted' && !call.accepted) {
                call.accepted = true;
                clearTimeout(call.ringTimer);
                if (call.stopRing) { call.stopRing(); call.stopRing = null; }
                emit('connecting');
                call.connectTimer = setTimeout(() => { if (!call.connected) finish('failed', 'failed', 'failed'); }, CONNECT_TIMEOUT_MS);
            }
            if (s.answer && !call.answered) {
                call.answered = true;
                await call.pc.setRemoteDescription({ type: 'answer', sdp: s.answer });
            }
            if (TERMINAL.includes(s.status)) { finish(s.status, s.status === 'ended' || SPECIAL.includes(s.endReason) ? (s.endReason || 'ended') : s.status); return; }
        } catch (e) {
            if (e && e.status === 404) { finish('ended', 'lost'); return; }
        }
        call.poll = setTimeout(tick, call.connected ? 2000 : 1000);
    };
    call.poll = setTimeout(tick, 800);
}

export function mute(on) {
    if (!current) return false;
    current.stream.getAudioTracks().forEach(t => { t.enabled = !on; });
    return !!on;
}

export function hangup(reason) {
    releasePendingMic();
    const call = current;
    if (!call || !call.finish) return;
    call.finish('ended', reason === 'replaced' ? 'cancelled' : 'ended', call.accepted ? 'caller' : 'cancelled');
}

window.addEventListener('pagehide', () => {
    const call = current;
    if (call && !call.done) {
        try { api(call.id, call.key, 'end', { reason: 'caller' }, 'POST', true); } catch { }
    }
});
