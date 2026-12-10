// Back-button support for student-portal sheets (child picker, homework-rank details).
// Opening a sheet pushes one history entry; the browser / phone Back button then pops it and closes the sheet
// instead of leaving the page. Closing the sheet from the UI calls back() so the pushed entry is removed again.
const handlers = new Map();
let listening = false;

function onPop() {
    for (const [key, ref] of Array.from(handlers.entries())) {
        handlers.delete(key);
        try { ref.invokeMethodAsync('OnOverlayBack'); } catch { /* circuit gone */ }
    }
}

export function push(key, ref) {
    if (!listening) {
        window.addEventListener('popstate', onPop);
        listening = true;
    }
    handlers.set(key, ref);
    try { history.pushState({ skOverlay: key }, ''); } catch { /* ignore */ }
}

export function release(key) {
    if (!handlers.has(key)) return;
    handlers.delete(key);
    if (history.state && history.state.skOverlay === key) {
        try { history.back(); } catch { /* ignore */ }
    }
}
