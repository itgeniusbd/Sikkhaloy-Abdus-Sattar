// Face settings page: the small (i) icon opens a popover with the explanation.
// Plain DOM, no Blazor round trip: a tap / click on .fs-info-btn toggles .fs-info.is-open; a click anywhere else, Esc, or opening another one closes it.
// The popover is position:fixed and clamped to the screen, so it never runs off the right edge on a phone (and needs no inner scrollbar).
let on = false;
const MARGIN = 12;

function shut(el) {
    el.classList.remove('is-open');
    if (!document.querySelector('.fs-info.is-open')) drop();
    el.querySelector('.fs-info-btn')?.setAttribute('aria-expanded', 'false');
}
function closeAll(except) {
    document.querySelectorAll('.fs-info.is-open').forEach(el => { if (el !== except) shut(el); });
}
function place(el) {
    const btn = el.querySelector('.fs-info-btn');
    const pop = el.querySelector('.fs-pop');
    if (!btn || !pop) return;
    const vw = document.documentElement.clientWidth, vh = window.innerHeight;
    const width = Math.min(320, vw - MARGIN * 2);
    pop.style.width = width + 'px';
    const r = btn.getBoundingClientRect();
    const left = Math.max(MARGIN, Math.min(r.left + r.width / 2 - width / 2, vw - width - MARGIN));
    pop.style.left = left + 'px';
    pop.style.top = '0px';
    const h = pop.offsetHeight;
    const below = r.bottom + 8;
    const top = below + h + MARGIN <= vh || r.top - 8 - h < MARGIN ? below : r.top - 8 - h;
    const wantTop = Math.max(MARGIN, Math.min(top, vh - h - MARGIN));
    pop.style.top = wantTop + 'px';
    // if an ancestor makes itself the containing block of fixed children (transform, filter, backdrop-filter, contain), the box lands offset: measure and correct it
    const p = pop.getBoundingClientRect();
    if (Math.abs(p.left - left) > 0.5) pop.style.left = (left - (p.left - left)) + 'px';
    if (Math.abs(p.top - wantTop) > 0.5) pop.style.top = (wantTop - (p.top - wantTop)) + 'px';
}
// a stacking ancestor with its own z-index (sticky bar, layout wrappers) would keep the popover under the floating buttons: lift it while the popover is open
function lift(el) {
    for (let a = el.parentElement; a && a !== document.body && a !== document.documentElement; a = a.parentElement) {
        const cs = getComputedStyle(a);
        const positioned = cs.position !== 'static';
        const ctx = (positioned && cs.zIndex !== 'auto') || cs.position === 'sticky' || cs.position === 'fixed'
            || cs.transform !== 'none' || cs.filter !== 'none' || (cs.backdropFilter && cs.backdropFilter !== 'none')
            || cs.isolation === 'isolate' || parseFloat(cs.opacity) < 1 || /paint|layout|strict|content/.test(cs.contain || '');
        if (!ctx) continue;
        a.classList.add('fs-raise');
        if (!positioned) a.classList.add('fs-raise-pos');
        a.dataset.fsRaise = '1';
    }
}
function drop() {
    document.querySelectorAll('[data-fs-raise]').forEach(a => { a.classList.remove('fs-raise', 'fs-raise-pos'); delete a.dataset.fsRaise; });
}
function reposition() {
    document.querySelectorAll('.fs-info.is-open').forEach(place);
}
function onClick(e) {
    const btn = e.target.closest ? e.target.closest('.fs-info-btn') : null;
    if (btn) {
        const el = btn.closest('.fs-info');
        const open = !el.classList.contains('is-open');
        closeAll(el);
        if (open) {
            drop();
            el.classList.add('is-open');
            btn.setAttribute('aria-expanded', 'true');
            lift(el);
            place(el);
        } else shut(el);
        e.preventDefault();
        return;
    }
    if (e.target.closest && e.target.closest('.fs-pop')) return;       // reading / selecting the text keeps it open
    closeAll(null);
}
function onKey(e) {
    if (e.key !== 'Escape') return;
    const open = document.querySelector('.fs-info.is-open');
    if (!open) return;
    shut(open);
    open.querySelector('.fs-info-btn')?.focus();
}

export function attach() {
    if (on) return;
    on = true;
    document.addEventListener('click', onClick);
    document.addEventListener('keydown', onKey);
    window.addEventListener('resize', reposition);
    window.addEventListener('scroll', reposition, { capture: true, passive: true });
}
export function detach() {
    if (!on) return;
    on = false;
    document.removeEventListener('click', onClick);
    document.removeEventListener('keydown', onKey);
    window.removeEventListener('resize', reposition);
    window.removeEventListener('scroll', reposition, { capture: true });
    closeAll(null);
}
