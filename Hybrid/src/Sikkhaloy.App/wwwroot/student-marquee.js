// Student dashboard quick-link marquee: a slow, seamless horizontal loop driven by requestAnimationFrame
// on scrollLeft of an overflow-x:auto container (native swipe / drag still works).
// Touch, pointer press or mouse hover pauses it; it resumes ~2.5 s after release.
// Under prefers-reduced-motion there is no auto-scroll (manual swipe still works).
const states = new Map();
const SPEED = 26;            // px per second
const RESUME_DELAY = 2500;   // ms after the last interaction

function halfWidth(el) {
    const track = el.querySelector('.sp-mq-track');
    const copy = track && track.querySelector('.sp-mq-set[data-copy="1"]');
    if (!copy) return 0;
    return copy.offsetLeft - track.querySelector('.sp-mq-set').offsetLeft;
}

function wrap(st) {
    const half = st.half;
    if (half <= 0) return;
    let pos = st.pos;
    while (pos >= half) pos -= half;
    while (pos < 0) pos += half;
    if (pos !== st.pos) {
        st.pos = pos;
        st.el.scrollLeft = pos;
    }
}

function frame(st, now) {
    if (st.disposed) return;
    const dt = st.last ? Math.min(now - st.last, 100) : 0;
    st.last = now;
    if (!st.reduced && !st.interacting && now >= st.resumeAt) {
        st.pos += SPEED * dt / 1000;
        st.el.scrollLeft = st.pos;
    }
    wrap(st);
    st.raf = requestAnimationFrame(t => frame(st, t));
}

function pause(st) {
    st.interacting = true;
    st.resumeAt = Infinity;
}

function release(st) {
    st.interacting = false;
    st.resumeAt = performance.now() + RESUME_DELAY;
}

export function start(el) {
    if (!el) return;
    dispose(el);
    const st = {
        el, pos: el.scrollLeft, last: 0, raf: 0, interacting: false, resumeAt: 0, disposed: false,
        half: 0,
        reduced: window.matchMedia && window.matchMedia('(prefers-reduced-motion: reduce)').matches,
        listeners: []
    };
    st.half = halfWidth(el);
    const on = (target, type, fn, opts) => {
        target.addEventListener(type, fn, opts);
        st.listeners.push(() => target.removeEventListener(type, fn, opts));
    };
    const down = () => pause(st);
    const up = () => release(st);
    on(el, 'pointerdown', down, { passive: true });
    on(el, 'touchstart', down, { passive: true });
    on(window, 'pointerup', up, { passive: true });
    on(window, 'pointercancel', up, { passive: true });
    on(window, 'touchend', up, { passive: true });
    on(window, 'touchcancel', up, { passive: true });
    on(el, 'mouseenter', down, { passive: true });
    on(el, 'mouseleave', up, { passive: true });
    on(el, 'focusin', down, { passive: true });
    on(el, 'focusout', up, { passive: true });
    on(el, 'wheel', () => { pause(st); clearTimeout(st.wheelT); st.wheelT = setTimeout(() => release(st), 200); }, { passive: true });
    // Track the user's own scroll (swipe / drag) so auto-scroll continues from where they left it.
    on(el, 'scroll', () => {
        const half = st.half;
        let raw = el.scrollLeft;
        if (half > 0) {
            while (raw >= half) raw -= half;
            while (raw < 0) raw += half;
        }
        st.pos = raw;
    }, { passive: true });
    on(window, 'resize', () => { st.half = halfWidth(el); }, { passive: true });
    states.set(el, st);
    st.raf = requestAnimationFrame(t => frame(st, t));
}

export function dispose(el) {
    const st = states.get(el);
    if (!st) return;
    st.disposed = true;
    cancelAnimationFrame(st.raf);
    clearTimeout(st.wheelT);
    for (const off of st.listeners) off();
    states.delete(el);
}

export function disposeAll() {
    for (const el of Array.from(states.keys())) dispose(el);
}
