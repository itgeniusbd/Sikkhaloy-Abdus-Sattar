// Natural voice of the gate kiosk. The server (SyncApi, FaceVoiceService) makes the MP3 of a sentence with the school's provider (Azure neural / ElevenLabs incl. a cloned voice /
// VoiceStudio), keeps it on disk and hands it to the tablet; this module fetches it, keeps it on the tablet too (memory + Cache Storage, so a line that was heard once plays
// instantly and also works offline) and plays it with an Audio element. Pure module: the page hands in fetchLine / caches / Audio / URL, so it can be tested with stubs.
//   play(text, lang, volume, isCurrent?)  -> Promise<boolean>   true = handled (playing, or a newer announcement took over); false = the caller must use the browser voice
//   prefetch(text, lang)                  -> start loading a line that is likely to be spoken soon
//   warm(items, opts)                     -> ask the server to prepare lines in the background (no audio comes back)
// Whatever goes wrong (no key, quota, provider down, offline, slow) turns into "false" quickly and the circuit stays open for a while, so the gate never waits for a broken voice.
export const WAIT_MS = 2500;             // an announcement waits this long for a line that is not on the tablet yet, then the browser voice says it (the line is still kept for next time)
export const DOWN_MS = 30000;            // after a failed / slow call the server is not asked again for this long (cached lines still play)
export const QUOTA_DOWN_MS = 300000;     // the school's daily allowance is used up: do not ask for new lines for 5 minutes
export const CACHE_NAME = 'kiosk-voice-lines-v1';     // NOT "face-kiosk-*": the service worker deletes those on update
const MEM_MAX = 200;
const CACHE_MAX = 1500;

export function createNeural(env) {
    const now = env.now ?? (() => Date.now());
    const AudioCtor = 'Audio' in env ? env.Audio : (typeof Audio !== 'undefined' ? Audio : null);
    const urls = 'URL' in env ? env.URL : (typeof URL !== 'undefined' ? URL : null);
    const storage = 'caches' in env ? env.caches : (typeof caches !== 'undefined' ? caches : null);
    const ResponseCtor = 'Response' in env ? env.Response : (typeof Response !== 'undefined' ? Response : null);
    const sleep = env.sleep ?? (ms => new Promise(r => setTimeout(r, ms)));
    const mem = new Map();               // key -> Blob (insertion order = age)
    const inflight = new Map();
    let cfg = { provider: '', tag: '', warm: false };
    let downUntil = 0, lastError = '', offByServer = false, seq = 0, current = null, cachePromise = null;

    const supported = () => !!(AudioCtor && urls && env.fetchLine);
    const key = (text, lang) => `https://voice.invalid/${cfg.tag}/${lang}/${encodeURIComponent(text)}`;
    const isDown = () => now() < downUntil;
    const open = () => {
        if (!storage) return Promise.resolve(null);
        cachePromise ??= Promise.resolve().then(() => storage.open(CACHE_NAME)).catch(() => null);
        return cachePromise;
    };

    async function cacheGet(k) {
        try { const c = await open(); const hit = c ? await c.match(k) : null; return hit ? await hit.blob() : null; } catch { return null; }
    }
    async function cachePut(k, blob) {
        try {
            const c = await open();
            if (!c || !ResponseCtor) return;
            await c.put(k, new ResponseCtor(blob, { headers: { 'Content-Type': blob.type || 'audio/mpeg' } }));
            const all = await c.keys();
            for (let i = 0; i < all.length - CACHE_MAX; i++) await c.delete(all[i]);
        } catch { /* storage full or not allowed: the line still plays from memory */ }
    }
    function remember(k, blob) {
        mem.delete(k);
        mem.set(k, blob);
        while (mem.size > MEM_MAX) mem.delete(mem.keys().next().value);
    }
    function trip(ms, why) { downUntil = now() + ms; lastError = why; }

    function load(text, lang) {
        const k = key(text, lang);
        if (mem.has(k)) return Promise.resolve(mem.get(k));
        if (inflight.has(k)) return inflight.get(k);
        const p = (async () => {
            const saved = await cacheGet(k);
            if (saved) { remember(k, saved); return saved; }
            if (isDown() || offByServer) return null;
            const r = await env.fetchLine(text, lang, false);
            if (r.status === 200 && r.blob && r.blob.size > 200) {
                // the school's ElevenLabs credits are finished: this is the normal voice. It is played now but NOT kept on the tablet under the ElevenLabs voice (it would stay there after a recharge)
                if (r.fallback) { lastError = 'credit'; return r.blob; }
                remember(k, r.blob); cachePut(k, r.blob); lastError = ''; return r.blob;
            }
            if (r.status === 409 || r.status === 401) { offByServer = true; lastError = 'server-off'; }       // the school does not use it (any more) / the device is not valid
            else if (r.status === 429) trip(QUOTA_DOWN_MS, 'quota');
            else trip(DOWN_MS, r.status ? 'http-' + r.status : 'offline');
            return null;
        })().catch(() => { trip(DOWN_MS, 'error'); return null; }).finally(() => inflight.delete(k));
        inflight.set(k, p);
        return p;
    }

    function stop() {
        seq++;
        const c = current;
        current = null;
        if (c) { try { c.audio.pause(); } catch { /* ignore */ } try { urls.revokeObjectURL(c.url); } catch { /* ignore */ } }
    }

    return {
        /** the provider + tag of the kiosk config ('' = the browser voice). A new tag (another voice) forgets what was saved for the old one. */
        configure(next) {
            const provider = next && next.provider ? String(next.provider) : '';
            const tag = next && next.tag ? String(next.tag) : '';
            const changed = tag !== cfg.tag || provider !== cfg.provider;
            cfg = { provider, tag, warm: !!(next && next.warm) };
            if (changed) { mem.clear(); offByServer = false; downUntil = 0; lastError = ''; this.prune(); }
        },
        /** drop the saved lines of other voices (best effort) */
        async prune() {
            try {
                const c = await open();
                if (!c) return;
                const keep = `https://voice.invalid/${cfg.tag}/`;
                for (const r of await c.keys()) if (!r.url.startsWith(keep)) await c.delete(r);
            } catch { /* ignore */ }
        },
        get provider() { return cfg.provider; },
        get warmNames() { return cfg.warm; },
        get tag() { return cfg.tag; },
        get active() { return !!cfg.provider && !!cfg.tag && supported() && !offByServer; },
        /** ok | down (the server / the provider does not answer right now) | off (browser voice) */
        get status() { return !this.active ? 'off' : isDown() ? 'down' : 'ok'; },
        get lastError() { return lastError; },
        has(text, lang) { return mem.has(key(text, lang)); },
        load,
        prefetch(text, lang) { if (this.active) load(text, lang); },
        async play(text, lang, volume, isCurrent = () => true) {
            if (!this.active) return false;
            const wait = new Promise(r => setTimeout(() => r(null), env.waitMs ?? WAIT_MS));
            const blob = await Promise.race([load(text, lang), wait]);
            if (!isCurrent()) return true;               // a newer announcement took over: nothing to say any more
            if (!blob) { if (!isDown() && !offByServer && !lastError) lastError = 'slow'; return false; }
            stop();
            const url = urls.createObjectURL(blob);
            const audio = new AudioCtor(url);
            audio.volume = Math.max(0, Math.min(1, volume));
            const done = () => { if (current && current.audio === audio) { current = null; try { urls.revokeObjectURL(url); } catch { /* ignore */ } } };
            audio.onended = done;
            audio.onerror = done;
            current = { audio, url };
            try {
                await audio.play();
                return true;
            } catch {
                done();
                return false;                          // the browser refused to play (no tap yet): the browser voice / beep is tried instead
            }
        },
        stop,
        /**
         * Ask the server to prepare these lines ({text, lang}) one after the other, so they are on its disk when somebody needs them. Stops at the first answer that
         * says "not now" (no key, quota, offline). Returns how many lines the server confirmed. opts: { gapMs, shouldStop() }
         */
        async warm(items, opts = {}) {
            if (!this.active) return 0;
            let done = 0;
            for (const it of items) {
                if (!this.active || isDown() || (opts.shouldStop && opts.shouldStop())) break;
                const r = await env.fetchLine(it.text, it.lang, true).catch(() => ({ status: 0 }));
                if (r.status === 204 || r.status === 200) done++;
                else if (r.status === 429) { trip(QUOTA_DOWN_MS, 'quota'); break; }
                else if (r.status === 409 || r.status === 401) { offByServer = true; lastError = 'server-off'; break; }
                else if (r.status === 400) continue;
                else { trip(DOWN_MS, r.status ? 'http-' + r.status : 'offline'); break; }
                await sleep(opts.gapMs ?? 300);
            }
            return done;
        }
    };
}