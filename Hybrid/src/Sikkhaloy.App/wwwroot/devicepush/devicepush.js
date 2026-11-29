// Device push page helpers (no framework): popups (focus kept inside, Escape and backdrop close through .NET), horizontal photo-card strips
// (arrows, mouse drag, keyboard, wheel; touch scrolls natively; the punch strip runs as a slow marquee while its cards overflow) and copy. Everything is optional: the page works with plain scrolling if this fails.
'use strict';

let dialog = null;

function lockPage(on) {
    document.documentElement.classList.toggle('fc-noscroll', !!on);
    document.body.classList.toggle('fc-noscroll', !!on);
}

function focusables(root) {
    return [...root.querySelectorAll('button, input, select, textarea, a[href], [tabindex]:not([tabindex="-1"])')]
        .filter(el => !el.disabled && el.offsetParent !== null);
}

/** Opens a popup: page scroll locked, focus moved inside and kept there (Tab / Shift+Tab), Escape asks .NET to close it. */
export function openModal(modal, dotnet) {
    closeModal();
    if (!modal) return;
    const previous = document.activeElement;
    const onKey = event => {
        if (event.key === 'Escape') {
            event.preventDefault();
            event.stopPropagation();
            dotnet.invokeMethodAsync('OnModalEscape');
            return;
        }
        if (event.key !== 'Tab') return;
        const items = focusables(modal);
        if (items.length === 0) { event.preventDefault(); modal.focus(); return; }
        const first = items[0], last = items[items.length - 1];
        if (event.shiftKey && (document.activeElement === first || !modal.contains(document.activeElement))) { event.preventDefault(); last.focus(); }
        else if (!event.shiftKey && (document.activeElement === last || !modal.contains(document.activeElement))) { event.preventDefault(); first.focus(); }
    };
    document.addEventListener('keydown', onKey, true);
    lockPage(true);
    dialog = { modal, previous, onKey };
    const target = modal.querySelector('[data-dp-first]') || focusables(modal)[0] || modal;
    requestAnimationFrame(() => { try { target.focus({ preventScroll: true }); } catch { /* element gone */ } });
}

export function closeModal() {
    if (!dialog) return;
    document.removeEventListener('keydown', dialog.onKey, true);
    lockPage(false);
    const previous = dialog.previous;
    dialog = null;
    if (previous && previous.isConnected && typeof previous.focus === 'function') {
        try { previous.focus({ preventScroll: true }); } catch { /* ignore */ }
    }
}

// ------------------------------------------------------------------ strips

const bound = new WeakSet();

function updateEdges(strip, wrap) {
    const max = strip.scrollWidth - strip.clientWidth;
    const looping = wrap.hasAttribute('data-marquee');       // a looping strip has no ends
    const at = Math.abs(strip.scrollLeft);
    wrap.toggleAttribute('data-at-start', !looping && at <= 2);
    wrap.toggleAttribute('data-at-end', !looping && at >= max - 2);
    wrap.toggleAttribute('data-no-overflow', max <= 2);
}

function step(strip) {
    const card = strip.querySelector('.dp-card, .dp-dc');
    const width = card ? card.getBoundingClientRect().width + 12 : 160;
    return Math.max(width, Math.floor(strip.clientWidth * 0.8 / width) * width);
}

function bindStrip(strip) {
    if (bound.has(strip)) return;
    bound.add(strip);
    const wrap = strip.closest('[data-dp-slider]') || strip.parentElement;
    let frame = 0;
    const update = () => { cancelAnimationFrame(frame); frame = requestAnimationFrame(() => updateEdges(strip, wrap)); };
    strip.addEventListener('scroll', update, { passive: true });
    if (typeof ResizeObserver === 'function') new ResizeObserver(update).observe(strip);
    window.addEventListener('resize', update);

    wrap.querySelectorAll('[data-dir]').forEach(button => {
        button.addEventListener('click', () => {
            const dir = Number(button.getAttribute('data-dir')) || 1;
            holdMarquee(strip, 800);
            stepBack(strip, dir);
            strip.scrollBy({ left: dir * step(strip), behavior: 'smooth' });
        });
    });

    strip.addEventListener('keydown', event => {
        if (event.target !== strip) return;
        if (event.key === 'ArrowRight' || event.key === 'ArrowLeft') {
            event.preventDefault();
            const rtl = getComputedStyle(strip).direction === 'rtl';
            const dir = (event.key === 'ArrowRight' ? 1 : -1) * (rtl ? -1 : 1);
            holdMarquee(strip, 2500);
            stepBack(strip, dir);
            strip.scrollBy({ left: dir * step(strip), behavior: 'smooth' });
        } else if (event.key === 'Home') { event.preventDefault(); strip.scrollTo({ left: 0, behavior: 'smooth' }); }
        else if (event.key === 'End') { event.preventDefault(); strip.scrollTo({ left: strip.scrollWidth, behavior: 'smooth' }); }
    });

    // vertical wheel scrolls the strip sideways while it can move; at its ends the page gets the wheel again
    strip.addEventListener('wheel', event => {
        if (Math.abs(event.deltaY) <= Math.abs(event.deltaX) || strip.scrollWidth <= strip.clientWidth + 2) return;
        const atStart = strip.scrollLeft <= 0 && event.deltaY < 0;
        const atEnd = strip.scrollLeft >= strip.scrollWidth - strip.clientWidth - 1 && event.deltaY > 0;
        if (atStart || atEnd) return;
        event.preventDefault();
        holdMarquee(strip, 2500);
        strip.scrollLeft += event.deltaY;
    }, { passive: false });

    // mouse drag (touch and pen scroll natively); a drag never counts as a click on a card button
    let drag = null;
    strip.addEventListener('pointerdown', event => {
        if (event.pointerType !== 'mouse' || event.button !== 0) return;
        if (event.target.closest('button, a, input, select, textarea')) return;
        drag = { x: event.clientX, left: strip.scrollLeft, moved: false };
    });
    window.addEventListener('pointermove', event => {
        if (!drag) return;
        const dx = event.clientX - drag.x;
        if (!drag.moved && Math.abs(dx) < 5) return;
        drag.moved = true;
        strip.classList.add('is-dragging');
        strip.scrollLeft = drag.left - dx;
    });
    const end = () => {
        if (!drag) return;
        const moved = drag.moved;
        drag = null;
        strip.classList.remove('is-dragging');
        if (moved) strip.addEventListener('click', event => event.stopPropagation(), { capture: true, once: true });
    };
    window.addEventListener('pointerup', end);
    window.addEventListener('pointercancel', end);
    update();
}

/** Binds every strip on the page once and refreshes the arrow state of all (called after each render). */
export function initStrips() {
    for (const [key, state] of marquees) if (!state.strip.isConnected) marquees.delete(key);   // a tab switch removes the strip: forget it
    document.querySelectorAll('[data-dp-strip]').forEach(strip => {
        bindStrip(strip);
        if (strip.hasAttribute('data-dp-marquee')) syncMarquee(strip);
        const wrap = strip.closest('[data-dp-slider]') || strip.parentElement;
        updateEdges(strip, wrap);
    });
    syncPauseButtons();
    bindGlobals();
}

/** Page left: stop the animation frame loop and the document listeners (the strips themselves go away with the page). */
export function disposeStrips() {
    if (loopId) cancelAnimationFrame(loopId);
    loopId = 0;
    marquees.clear();
    document.removeEventListener('click', onDocClick, true);
    document.removeEventListener('visibilitychange', onVisibility);
    globalsBound = false;
}

// ------------------------------------------------------------------ marquee
// The punch strip moves slowly right-to-left (left-to-right in an RTL page) while its cards are wider than the strip. A copy of the cards sits behind
// the real ones (built from the same markup, outside what Blazor renders), so wrapping from one copy to the other is invisible. Everything stops
// for the mouse over the strip, a touch, a drag, keyboard focus, an open confirmation or popup, a hidden tab, the pause button and
// prefers-reduced-motion (then the strip is only an ordinary scrollable row).

const SPEED = 40;                                  // px per second
const marquees = new Map();                        // strip -> state
const reduceMotion = window.matchMedia ? window.matchMedia('(prefers-reduced-motion: reduce)') : null;
let userPaused = false;
let loopId = 0;
let globalsBound = false;

function onDocClick(event) {
    const button = event.target.closest && event.target.closest('[data-dp-pp]');
    if (!button) return;
    userPaused = !userPaused;
    syncPauseButtons();
}

function onVisibility() { for (const s of marquees.values()) s.last = 0; }

function bindGlobals() {
    if (globalsBound) return;
    globalsBound = true;
    document.addEventListener('click', onDocClick, true);
    document.addEventListener('visibilitychange', onVisibility);
    if (reduceMotion && reduceMotion.addEventListener) reduceMotion.addEventListener('change', () => initStrips());
}

function syncPauseButtons() {
    const any = [...marquees.values()].some(s => s.active && s.strip.isConnected);
    document.querySelectorAll('[data-dp-pp]').forEach(button => {
        button.hidden = !any;
        button.classList.toggle('is-paused', userPaused);
        button.setAttribute('aria-pressed', String(userPaused));
        const label = button.getAttribute(userPaused ? 'data-label-play' : 'data-label-pause') || '';
        button.setAttribute('aria-label', label);
        button.title = label;
    });
}

/** After arrows / wheel / keys the marquee waits (a smooth scroll is running, or the user is looking around). */
function holdMarquee(strip, ms) {
    const s = marquees.get(strip);
    if (s) s.hold = performance.now() + ms;
}

/** Looping strip: close to its first card, go one copy further first (the view is identical), so "previous" always has somewhere to go. */
function stepBack(strip, dir) {
    const s = marquees.get(strip);
    if (!s || !s.active || dir >= 0) return;
    const at = Math.abs(strip.scrollLeft);
    const max = strip.scrollWidth - strip.clientWidth;
    if (at < step(strip) && at + s.period <= max) {
        s.pos = at + s.period;
        s.set = s.pos;
        strip.scrollLeft = s.sign * s.pos;
    }
}

function relLeft(s, el) {
    const t = s.track.getBoundingClientRect();
    const r = el.getBoundingClientRect();
    return s.sign > 0 ? r.left - t.left : t.right - r.right;
}

function recordAnchor(s) {
    const at = Math.abs(s.strip.scrollLeft);
    for (const card of s.track.children) {
        const id = card.getAttribute('data-id');
        if (!id) continue;
        const left = relLeft(s, card);
        if (left + card.getBoundingClientRect().width > at + 1) { s.anchor = { id, left }; return; }
    }
    s.anchor = null;
}

/** Called after every render of the page: refresh the copy, decide whether the strip loops, keep the view steady when the list changed. */
function syncMarquee(strip) {
    const track = strip.querySelector(':scope > .dp-track');
    const clone = strip.querySelector(':scope > .dp-clone');
    if (!track || !clone) return;
    let s = marquees.get(strip);
    if (!s) {
        s = { strip, track, clone, active: false, pos: 0, set: 0, period: 0, sign: 1, key: null, sig: '', anchor: null, hold: 0, hover: false, touch: false, ask: false, last: 0, anchorAt: 0 };
        marquees.set(strip, s);
        bindMarquee(s);
    }
    s.track = track;
    s.clone = clone;
    s.sign = getComputedStyle(strip).direction === 'rtl' ? -1 : 1;
    const key = strip.getAttribute('data-dp-key') || '';
    const keyChanged = s.key !== null && s.key !== key;
    s.key = key;
    const wasActive = s.active;
    const want = !(reduceMotion && reduceMotion.matches) && track.children.length > 0 && track.getBoundingClientRect().width > strip.clientWidth + 2;

    // the list refreshed: put the card that was at the left edge back where it was (new punches arrive in front of it)
    let base = Math.abs(strip.scrollLeft);
    if (wasActive && s.anchor && !keyChanged) {
        const card = [...track.children].find(c => c.getAttribute('data-id') === s.anchor.id);
        if (card) {
            const delta = relLeft(s, card) - s.anchor.left;
            if (Math.abs(delta) > 0.5) base += delta;
        }
    }

    const sig = want ? track.innerHTML : '';
    if (sig !== s.sig) {
        s.sig = sig;
        clone.innerHTML = sig;
        clone.querySelectorAll('button, a, [tabindex]').forEach(el => el.setAttribute('tabindex', '-1'));    // the real cards are the ones the keyboard visits
    }
    s.ask = !!strip.querySelector('.dp-card-ask');
    s.active = want;
    strip.classList.toggle('is-marquee', want);
    const wrap = strip.closest('[data-dp-slider]') || strip.parentElement;
    wrap.toggleAttribute('data-marquee', want);

    if (want) {
        const c = clone.getBoundingClientRect();
        const t = track.getBoundingClientRect();
        s.period = Math.max(1, s.sign > 0 ? c.left - t.left : t.right - c.right);
        let pos = keyChanged || !wasActive ? 0 : base;
        pos = ((pos % s.period) + s.period) % s.period;
        s.pos = pos;
        s.set = pos;
        strip.scrollLeft = s.sign * pos;
        recordAnchor(s);
        startLoop();
    } else {
        s.anchor = null;
        if (wasActive || keyChanged) { strip.scrollLeft = 0; s.pos = 0; s.set = 0; }
    }
}

function bindMarquee(s) {
    const { strip } = s;
    const wrap = strip.closest('[data-dp-slider]') || strip.parentElement;
    wrap.addEventListener('pointerenter', event => { if (event.pointerType === 'mouse') s.hover = true; });
    wrap.addEventListener('pointerleave', event => { if (event.pointerType === 'mouse') { s.hover = false; s.last = 0; } });
    strip.addEventListener('touchstart', () => { s.touch = true; }, { passive: true });
    const touchEnd = () => { s.touch = false; s.hold = performance.now() + 3000; };
    strip.addEventListener('touchend', touchEnd, { passive: true });
    strip.addEventListener('touchcancel', touchEnd, { passive: true });
    // the copy's buttons answer for the real cards (only the real ones are known to Blazor)
    strip.addEventListener('click', event => {
        const copy = event.target.closest && event.target.closest('.dp-clone');
        if (!copy) return;
        const button = event.target.closest('button');
        const card = button && button.closest('.dp-card');
        if (!card) return;
        const index = [...s.clone.children].indexOf(card);
        const which = [...card.querySelectorAll('button')].indexOf(button);
        const real = s.track.children[index] && s.track.children[index].querySelectorAll('button')[which];
        if (real && !real.disabled) { event.preventDefault(); event.stopPropagation(); real.click(); }
    }, true);
}

function isPaused(s, now) {
    if (userPaused || s.hover || s.touch || s.ask || now < s.hold) return true;
    if (s.strip.classList.contains('is-dragging') || document.documentElement.classList.contains('fc-noscroll') || document.querySelector('.dp-modal')) return true;
    const focused = document.activeElement;
    return !!(focused && s.strip.parentElement.contains(focused) && focused !== document.body && focused.matches && focused.matches(':focus-visible'));
}

function startLoop() {
    if (loopId) return;
    const tick = now => {
        loopId = requestAnimationFrame(tick);
        let running = false;
        for (const s of marquees.values()) {
            if (!s.active || !s.strip.isConnected) continue;
            running = true;
            if (document.hidden || isPaused(s, now)) { s.last = 0; continue; }
            const dt = s.last ? Math.min((now - s.last) / 1000, 0.05) : 0;
            s.last = now;
            const strip = s.strip;
            const cur = Math.abs(strip.scrollLeft);
            if (Math.abs(cur - s.set) > 1.5) s.pos = cur;          // moved by hand (drag, wheel, arrows, touch): continue from there
            s.pos += SPEED * dt;
            while (s.pos >= s.period) s.pos -= s.period;           // the copy looks exactly like the start
            s.set = s.pos;
            strip.scrollLeft = s.sign * s.pos;
            if (now - s.anchorAt > 250) { s.anchorAt = now; recordAnchor(s); }
        }
        if (!running) { cancelAnimationFrame(loopId); loopId = 0; }
    };
    loopId = requestAnimationFrame(tick);
}
export async function copyText(text) {
    if (!text) return false;
    try { await navigator.clipboard.writeText(text); return true; } catch { /* insecure page or denied: fall back */ }
    try {
        const box = document.createElement('textarea');
        box.value = text;
        box.setAttribute('readonly', '');
        box.style.cssText = 'position:fixed;left:-9999px;top:0;opacity:0';
        document.body.appendChild(box);
        box.select();
        const ok = document.execCommand('copy');
        box.remove();
        return ok;
    } catch { return false; }
}