// Settings page "Listen to the voice": plays one MP3 (base64) made by the server with the provider that is on the form.
let current = null;
export function playBase64(base64) {
    stop();
    current = new Audio('data:audio/mpeg;base64,' + base64);
    return current.play().then(() => true, () => false);
}
// Voice drop-down preview: the https sample of an ElevenLabs voice. Resolves true when it started, false when the browser refused / the file failed.
export function playUrl(url) {
    stop();
    if (!/^https:\/\//i.test(url || '')) return Promise.resolve(false);
    current = new Audio(url);
    return current.play().then(() => true, () => false);
}
export function stop() {
    try { current?.pause(); } catch { /* ignore */ }
    current = null;
}