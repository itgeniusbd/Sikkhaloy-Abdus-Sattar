/* Incoming-call ring plus the saved notice voice. Text is spoken only when no audio file was sent. */
(function () {
    'use strict';

    var ringAudio = null;
    var sharedCtx = null;
    var ringTimer = null;
    var noticeAudio = null;

    function ensureCtx() {
        var Ctor = window.AudioContext || window.webkitAudioContext;
        if (!Ctor) return null;
        if (!sharedCtx || sharedCtx.state === 'closed') sharedCtx = new Ctor();
        if (sharedCtx.state === 'suspended') sharedCtx.resume();
        return sharedCtx;
    }

    document.addEventListener('pointerdown', function () { ensureCtx(); }, { passive: true });

    function banglaVoice() {
        var list = window.speechSynthesis ? speechSynthesis.getVoices() : [];
        for (var i = 0; i < list.length; i++) {
            if (/^bn/i.test(list[i].lang || '')) return list[i];
        }
        return null;
    }

    function stopRing() {
        if (ringTimer) { clearInterval(ringTimer); ringTimer = null; }
        if (ringAudio) {
            ringAudio.pause();
            ringAudio.src = '';
            ringAudio = null;
        }
    }

    function beep(ctx) {
        var now = ctx.currentTime;
        [440, 480].forEach(function (freq) {
            var osc = ctx.createOscillator();
            var gain = ctx.createGain();
            osc.type = 'sine';
            osc.frequency.value = freq;
            gain.gain.setValueAtTime(0.0001, now);
            gain.gain.exponentialRampToValueAtTime(0.08, now + 0.02);
            gain.gain.exponentialRampToValueAtTime(0.0001, now + 0.9);
            osc.connect(gain);
            gain.connect(ctx.destination);
            osc.start(now);
            osc.stop(now + 1);
        });
    }

    if (window.speechSynthesis) speechSynthesis.getVoices();

    window.sikkhaloyVoice = {
        speak: function (text, lang) {
            return new Promise(function (resolve) {
                var script = (text || '').trim();
                if (!window.speechSynthesis || !script) { resolve(false); return; }
                try {
                    var utterance = new SpeechSynthesisUtterance(script);
                    utterance.lang = lang || 'bn-BD';
                    var voice = banglaVoice();
                    if (voice) utterance.voice = voice;
                    utterance.rate = 0.92;
                    utterance.onend = function () { resolve(true); };
                    utterance.onerror = function () { resolve(false); };
                    speechSynthesis.cancel();
                    speechSynthesis.speak(utterance);
                } catch (e) {
                    resolve(false);
                }
            });
        },
        stop: function () {
            stopRing();
            if (noticeAudio) { noticeAudio.pause(); noticeAudio = null; }
            if (window.speechSynthesis) speechSynthesis.cancel();
        },
        ringTone: function () {
            stopRing();
            var ctx = ensureCtx();
            if (!ctx) return Promise.resolve(false);
            try {
                var start = function () {
                    var live = ensureCtx();
                    if (live && live.state !== 'closed') beep(live);
                };
                start();
                ringTimer = setInterval(start, 2200);
                return Promise.resolve(true);
            } catch (e) {
                return Promise.resolve(false);
            }
        },
        ringFile: function (url) {
            stopRing();
            return new Promise(function (resolve) {
                var audio = new Audio(url);
                audio.loop = true;
                ringAudio = audio;
                var play = audio.play();
                if (!play || !play.then) { resolve(true); return; }
                play.then(function () { resolve(true); }).catch(function () { resolve(false); });
            });
        },
        playFile: function (url) {
            stopRing();
            if (noticeAudio) { noticeAudio.pause(); noticeAudio = null; }
            return new Promise(function (resolve) {
                var audio = new Audio(url);
                noticeAudio = audio;
                audio.onended = function () { resolve(true); };
                audio.onerror = function () { resolve(false); };
                var play = audio.play();
                if (!play || !play.then) return;
                play.catch(function () { resolve(false); });
            });
        },
        readField: function (id) {
            var el = document.getElementById(id);
            return (el && typeof el.value === 'string') ? el.value : '';
        },
        previewBytes: function (base64, mime) {
            return new Promise(function (resolve) {
                try {
                    var bin = atob(base64);
                    var bytes = new Uint8Array(bin.length);
                    for (var i = 0; i < bin.length; i++) bytes[i] = bin.charCodeAt(i);
                    var audio = new Audio(URL.createObjectURL(new Blob([bytes], { type: mime || 'audio/mpeg' })));
                    noticeAudio = audio;
                    audio.onended = function () { resolve(true); };
                    audio.onerror = function () { resolve(false); };
                    audio.play().catch(function () { resolve(false); });
                } catch (e) {
                    resolve(false);
                }
            });
        }
    };
})();
