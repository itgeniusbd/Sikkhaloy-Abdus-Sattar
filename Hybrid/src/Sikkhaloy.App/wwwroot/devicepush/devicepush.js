// Device push page helpers (no framework): popups (focus kept inside, Escape and backdrop close through .NET), horizontal photo-card strips
// (arrows, mouse drag, keyboard, wheel; touch scrolls natively) and copy. Everything is optional: the page works with plain scrolling if this fails.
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
    wrap.toggleAttribute('data-at-start', strip.scrollLeft <= 2);
    wrap.toggleAttribute('data-at-end', strip.scrollLeft >= max - 2);
    wrap.toggleAttribute('data-no-overflow', max <= 2);
}

function step(strip) {
    const card = strip.firstElementChild;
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
            strip.scrollBy({ left: dir * step(strip), behavior: 'smooth' });
        });
    });

    strip.addEventListener('keydown', event => {
        if (event.target !== strip) return;
        if (event.key === 'ArrowRight' || event.key === 'ArrowLeft') {
            event.preventDefault();
            const rtl = getComputedStyle(strip).direction === 'rtl';
            const dir = (event.key === 'ArrowRight' ? 1 : -1) * (rtl ? -1 : 1);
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
    document.querySelectorAll('[data-dp-strip]').forEach(strip => {
        bindStrip(strip);
        const wrap = strip.closest('[data-dp-slider]') || strip.parentElement;
        updateEdges(strip, wrap);
    });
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