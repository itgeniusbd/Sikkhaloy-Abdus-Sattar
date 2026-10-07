// Sikkhaloy AI assistant: voice input (Phase 3). Web Speech API only; nothing is recorded or uploaded by this
// module. Browsers/WebViews without SpeechRecognition report supported() = false and the mic button stays hidden.
let rec = null;

function api() {
    return window.SpeechRecognition || window.webkitSpeechRecognition || null;
}

export function supported() {
    return !!api() && (window.isSecureContext !== false);
}

export function start(dotnet, lang) {
    const SR = api();
    if (!SR) return false;
    stop();
    const r = new SR();
    r.lang = lang || 'bn-BD';
    r.interimResults = true;
    r.continuous = false;
    r.maxAlternatives = 1;
    let finalText = '';
    let ended = false;
    r.onresult = (e) => {
        let interim = '';
        for (let i = e.resultIndex; i < e.results.length; i++) {
            const res = e.results[i];
            if (res.isFinal) finalText += res[0].transcript + ' ';
            else interim += res[0].transcript;
        }
        dotnet.invokeMethodAsync('OnVoiceText', (finalText + interim).trim(), false).catch(() => { });
    };
    r.onerror = (e) => {
        dotnet.invokeMethodAsync('OnVoiceError', (e && e.error) || 'error').catch(() => { });
    };
    r.onend = () => {
        if (ended) return;
        ended = true;
        if (rec === r) rec = null;
        dotnet.invokeMethodAsync('OnVoiceText', finalText.trim(), true).catch(() => { });
    };
    try {
        r.start();
        rec = r;
        return true;
    } catch (err) {
        return false;
    }
}

export function stop() {
    const r = rec;
    rec = null;
    if (r) {
        try { r.stop(); } catch (err) { /* already stopped */ }
    }
}