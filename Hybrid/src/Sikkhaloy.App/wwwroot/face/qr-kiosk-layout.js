// QR gate tablet (/attendance/gate-kiosk-qr): in landscape (same media query as the face kiosk's light layout) the scanner's own
// pieces are moved into the face-kiosk layout: status chips + sound / info buttons into the header, the hint / result into the right
// prompt panel, the "attendance done" heading into the right card. In portrait everything goes back to where qr-scan.js put it.
const MQ = '(orientation: landscape) and (min-aspect-ratio: 5/4) and (min-width: 560px)';
const mq = window.matchMedia(MQ);
const scanner = document.getElementById('scanner');
const top = document.getElementById('top');
const chips = document.getElementById('chips');
const tools = document.getElementById('tools');
const status = document.getElementById('status');
const side = document.getElementById('recentCard');
const lang = document.documentElement.lang === 'en' ? 'en' : 'bn';

// remember where each moved node came from, so portrait can be restored exactly
const home = new Map();
function move(node, to) {
    if (!node || node.parentElement === to) return;
    if (!home.has(node)) home.set(node, { parent: node.parentElement, next: node.nextSibling });
    to.append(node);
}
function restore() {
    for (const [node, at] of home) {
        if (at.next && at.next.parentElement === at.parent) at.parent.insertBefore(node, at.next);
        else at.parent.append(node);
    }
}

function arrange() {
    const root = scanner.querySelector('.qrs');
    if (!root) return;
    if (!mq.matches) { restore(); document.body.classList.remove('qrk-land'); return; }
    document.body.classList.add('qrk-land');
    const q = s => root.querySelector(s);
    // header: status chips (location, network, sync queue)
    for (const k of ['gps', 'net', 'queue']) { const c = q('.qrs-top [data-k="' + k + '"]') || chips.querySelector('[data-k="' + k + '"]'); if (c) { c.classList.add('chip'); move(c, chips); } }
    // header buttons: sound + info on top, the face-mode link as the wide pill below
    const voice = q('.qrs-top [data-a="voice"]') || tools.querySelector('[data-a="voice"]');
    const info = q('.qrs-top [data-a="info"]') || tools.querySelector('[data-a="info"]');
    if (voice) move(voice, tools);
    if (info) move(info, tools);
    // right: prompt / messages / result
    for (const s of ['.qrs-hint', '.qrs-cam > .qrs-msg', '.qrs-res']) { const n = root.querySelector(s) || status.querySelector(s); if (n) move(n, status); }
    // right card: the recent heading with its count
    const rh = root.querySelector('.qrs-rh') || side.querySelector('.qrs-rh');
    if (rh) move(rh, side);
}

// ---- header text: institution name + logo kept by the face kiosk, clock and date
function brand() {
    let cfg = null, logo = null;
    try { cfg = JSON.parse(localStorage.getItem('face.kiosk.config') || 'null'); } catch { /* ignore */ }
    try { logo = (JSON.parse(localStorage.getItem('face.kiosk.logo') || 'null') || {}).url || ''; } catch { /* ignore */ }
    const school = document.getElementById('school');
    if (cfg && cfg.schoolName) school.textContent = cfg.schoolName;
    else school.textContent = lang === 'en' ? 'QR gate attendance' : 'QR গেট হাজিরা';
    const img = document.getElementById('logo');
    if (logo) { img.src = logo; img.hidden = false; }
    fitSchool();
}
const BN = '০১২৩৪৫৬৭৮৯';
const digits = s => lang === 'en' ? s : String(s).replace(/[0-9]/g, d => BN[+d]);
function tick() {
    const now = new Date();
    let h = now.getHours(); const ap = h >= 12 ? 'PM' : 'AM'; h = h % 12 || 12;
    document.getElementById('clockHm').textContent = digits(h + ':' + String(now.getMinutes()).padStart(2, '0'));
    document.getElementById('clockSec').textContent = digits(':' + String(now.getSeconds()).padStart(2, '0'));
    const apEl = document.getElementById('clockAp');
    apEl.textContent = lang === 'en' ? ap : (ap === 'PM' ? 'PM' : 'AM');
    const loc = lang === 'en' ? 'en-GB' : 'bn-BD';
    try { document.getElementById('date').textContent = now.toLocaleDateString(loc, { weekday: 'long', day: 'numeric', month: 'long', year: 'numeric' }).replace(/^([^,]+),\s+/, '$1\n'); }
    catch { document.getElementById('date').textContent = now.toDateString(); }
}
function fitSchool() {
    const n = document.getElementById('school');
    n.style.fontSize = '';
    if (!mq.matches || !n.clientWidth) return;
    const base = parseFloat(getComputedStyle(n).fontSize) || 16;
    let px = base;
    while (n.scrollWidth > n.clientWidth && px > base * 0.62) { px -= 1; n.style.fontSize = px + 'px'; }
}

brand();
tick();
setInterval(tick, 1000);
new MutationObserver(arrange).observe(scanner, { childList: true, subtree: false });
arrange();
mq.addEventListener('change', () => { arrange(); fitSchool(); });
window.addEventListener('resize', fitSchool);
