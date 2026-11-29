// QR ID cards page: draws the cards (three designs) from the data the page hands in; the QR is a vector SVG of the signed card text.
//   classic   - white card, black border, logo + name + slogan, ID pill, QR right, grey address strip   (85.6 x 54 mm)
//   portrait  - theme-colour curved header, round photo, rows, QR with vertical "Student ID" + ID       (54 x 85.6 mm)
//   green     - logo + name on white, slanted theme band, big ID above the framed QR, signature footer  (85.6 x 54 mm)
import { svg } from './qr.js?v=1';

const BN_DIGITS = '\u09e6\u09e7\u09e8\u09e9\u09ea\u09eb\u09ec\u09ed\u09ee\u09ef';
const L = {
    bn: { id: '\u0986\u0987\u09a1\u09bf', cls: '\u09b6\u09cd\u09b0\u09c7\u09a3\u09bf', father: '\u09aa\u09bf\u09a4\u09be', mobile: '\u09ae\u09cb\u09ac\u09be\u0987\u09b2', fatherFull: '\u09aa\u09bf\u09a4\u09be\u09b0 \u09a8\u09be\u09ae', mobileFull: '\u09ae\u09cb\u09ac\u09be\u0987\u09b2 \u09a8\u09ae\u09cd\u09ac\u09b0', desig: '\u09aa\u09a6\u09ac\u09bf',
          scan: '\u09b9\u09be\u099c\u09bf\u09b0\u09be\u09b0 \u099c\u09a8\u09cd\u09af \u09b8\u09cd\u0995\u09cd\u09af\u09be\u09a8 \u0995\u09b0\u09c1\u09a8', S: '\u09b6\u09bf\u0995\u09cd\u09b7\u09be\u09b0\u09cd\u09a5\u09c0 \u0986\u0987\u09a1\u09bf \u0995\u09be\u09b0\u09cd\u09a1', T: '\u09b6\u09bf\u0995\u09cd\u09b7\u0995 \u0986\u0987\u09a1\u09bf \u0995\u09be\u09b0\u09cd\u09a1', E: '\u0995\u09b0\u09cd\u09ae\u099a\u09be\u09b0\u09c0 \u0986\u0987\u09a1\u09bf \u0995\u09be\u09b0\u09cd\u09a1', sign: '\u09aa\u09cd\u09b0\u09a7\u09be\u09a8\u09c7\u09b0 \u09b8\u09cd\u09ac\u09be\u0995\u09cd\u09b7\u09b0',
          vS: 'Student ID', vT: 'Teacher ID', vE: 'Staff ID' },
    en: { id: 'ID', cls: 'Class', father: 'Father', mobile: 'Mobile', fatherFull: "Father's Name", mobileFull: 'Mobile No.', desig: 'Designation',
          scan: 'Scan for attendance', S: 'Student ID Card', T: 'Teacher ID Card', E: 'Staff ID Card', sign: "Principal's Signature",
          vS: 'Student ID', vT: 'Teacher ID', vE: 'Staff ID' }
};

const esc = s => String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
const digits = (s, lang) => lang === 'bn' ? String(s ?? '').replace(/[0-9]/g, d => BN_DIGITS[+d]) : String(s ?? '').replace(/[\u09e6-\u09ef]/g, d => String(BN_DIGITS.indexOf(d)));
const initials = n => (String(n || '?').trim().split(/\s+/).slice(0, 2).map(w => w[0]).join('') || '?').toUpperCase();

function shade(hex, f) {
    const m = /^#([0-9a-f]{6})$/i.exec(hex || '');
    if (!m) return hex;
    const n = parseInt(m[1], 16);
    const ch = s => Math.max(0, Math.min(255, Math.round(((n >> s) & 255) * f)));
    return '#' + [16, 8, 0].map(s => ch(s).toString(16).padStart(2, '0')).join('');
}

/** S student, T teacher, E other staff (employee category from the server when known). */
const roleOf = p => p.userType === 'S' ? 'S' : (p.staff ? 'E' : 'T');

function rowsOf(p, t, lang, full) {
    const v = x => digits(x, lang);
    if (p.userType === 'S') {
        const cls = p.className + (p.roll ? (lang === 'bn' ? ', \u09b0\u09cb\u09b2 ' : ', Roll ') + v(p.roll) : '');
        const rows = [[t.cls, cls], [full ? t.fatherFull : t.father, p.father], [full ? t.mobileFull : t.mobile, v(p.mobile)]];
        return full ? [rows[1], rows[2], rows[0]] : rows;
    }
    return [[t.desig, p.info], [full ? t.mobileFull : t.mobile, v(p.mobile)]];
}

const photoBox = (p, cls) => p.photo ? `<span class="${cls}"><img src="${esc(p.photo)}" alt=""></span>` : '';
const logoImg = (s, cls) => s.logo ? `<img class="${cls}" src="${esc(s.logo)}" alt="">` : '';

function classic(p, s, o, t) {
    const lang = o.lang, rows = rowsOf(p, t, lang, false).filter(r => r[1]);
    return `<article class="qk qk-classic${o.photo ? ' qk-ph' : ' qk-noph'}${o.photo && !p.photo ? ' qk-nopic' : ''}">
<header class="qk-c-head">${logoImg(s, 'qk-c-logo')}<div><strong>${esc(s.name)}</strong>${o.slogan ? `<small>${esc(o.slogan)}</small>` : ''}</div></header>
<div class="qk-c-body">
  <div class="qk-c-main"><span class="qk-c-pill">${esc(t.id)} : ${esc(digits(p.code, lang))}</span>
    <div class="qk-c-row">${o.photo ? photoBox(p, 'qk-c-photo') : ''}<div class="qk-c-info"><p class="qk-name">${esc(p.name)}</p>${rows.map(r => `<p>${esc(r[0])}: ${esc(r[1])}</p>`).join('')}</div></div></div>
  <div class="qk-c-qr">${p.svg}<small>${esc(t.scan)}</small></div>
</div>
<footer class="qk-c-foot">${esc(digits([s.address, s.phone].filter(Boolean).join(', '), lang))}</footer>
</article>`;
}

function portrait(p, s, o, t) {
    const lang = o.lang, role = roleOf(p), rows = rowsOf(p, t, lang, true).filter(r => r[1]);
    return `<article class="qk qk-portrait${o.photo ? ' qk-ph' : ' qk-noph'}">
<header class="qk-p-head">${s.logo ? `<span class="qk-p-logo"><img src="${esc(s.logo)}" alt=""></span>` : ''}<strong>${esc(s.name)}</strong>${o.slogan ? `<small>${esc(o.slogan)}</small>` : ''}
  <svg class="qk-p-curve" viewBox="0 0 540 60" preserveAspectRatio="none" aria-hidden="true"><path class="c3" d="M0 0H540V22C430 64 110 64 0 22Z"/><path class="c2" d="M0 0H540V14C430 52 110 52 0 14Z"/><path class="c1" d="M0 0H540V8C430 44 110 44 0 8Z"/></svg></header>
${o.photo ? (p.photo ? `<span class="qk-p-photo"><img src="${esc(p.photo)}" alt=""></span>` : `<span class="qk-p-photo is-empty"><b>${esc(initials(p.name))}</b></span>`) : ''}
<p class="qk-name qk-p-name">${esc(p.name)}</p>
<dl class="qk-p-rows">${rows.map(r => `<dt>${esc(r[0])}</dt><dd>${esc(r[1])}</dd>`).join('')}</dl>
<div class="qk-p-qr"><span class="qk-p-v qk-p-vl">${esc(t['v' + role])}</span>${p.svg}<span class="qk-p-v qk-p-vr">${esc(digits(p.code, lang))}</span></div>
<p class="qk-p-scan">${esc(t.scan)}</p>
<footer class="qk-p-foot"><svg viewBox="0 0 540 60" preserveAspectRatio="none" aria-hidden="true"><path d="M0 0H540V8C400 40 160 66 0 44V0Z"/></svg><p>${esc(digits([s.address, s.phone].filter(Boolean).join(', '), lang))}</p></footer>
</article>`;
}

function green(p, s, o, t) {
    const lang = o.lang, role = roleOf(p), rows = rowsOf(p, t, lang, false).filter(r => r[1]);
    return `<article class="qk qk-green${o.photo ? ' qk-ph' : ' qk-noph'}">
<header class="qk-g-head">${logoImg(s, 'qk-g-logo')}<div><strong>${esc(s.name)}</strong>${o.slogan ? `<small>${esc(o.slogan)}</small>` : ''}</div><i class="qk-g-band" aria-hidden="true"></i></header>
<div class="qk-g-body">
  <div class="qk-g-left"><p class="qk-g-id">${esc(t.id)} : ${esc(digits(p.code, lang))}</p><div class="qk-g-qr">${p.svg}</div></div>
  <div class="qk-g-right">
    <div class="qk-g-top"><span class="qk-g-pill">${esc(t[role])}</span>${o.photo ? photoBox(p, 'qk-g-photo') : ''}</div>
    <p class="qk-name">${esc(p.name)}</p>${rows.map(r => `<p>${esc(r[0])}: ${esc(r[1])}</p>`).join('')}
  </div>
</div>
<footer class="qk-g-foot"><p>${esc(digits([s.address, s.phone].filter(Boolean).join(', '), lang))}</p>
  <span class="qk-g-sign">${s.sign ? `<img src="${esc(s.sign)}" alt="">` : '<i></i>'}<small>${esc(o.signLabel || t.sign)}</small></span></footer>
</article>`;
}

const DESIGNS = { classic, portrait, green };

/**
 * data: { design, lang: bn|en, photo: bool, color: #hex, slogan, signLabel,
 *         school: { name, logo, address, phone, sign }, people: [{ userType, staff?, code, name, info, className, roll, father, mobile, photo, token | svg }] }
 */
export function render(el, data) {
    const design = DESIGNS[data.design] ? data.design : 'classic';
    const lang = data.lang === 'en' ? 'en' : 'bn';
    const t = L[lang];
    const o = { lang, photo: data.photo !== false, slogan: (data.slogan || '').trim(), signLabel: (data.signLabel || '').trim() };
    const color = /^#[0-9a-f]{6}$/i.test(data.color || '') ? data.color : (design === 'portrait' ? '#2b3990' : design === 'green' ? '#0e9447' : '#e8542f');
    el.className = 'qk-sheet is-' + design + ' lang-' + lang;
    el.style.setProperty('--qc', color);
    el.style.setProperty('--qc-d', shade(color, .62));
    el.style.setProperty('--qc-l', shade(color, 1.25));
    const want = parseIds(data.ids);
    const people = (data.people || []).filter(p => !want || want(p.code));
    const tools = lang === 'bn' ? ['\u09ac\u09be\u099b\u09be\u0987', '\u09aa\u09cd\u09b0\u09bf\u09a8\u09cd\u099f'] : ['Select', 'Print'];
    el.innerHTML = people.map((p, i) => {
        let q = p.svg;
        if (!q) { try { q = svg(p.token, 0); } catch { q = ''; } }
        return `<div class="qk-wrap" data-i="${i}">${DESIGNS[design]({ ...p, svg: q }, data.school || {}, o, t)}
<div class="qk-tools"><label><input type="checkbox" class="qk-pick"> ${tools[0]}</label><button type="button" class="qk-one"><svg viewBox="0 0 24 24" aria-hidden="true"><path d="M6 9V3h12v6M6 18H4v-7h16v7h-2M8 14h8v7H8z"/></svg>${tools[1]}</button></div></div>`;
    }).join('');
    el.onchange = e => { const w = e.target.closest && e.target.closest('.qk-wrap'); if (w && e.target.classList.contains('qk-pick')) { w.classList.toggle('is-sel', e.target.checked); notify(el); } };
    el.onclick = e => { const b = e.target.closest && e.target.closest('.qk-one'); if (b) printCards(el, [b.closest('.qk-wrap')]); };
    el._qkCb = data.onSelect || el._qkCb;
    refit(el);
    return people.length;
}

/** "101, 105 110-120" -> code matcher (null when empty). Numbers compare by value so 0101 matches 101. */
function parseIds(text) {
    const parts = String(text || '').split(/[\s,;]+/).map(s => s.trim()).filter(Boolean);
    if (!parts.length) return null;
    const norm = s => digits(s, 'en').trim();
    const exact = new Set(), ranges = [];
    for (const x of parts.map(norm)) {
        const m = /^(\d+)-(\d+)$/.exec(x);
        if (m) ranges.push([Math.min(+m[1], +m[2]), Math.max(+m[1], +m[2])]);
        else exact.add(/^\d+$/.test(x) ? String(+x) : x.toLowerCase());
    }
    return code => {
        const c = norm(code);
        if (/^\d+$/.test(c)) { const n = +c; return exact.has(String(n)) || ranges.some(r => n >= r[0] && n <= r[1]); }
        return exact.has(c.toLowerCase());
    };
}

function notify(el) { if (el._qkCb) { try { el._qkCb.invokeMethodAsync('Selected', el.querySelectorAll('.qk-wrap.is-sel').length); } catch { } } }

/** Prints only the given card wrappers (A4 layout), then restores the sheet. */
function printCards(el, wraps) {
    if (!wraps.length) return false;
    wraps.forEach(w => w.classList.add('is-print'));
    el.classList.add('is-printsel');
    const done = () => { el.classList.remove('is-printsel'); el.querySelectorAll('.is-print').forEach(w => w.classList.remove('is-print')); window.removeEventListener('afterprint', done); };
    window.addEventListener('afterprint', done);
    if (typeof window.sikkhaloyPrint === 'function') window.sikkhaloyPrint('', true); else window.print();
    return true;
}

/** "Print selected": the ticked cards only. Returns false when none is ticked. */
export function printSelected(el) { return printCards(el, [...el.querySelectorAll('.qk-wrap.is-sel')]); }

/** Ticks or clears every card on the sheet. */
export function selectAll(el, on) { el.querySelectorAll('.qk-wrap').forEach(w => { w.classList.toggle('is-sel', on); w.querySelector('.qk-pick').checked = on; }); notify(el); }

/** Fits once now, then at most once more per trigger (images/fonts loaded, before print), debounced to one frame and never re-entrant. */
function refit(el) {
    el._qkGen = (el._qkGen || 0) + 1;
    const gen = el._qkGen;
    let queued = false, running = false;
    const run = () => {
        if (running || gen !== el._qkGen || !el.isConnected) return;
        running = true;
        try { el.querySelectorAll('.qk [style*="font-size"]').forEach(n => n.style.fontSize = ''); fit(el); }
        finally { running = false; }
    };
    const later = () => { if (queued || gen !== el._qkGen) return; queued = true; requestAnimationFrame(() => { queued = false; run(); }); };
    run();
    let pending = 0;
    el.querySelectorAll('.qk img').forEach(img => { if (!img.complete) { pending++; img.addEventListener('load', () => { if (--pending === 0) later(); }, { once: true }); img.addEventListener('error', () => { if (--pending === 0) later(); }, { once: true }); } });
    if (document.fonts && document.fonts.status !== 'loaded') document.fonts.ready.then(later);
    if (el._qkPrint) window.removeEventListener('beforeprint', el._qkPrint);
    el._qkPrint = run; window.addEventListener('beforeprint', run);
}

/** Largest size in [lo, hi] (px) at which `ok()` holds, by binary search: 7 layout reads per element at most. */
function best(n, lo, hi, ok) {
    for (let i = 0; i < 7 && hi - lo > .2; i++) {
        const mid = (lo + hi) / 2;
        n.style.fontSize = mid + 'px';
        if (ok()) lo = mid; else hi = mid;
    }
    n.style.fontSize = lo + 'px';
}

/** One-line texts get the largest size that fits their width; fixed-height blocks scale down until they fit. */
function fit(el) {
    const wide = n => n.scrollWidth <= n.clientWidth + 1;
    const line = (sel, up, down) => el.querySelectorAll(sel).forEach(n => {
        if (!n.clientWidth) return;
        const base = parseFloat(getComputedStyle(n).fontSize);
        if (up <= 1 && wide(n)) return;
        best(n, base * down, base * up, () => wide(n));
    });
    line('.qk-c-head strong, .qk-p-head strong, .qk-g-head strong, .qk .qk-name', 1.25, .45);
    line('.qk small, .qk-c-info p, .qk-g-right p, .qk-p-rows dd, .qk-c-pill, .qk-g-pill, .qk-g-id', 1, .68);
    line('.qk-c-foot, .qk-g-foot p, .qk-p-foot p', 1, .4);
    el.querySelectorAll('.qk-p-rows, .qk-c-info, .qk-g-right').forEach(n => {
        if (n.scrollHeight <= n.clientHeight + 1) return;
        const kids = [...n.querySelectorAll('p, dt, dd, .qk-name')], sizes = kids.map(c => parseFloat(getComputedStyle(c).fontSize));
        let lo = .55, hi = 1;
        for (let i = 0; i < 6; i++) {
            const mid = (lo + hi) / 2;
            kids.forEach((c, k) => c.style.fontSize = sizes[k] * mid + 'px');
            if (n.scrollHeight <= n.clientHeight + 1) lo = mid; else hi = mid;
        }
        kids.forEach((c, k) => c.style.fontSize = sizes[k] * lo + 'px');
    });
}
/** Kept for older callers: the QR SVG of each text. */
export function svgs(texts) {
    return (texts || []).map(text => { try { return svg(text, 2); } catch { return ''; } });
}
