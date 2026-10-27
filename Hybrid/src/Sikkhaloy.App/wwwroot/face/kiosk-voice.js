// Spoken announcements of the gate kiosk (browser SpeechSynthesis). Pure module: the page hands in everything it needs,
// so it can be tested with a stubbed speechSynthesis.
//   announce(kind, person, opts?)  opts: { schedule, exit } = the schedule name to say (older server / offline: none)   kind: ok | late | dup | bad   -> true when handled (spoken, muted or repeated), false = play the beep instead
// A natural voice (kiosk-neural.js: Azure neural / ElevenLabs / a cloned voice, made by the server) is used when env.neural is active; the browser voice below is then the
// fallback for a line that could not be fetched in time (offline, no key, quota, provider down). The sentence is the same for both, so the text rules never differ.
// One announcement at a time: a new one cancels the one still running (latest wins), so the voice never lags behind the gate.
export const VOICE_KEY = 'face.kiosk.voice';
export const REPEAT_MS = 10000;          // the same sentence for the same person is not repeated within this time

export const hasBangla = text => /[\u0980-\u09FF]/.test(text || '');

// ---- Bangla -> Latin, good enough for an English voice to read a name (not a spelling authority)
const CONS = { 'ক': 'k', 'খ': 'kh', 'গ': 'g', 'ঘ': 'gh', 'ঙ': 'ng', 'চ': 'ch', 'ছ': 'chh', 'জ': 'j', 'ঝ': 'jh', 'ঞ': 'n', 'ট': 't', 'ঠ': 'th', 'ড': 'd', 'ঢ': 'dh', 'ণ': 'n', 'ত': 't', 'থ': 'th', 'দ': 'd', 'ধ': 'dh', 'ন': 'n', 'প': 'p', 'ফ': 'f', 'ব': 'b', 'ভ': 'bh', 'ম': 'm', 'য': 'j', 'র': 'r', 'ল': 'l', 'শ': 'sh', 'ষ': 'sh', 'স': 's', 'হ': 'h', '\u09DC': 'r', '\u09DD': 'rh', '\u09DF': 'y', 'ৎ': 't' };
const VOW = { 'অ': 'o', 'আ': 'a', 'ই': 'i', 'ঈ': 'i', 'উ': 'u', 'ঊ': 'u', 'ঋ': 'ri', 'এ': 'e', 'ঐ': 'oi', 'ও': 'o', 'ঔ': 'ou' };
const SIGN = { 'া': 'a', 'ি': 'i', 'ী': 'i', 'ু': 'u', 'ূ': 'u', 'ৃ': 'ri', 'ে': 'e', 'ৈ': 'oi', 'ো': 'o', 'ৌ': 'ou' };
const MARK = { 'ং': 'ng', 'ঃ': 'h', 'ঁ': '' };
export function translit(text) {
    const s = (text || '').normalize('NFC').replace(/\u09A1\u09BC/g, '\u09DC').replace(/\u09A2\u09BC/g, '\u09DD').replace(/\u09AF\u09BC/g, '\u09DF');
    const chars = Array.from(s);
    let out = '';
    for (let i = 0; i < chars.length; i++) {
        const c = chars[i], next = chars[i + 1];
        if (c in CONS) {
            out += CONS[c];
            if (next === '্') { i++; continue; }                       // conjunct: no vowel
            if (next && next in SIGN) continue;                         // the vowel sign follows
            const after = chars[i + 1];
            if (after && (after in CONS || after in VOW)) out += 'o';   // inherent vowel inside a word
        } else if (c in VOW) out += VOW[c];
        else if (c in SIGN) out += SIGN[c];
        else if (c in MARK) out += MARK[c];
        else if (c === '্' || c === '\u200c' || c === '\u200d') continue;
        else if (/[\u09E6-\u09EF]/.test(c)) out += String(c.charCodeAt(0) - 0x09E6);
        else out += c;
    }
    return out.replace(/\b([a-z])/g, m => m.toUpperCase());
}

/** ALL-CAPS Latin names are read as spelled-out letters by some voices: Title Case them for speech. */
export const speakable = name => (name || '').trim().replace(/\s+/g, ' ').replace(/\b([A-Z])([A-Z]+)\b/g, (_, a, b) => a + b.toLowerCase());

function load(storage) {
    const cfg = { on: true, name: true, vol: 1, muted: false };
    try {
        const saved = JSON.parse(storage.getItem(VOICE_KEY) || 'null');
        if (saved && typeof saved === 'object') {
            if (typeof saved.on === 'boolean') cfg.on = saved.on;
            if (typeof saved.name === 'boolean') cfg.name = saved.name;
            if (typeof saved.muted === 'boolean') cfg.muted = saved.muted;
            if (typeof saved.vol === 'number' && saved.vol >= 0 && saved.vol <= 1) cfg.vol = saved.vol;
        }
    } catch { /* corrupt: defaults */ }
    return cfg;
}

/** env: { getLang(), tIn(lang, key, ...args), storage, fallback(kind) (the beep), synth?, Utterance?, now?() } */
export function createVoice(env) {
    const synth = 'synth' in env ? env.synth : (typeof speechSynthesis !== 'undefined' ? speechSynthesis : null);
    const Utter = 'Utterance' in env ? env.Utterance : (typeof SpeechSynthesisUtterance !== 'undefined' ? SpeechSynthesisUtterance : null);
    const now = env.now ?? (() => Date.now());
    const cfg = load(env.storage);
    const recent = new Map();
    let seq = 0, timer = 0, unlocked = false, last = null;

    const neural = env.neural || null;
    const neuralOn = () => !!(neural && neural.active);
    const supported = () => !!(synth && Utter);
    const voices = () => { try { return supported() ? Array.from(synth.getVoices() || []) : []; } catch { return []; } };
    const norm = v => (v.lang || '').toLowerCase().replace('_', '-');
    const rank = (v, lang) => {
        const l = norm(v);
        const base = lang === 'bn' ? (l === 'bn-bd' ? 3 : l === 'bn-in' ? 2 : l.startsWith('bn') ? 1 : 0)
            : (l === 'en-us' || l === 'en-gb' ? 3 : l === 'en-in' ? 2 : l.startsWith('en') ? 1 : 0);
        return base ? base + (v.localService ? 0.5 : 0) : 0;
    };
    /** best voice for 'bn' | 'en', or null */
    function pick(lang) {
        let best = null, score = 0;
        for (const v of voices()) { const r = rank(v, lang); if (r > score) { best = v; score = r; } }
        return best;
    }

    function save() { try { env.storage.setItem(VOICE_KEY, JSON.stringify(cfg)); } catch { /* storage full */ } }

    function say(text, lang, voice, kind) {
        const mine = ++seq;
        clearTimeout(timer);
        if (neural) neural.stop();
        const busy = !!(synth.speaking || synth.pending);
        if (busy) synth.cancel();
        const go = () => {
            if (mine !== seq) return;                 // a newer announcement took over
            const u = new Utter(text);
            u.lang = voice && voice.lang ? voice.lang : lang === 'bn' ? 'bn-BD' : 'en-US';
            if (voice) u.voice = voice;
            u.volume = cfg.vol;
            u.rate = 0.95;
            u.onerror = e => { if (mine === seq && e && e.error !== 'canceled' && e.error !== 'interrupted') env.fallback?.(kind); };
            last = { text, lang: u.lang };
            synth.speak(u);
        };
        if (busy) timer = setTimeout(go, 60); else go();
    }

    /** the sentence for an outcome and the language / voice it is spoken in */
    function plan(kind, person, opts, browserOnly) {
        const asked = env.getLang() === 'en' ? 'en' : 'bn';
        const useNeural = !browserOnly && neuralOn();
        let lang = asked, voice = null;
        if (!useNeural) {
            voice = pick(asked);
            if (!voice && asked === 'bn') { voice = pick('en'); lang = 'en'; }     // no Bangla voice: the English one, English words
            if (!voice && voices().length === 0) return null;                       // no voice at all
        }
        let name = cfg.name && person ? speakable(person.name) : '';
        if (name && lang === 'en' && hasBangla(name)) name = translit(name);     // an English voice cannot read Bangla letters
        // the schedule the punch belongs to ("Night teacher"), when the server named one: said instead of the plain sentence
        let sch = opts && opts.schedule ? String(opts.schedule).trim() : '';
        if (sch && lang === 'en' && hasBangla(sch)) sch = translit(sch);
        let text;
        if (sch && (kind === 'ok' || kind === 'late' || kind === 'dup')) {
            if (kind === 'dup') text = env.tIn(lang, 'k.say.dupSch', sch);
            else {
                // by the punch's own state: present / late / very late (Late Abs) / exit, each with the schedule's name
                const sk = opts.exit ? 'exit' : opts.state === 'Late Abs' ? 'lateAbs' : (opts.state === 'Late' || kind === 'late') ? 'late' : 'present';
                text = name ? env.tIn(lang, 'k.say.s.' + sk, name, sch) : env.tIn(lang, 'k.say.s.' + sk + 'NoName', sch);
            }
        } else {
            text = kind === 'ok'
                ? (name ? env.tIn(lang, 'k.say.ok', name) : env.tIn(lang, 'k.say.okNoName'))
                : env.tIn(lang, 'k.say.' + kind);
        }
        return { text, lang, voice, neural: useNeural };
    }

    /** the natural voice speaks the line; when it cannot (not there in time, no key, offline, the browser refused to play) the browser voice says the same sentence, else the beep */
    function speakNeural(p, kind, person, opts) {
        const mine = ++seq;
        clearTimeout(timer);
        try { if (supported()) synth.cancel(); } catch { /* ignore */ }
        neural.play(p.text, p.lang, cfg.vol, () => mine === seq).then(ok => {
            if (ok || mine !== seq) return;
            const b = supported() ? plan(kind, person, opts, true) : null;
            if (b) say(b.text, b.lang, b.voice, kind); else env.fallback?.(kind);
        }, () => { if (mine === seq) env.fallback?.(kind); });
    }

    return {
        cfg, supported, voices, pick, save,
        /** something can speak: the browser voice or the natural voice */
        usable() { return supported() || neuralOn(); },
        /** the sentence (and its language) an outcome is spoken with right now, for the natural voice to prepare in advance; null = nothing to prepare */
        lineFor(kind, person, opts) {
            if (!neuralOn() || !cfg.on || cfg.muted) return null;
            const p = plan(kind, person, opts, false);
            return p ? { text: p.text, lang: p.lang } : null;
        },
        get last() { return last; },
        setOn(v) { cfg.on = !!v; save(); if (!cfg.on) this.stop(); },
        setName(v) { cfg.name = !!v; save(); },
        setVol(v) { cfg.vol = Math.max(0, Math.min(1, v)); save(); },
        setMuted(v) { cfg.muted = !!v; save(); if (cfg.muted) this.stop(); },
        stop() { seq++; clearTimeout(timer); try { synth?.cancel(); } catch { /* ignore */ } if (neural) neural.stop(); },
        /** first user gesture: lets the browser speak later without another tap */
        unlock() {
            if (unlocked || !supported()) return;      // (the natural voice plays through an Audio element: the same first tap unlocks it)
            unlocked = true;
            try { const u = new Utter(' '); u.volume = 0; synth.speak(u); } catch { /* ignore */ }
        },
        get unlocked() { return unlocked || (typeof navigator !== 'undefined' && !!navigator.userActivation?.hasBeenActive); },
        /** true = handled (spoken, muted, or a repeat); false = nothing was said, play the beep */
        announce(kind, person, opts) {
            if (cfg.muted) return true;
            if (!cfg.on || (!supported() && !neuralOn())) return false;
            const key = (person ? person.t + ':' + person.id : '') + '|' + kind + (opts && opts.schedule ? '|' + opts.schedule + (opts.exit ? '|x' : '') : '');
            const t = now();
            for (const [k, at] of recent) if (t - at > REPEAT_MS) recent.delete(k);
            if (recent.has(key)) return true;
            const p = plan(kind, person, opts, false);
            if (!p) return false;
            recent.set(key, t);
            if (p.neural) speakNeural(p, kind, person, opts); else say(p.text, p.lang, p.voice, kind);
            return true;
        },
        /** settings button: always speaks (voice off / muted / repeat do not matter), returns what was used */
        test(person) {
            const p = supported() || neuralOn() ? plan('ok', person, undefined, false) : null;
            if (!p) return { ok: false };
            if (p.neural) speakNeural(p, 'ok', person); else say(p.text, p.lang, p.voice, 'ok');
            return { ok: true, text: p.text, lang: p.lang, voice: p.neural ? neural.provider : p.voice ? p.voice.name : '', neural: p.neural };
        },
        describe() {
            const bn = pick('bn'), en = pick('en');
            return { supported: supported(), count: voices().length, bn: bn ? bn.name : '', en: en ? en.name : '', neural: neuralOn() ? neural.provider : '', neuralStatus: neural ? neural.status : 'off' };
        }
    };
}
