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
    // qr-scan.js mounts into #scanner itself (it adds the class qrs to it), so the root is #scanner; the nested lookup is only a fallback
    const root = scanner.querySelector('.qrs-cam') ? scanner : scanner.querySelector('.qrs');
    if (!root || !root.querySelector('.qrs-cam')) return;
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
    if (rh && rh.parentElement !== side) { move(rh, side); side.prepend(rh); }
    // bottom strip: the face kiosk's label block and arrows around the belt
    const belt = root.querySelector('.qrs-belt');
    if (belt && !belt.querySelector('#stripLabel')) {
        belt.insertAdjacentHTML('afterbegin', STRIP_LABEL + ARROW_PREV);
        belt.insertAdjacentHTML('beforeend', ARROW_NEXT);
        belt.querySelector('#recPrev').addEventListener('click', () => nudge(belt, -1));
        belt.querySelector('#recNext').addEventListener('click', () => nudge(belt, 1));
    }
    summary();
}

// ---- bottom strip label + arrows (landscape only; removed again in portrait so the shared scanner markup is untouched)
const STRIP_LABEL = '<div id="stripLabel" aria-hidden="true"><svg viewBox="0 0 24 24"><circle cx="9" cy="8" r="3.2"/><path d="M3 20c.6-3.6 3-5.4 6-5.4s5.4 1.8 6 5.4"/><circle cx="17.2" cy="9" r="2.4"/><path d="M17.5 14.4c2.2.2 3.6 1.7 4 4.6"/></svg><span>' + (lang === 'en' ? 'Recent attendance' : 'সাম্প্রতিক হাজিরা') + '</span></div>';
const ARROW_PREV = '<button id="recPrev" class="arrow" type="button" aria-label="Previous"><svg viewBox="0 0 24 24"><path d="M15 5l-7 7 7 7"/></svg></button>';
const ARROW_NEXT = '<button id="recNext" class="arrow" type="button" aria-label="Next"><svg viewBox="0 0 24 24"><path d="M9 5l7 7-7 7"/></svg></button>';
const savedRestore = restore;
restore = function () {
    savedRestore();
    for (const n of document.querySelectorAll('.qrs-belt > #stripLabel, .qrs-belt > #recPrev, .qrs-belt > #recNext')) n.remove();
};
// arrows: jump the moving belt forward / back by about two cards (negative delay shifts a CSS animation)
function nudge(belt, dir) {
    const track = belt.querySelector('.qrs-track');
    if (!track || !belt.classList.contains('is-moving')) return;
    const card = track.querySelector('.qrs-rc');
    const step = card ? card.getBoundingClientRect().width * 2 : 200;
    const half = track.scrollWidth / 2 || 1;
    const dur = parseFloat(getComputedStyle(track).animationDuration) || 30;
    const cur = parseFloat(track.style.animationDelay) || 0;
    let next = cur - dir * (step / half) * dur;
    next = ((next % dur) + dur) % dur - dur;          // keep it negative so the loop stays seamless
    track.style.animationDelay = next.toFixed(3) + 's';
}

// ---- right card: status summary of today's scans (the QR kiosk has no schedule select or filters)
const SUM = [
    ['is-ok', 'fp', 'উপস্থিত', 'Present'],
    ['is-bad', 'fa', 'অনুপস্থিত', 'Absent'],
    ['is-warn', 'fl2', 'দেরি', 'Late'],
    ['is-exit', 'fla', 'বের হয়েছে', 'Exit']
];
function summary() {
    const box = document.getElementById('qrkSummary');
    if (!box) return;
    const cards = [...scanner.querySelectorAll('.qrs-track .qrs-rc:not([aria-hidden])')];
    const bn = n => digits(String(n));
    if (!box.children.length) {
        box.innerHTML = '<div class="qrk-sum-row">' + SUM.map(([cls, fc, b, e]) =>
            '<span class="fchip ' + fc + ' ' + cls + '"><i></i><span class="fl">' + (lang === 'en' ? e : b) + '</span><b class="fn">০</b></span>').join('') + '</div>';
    }
    SUM.forEach(([cls], i) => { box.children[0].children[i].querySelector('.fn').textContent = bn(cards.filter(c => c.classList.contains(cls)).length); });
}

// ---- header: battery (Battery Status API, hidden where the browser has none) and the live dot
async function battery() {
    const node = document.getElementById('chipBat');
    try {
        if (!node || typeof navigator.getBattery !== 'function') return;
        const api = await navigator.getBattery();
        const upd = () => {
            const pct = Math.round(api.level * 100), charging = !!api.charging;
            node.hidden = false;
            node.classList.toggle("chg", charging);
            node.classList.toggle('warn', !charging && pct <= 30 && pct > 15);
            node.classList.toggle('bad', !charging && pct <= 15);
            node.querySelector('.t').textContent = digits(String(pct)) + '%';
            node.querySelector('.lvl')?.setAttribute('width', (api.level > 0 ? Math.max(1.2, 13.4 * api.level) : 0).toFixed(2));
        };
        api.addEventListener('levelchange', upd); api.addEventListener('chargingchange', upd);
        upd();
    } catch { /* no battery chip */ }
}
battery();
function live() {
    const root = scanner.classList.contains('qrs') ? scanner : scanner.querySelector('.qrs');
    const chip = document.getElementById('chipLive');
    if (chip) chip.classList.toggle('is-off', !(root && root.classList.contains('is-running')) || !navigator.onLine);
}
live();
setInterval(live, 2000);
new MutationObserver(summary).observe(scanner, { childList: true, subtree: true });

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
