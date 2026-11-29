// Checks of the kiosk side of the natural voice (kiosk-neural.js + the neural path of kiosk-voice.js) with stubbed fetch / Cache Storage / Audio / speechSynthesis.
// Run: node kiosk-voice.test.mjs      (exit code 1 when a check fails)
import { pathToFileURL } from 'node:url';
import path from 'node:path';

const face = path.resolve(import.meta.dirname, '../../src/Sikkhaloy.App/wwwroot/face');
const { createNeural, CACHE_NAME } = await import(pathToFileURL(path.join(face, 'kiosk-neural.js')).href);
const { createVoice } = await import(pathToFileURL(path.join(face, 'kiosk-voice.js')).href);
const { tIn } = await import(pathToFileURL(path.join(face, 'kiosk-i18n.js')).href);

let passed = 0, failed = 0;
const check = (name, ok, detail = '') => { ok ? passed++ : failed++; console.log(`${ok ? 'PASS' : 'FAIL'}  ${name}${ok || !detail ? '' : '   -> ' + detail}`); };
const wait = ms => new Promise(r => setTimeout(r, ms));
const mp3 = () => new Blob([new Uint8Array(400).fill(7)], { type: 'audio/mpeg' });

// ---- stubs
function fakeCaches() {
    const stores = new Map();
    return {
        stores,
        async open(name) {
            if (!stores.has(name)) stores.set(name, new Map());
            const m = stores.get(name);
            return {
                async match(url) { return m.get(url) ?? undefined; },
                async put(url, response) { m.set(url, response); },
                async keys() { return [...m.keys()].map(url => ({ url })); },
                async delete(req) { return m.delete(typeof req === 'string' ? req : req.url); }
            };
        }
    };
}
function fakeAudio(log, behaviour = {}) {
    return class FakeAudio {
        constructor(src) { this.src = src; this.volume = 1; this.paused = false; log.created.push(this); }
        async play() { if (behaviour.reject) throw new Error('NotAllowedError'); log.played.push({ src: this.src, volume: this.volume }); }
        pause() { this.paused = true; }
    };
}
function fakeUrl() { let n = 0; return { createObjectURL: () => 'blob:test/' + (++n), revokeObjectURL() { } }; }
function fakeSynth() {
    const spoken = [];
    return {
        spoken, speaking: false, pending: false,
        speak(u) { spoken.push(u.text); }, cancel() { }, getVoices: () => [{ name: 'Bn', lang: 'bn-BD', localService: true }, { name: 'En', lang: 'en-US', localService: true }]
    };
}
class Utt { constructor(text) { this.text = text; } }
function memStorage() { const m = new Map(); return { getItem: k => m.get(k) ?? null, setItem: (k, v) => m.set(k, String(v)) }; }

function setup({ fetchLine, audio = {}, tag = 'abc12345', provider = 'azure', caches = fakeCaches(), withSynth = true, waitMs = 80, nowFn = Date.now, lang = 'bn' } = {}) {
    const log = { created: [], played: [], beeps: [], fetches: [] };
    const synth = withSynth ? fakeSynth() : null;
    const neural = createNeural({
        fetchLine: async (text, l, warm) => { log.fetches.push({ text, lang: l, warm }); return fetchLine(text, l, warm); },
        Audio: fakeAudio(log, audio), URL: fakeUrl(), caches, Response, waitMs, now: nowFn, sleep: () => Promise.resolve()
    });
    neural.configure({ provider, tag, warm: true });
    const voice = createVoice({ getLang: () => lang, tIn, storage: memStorage(), synth, Utterance: Utt, neural, now: nowFn, fallback: k => log.beeps.push(k) });
    return { log, synth, neural, voice, caches };
}
const person = { t: 'S', id: 5, name: 'রহিম' };
const ok200 = async () => ({ status: 200, blob: mp3() });

// ---- text: the neural voice speaks exactly the sentence the browser voice would (same rules incl. the schedule label)
{
    const browser = createVoice({ getLang: () => 'bn', tIn, storage: memStorage(), synth: fakeSynth(), Utterance: Utt });
    browser.announce('ok', person, { schedule: 'সকাল' });
    const want = browser.last.text;
    const { log, voice } = setup({ fetchLine: ok200 });
    voice.announce('ok', person, { schedule: 'সকাল' });
    await wait(40);
    check('text: the natural voice is asked for the same sentence as the browser voice (name + schedule label rule)', log.fetches.length === 1 && log.fetches[0].text === want && want.includes('রহিম') && want.includes('সকাল'), `${log.fetches[0]?.text} | ${want}`);
    check('play: the MP3 is played with an Audio element at the voice volume, the browser voice stays silent', log.played.length === 1 && log.played[0].volume === 1 && log.played[0].src.startsWith('blob:'));
}
// ---- inactive = browser voice as before
{
    const { log, synth, voice } = setup({ fetchLine: ok200, provider: '' });
    voice.announce('ok', person);
    await wait(20);
    check('off: no provider in the config -> the browser voice speaks, nothing is fetched', synth.spoken.length === 1 && log.fetches.length === 0 && log.played.length === 0 && voice.describe().neural === '');
}
// ---- cache: memory, then Cache Storage after a restart
{
    const caches = fakeCaches();
    const a = setup({ fetchLine: ok200, caches });
    a.voice.announce('ok', person, undefined);
    await wait(40);
    a.voice.announce('dup', null);
    await wait(40);
    const second = setup({ fetchLine: async () => ({ status: 0 }), caches });
    second.voice.announce('ok', person);
    await wait(40);
    check('cache: a line heard once is kept on the tablet (Cache Storage "' + CACHE_NAME + '") and plays after a restart even with no network', second.log.played.length === 1 && second.log.fetches.length === 0 && caches.stores.get(CACHE_NAME).size === 2);
    const again = setup({ fetchLine: ok200 });
    again.voice.announce('ok', person); await wait(40);
    again.voice.announce('ok', { ...person, id: 6 }, undefined); await wait(40);      // another person, same name: the 10 s repeat rule is per person
    check('cache: the same sentence is fetched only once per session (memory)', again.log.fetches.length === 1 && again.log.played.length === 2, `${again.log.fetches.length}`);
}
// ---- slow line: the browser voice says it, the line is kept for next time
{
    let release;
    const slow = () => new Promise(r => { release = () => r({ status: 200, blob: mp3() }); });
    const { log, synth, voice, neural } = setup({ fetchLine: slow, waitMs: 60 });
    voice.announce('ok', person);
    await wait(120);
    check('slow: not there within the wait -> the browser voice says the same sentence at once', synth.spoken.length === 1 && log.played.length === 0 && synth.spoken[0].includes('রহিম'));
    release();
    await wait(30);
    check('slow: the line is kept when it arrives, the next time it plays instantly', neural.has(synth.spoken[0], 'bn'));
}
// ---- failures turn the voice off quickly
{
    let t = 1_000_000;
    const { log, synth, voice, neural } = setup({ fetchLine: async () => ({ status: 0 }), nowFn: () => t });
    voice.announce('ok', person);
    await wait(40);
    const first = synth.spoken.length;
    t += 12000;      // beyond the 10 s repeat window, inside the 30 s "down" window
    voice.announce('ok', person);
    await wait(40);
    check('offline: the first miss falls back to the browser voice and opens the circuit - the next announcement does not wait or fetch again', first === 1 && synth.spoken.length === 2 && log.fetches.length === 1 && neural.status === 'down');
    t += 40000;
    voice.announce('ok', person);
    await wait(40);
    check('offline: after 30 s the server is tried again', log.fetches.length === 2);
}
{
    const { log, synth, voice, neural } = setup({ fetchLine: async () => ({ status: 409 }) });
    voice.announce('ok', person); await wait(40);
    check('server says "not used by this school / no key" (409) -> natural voice switched off until the config changes, browser voice speaks', synth.spoken.length === 1 && !neural.active && neural.status === 'off');
    neural.configure({ provider: 'elevenlabs', tag: 'newtag000' });
    check('a changed voice (new tag) in the config switches it on again', neural.active);
}
{
    let t = 5_000_000;
    const { neural, voice, log } = setup({ fetchLine: async () => ({ status: 429 }), nowFn: () => t });
    voice.announce('ok', person); await wait(40);
    check('quota (429): no new lines are asked for 5 minutes', neural.status === 'down' && neural.lastError === 'quota');
}
// ---- browser refuses the Audio
{
    const { log, synth, voice } = setup({ fetchLine: ok200, audio: { reject: true } });
    voice.announce('ok', person); await wait(60);
    check('autoplay refused by the browser -> the browser voice is tried (then the beep)', synth.spoken.length === 1 && log.played.length === 0);
}
// ---- no browser speech at all
{
    const { log, voice } = setup({ fetchLine: ok200, withSynth: false });
    const r = voice.announce('ok', person); await wait(40);
    check('no speechSynthesis on the device: the natural voice still speaks', r === true && log.played.length === 1 && voice.usable() === true);
    const bad = setup({ fetchLine: async () => ({ status: 500 }), withSynth: false });
    bad.voice.announce('ok', person); await wait(60);
    check('no speechSynthesis and the natural voice fails -> the beep fallback is used', bad.log.beeps.length === 1 && bad.log.beeps[0] === 'ok');
}
// ---- latest wins
{
    let n = 0;
    const slowThenFast = async text => { n++; if (n === 1) { await wait(200); } return { status: 200, blob: mp3() }; };
    const { log, synth, voice } = setup({ fetchLine: slowThenFast, waitMs: 300 });
    voice.announce('ok', person);
    await wait(10);
    voice.announce('ok', { t: 'S', id: 9, name: 'করিম' });
    await wait(400);
    check('latest wins: a newer announcement replaces the one still loading (the old one is never played late)', log.played.length === 1 && synth.spoken.length === 0, `${log.played.length} ${synth.spoken.length}`);
}
// ---- muted / voice off
{
    const { log, voice } = setup({ fetchLine: ok200 });
    voice.setMuted(true); voice.announce('ok', person); voice.setMuted(false); voice.setOn(false);
    const r = voice.announce('ok', person); await wait(30);
    check('muted / voice off: nothing is fetched or played', log.fetches.length === 0 && log.played.length === 0 && r === false);
}
// ---- prefetch + lineFor + test button
{
    const { log, voice, neural } = setup({ fetchLine: ok200 });
    const line = voice.lineFor('ok', person);
    neural.prefetch(line.text, line.lang);
    await wait(30);
    voice.announce('ok', person); await wait(30);
    check('prefetch: a line fetched on recognition is played at once when the punch is answered (one fetch in total)', log.fetches.length === 1 && log.played.length === 1 && line.lang === 'bn');
    const t = voice.test({ t: 'S', id: 0, name: 'রহিম' }); await wait(30);
    check('test button: speaks with the natural voice and says which one', t.ok && t.neural === true && t.voice === 'azure' && log.played.length === 2);
    const off = setup({ fetchLine: ok200, provider: '' });
    check('lineFor: null when the natural voice is off', off.voice.lineFor('ok', person) === null);
}
// ---- English tablet
{
    const { log, voice } = setup({ fetchLine: ok200, lang: 'en' });
    voice.announce('ok', { t: 'S', id: 1, name: 'রহিম' }); await wait(30);
    check('English: the sentence is English and a Bangla name is transliterated for the voice', log.fetches[0]?.lang === 'en' && /^Thank you, Rohim|^Thank you, Rahim|^Thank you, R/.test(log.fetches[0]?.text ?? '') && !/[\u0980-\u09FF]/.test(log.fetches[0]?.text ?? ''), log.fetches[0]?.text);
}
// ---- warm-up
{
    const calls = [];
    const { neural } = setup({ fetchLine: async (text, l, warm) => { calls.push({ text, warm }); return { status: calls.length >= 3 ? 429 : 204 }; } });
    const n = await neural.warm([{ text: 'a', lang: 'bn' }, { text: 'b', lang: 'bn' }, { text: 'c', lang: 'bn' }, { text: 'd', lang: 'bn' }]);
    check('warm-up: asks the server (warm=true, no audio kept) one line after the other and stops at the first "not now" (429)', calls.length === 3 && calls.every(c => c.warm === true) && n === 2 && neural.status === 'down');
}
// ---- another voice forgets the old lines
{
    const caches = fakeCaches();
    const a = setup({ fetchLine: ok200, caches, tag: 'oldtag000' });
    a.voice.announce('ok', person); await wait(40);
    a.neural.configure({ provider: 'azure', tag: 'newtag111' });
    await wait(30);
    check('a new voice tag removes the saved lines of the old voice from the tablet', [...caches.stores.get(CACHE_NAME).keys()].every(k => k.includes('/newtag111/')) && caches.stores.get(CACHE_NAME).size === 0);
}
// ---- ElevenLabs credits finished: the server answers with the normal voice (X-Voice-Fallback) - played, but never kept under the ElevenLabs voice
{
    const caches = fakeCaches();
    const a = setup({ fetchLine: async () => ({ status: 200, blob: mp3(), fallback: true }), caches, provider: 'elevenlabs' });
    a.voice.announce('ok', person); await wait(40);
    check('credit fallback: the normal voice line is played', a.log.played.length === 1 && a.log.fetches.length === 1);
    check('credit fallback: it is NOT saved on the tablet (no ElevenLabs cache entry, so a recharge brings the ElevenLabs voice back at once)', !caches.stores.has(CACHE_NAME) || caches.stores.get(CACHE_NAME).size === 0);
    a.voice.announce('dup', null); await wait(40);
    const again = setup({ fetchLine: async () => ({ status: 200, blob: mp3() }), caches, provider: 'elevenlabs' });
    again.voice.announce('ok', person); await wait(40);
    check('credit fallback: after a recharge the same line is fetched again (not served from an old fallback copy) and then kept', again.log.fetches.length === 1 && caches.stores.get(CACHE_NAME).size === 1);
}
console.log(`\n${passed} passed, ${failed} failed`);
process.exit(failed === 0 ? 0 : 1);