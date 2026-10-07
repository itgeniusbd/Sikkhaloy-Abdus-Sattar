// AI assistant visual mode: highlight / scroll the page control the assistant is filling. For the specialised flows
// (marks, SMS, fee, notice) values are set by the page's own Blazor state (normal bindings, validation and save path).
// The generic page driver (AgentUiDriver) also scans the open page's controls and applies simple steps the way a user
// would: the native value setter + input / change events (Blazor's own handlers run and re-render), clicks, Enter.
const PREF_KEY = "sk.ai.visual";
let styleAdded = false;

function addStyle() {
    if (styleAdded) return;
    styleAdded = true;
    const css = `
@keyframes skAiPulse { 0% { box-shadow: 0 0 0 0 rgba(79,70,229,.55); } 70% { box-shadow: 0 0 0 10px rgba(79,70,229,0); } 100% { box-shadow: 0 0 0 0 rgba(79,70,229,0); } }
.ai-drive-hl { outline: 3px solid #6366f1 !important; outline-offset: 2px; border-radius: 6px; animation: skAiPulse 1.1s ease-out 1; transition: outline-color .3s; background-color: rgba(99,102,241,.08) !important; }
.ai-drive-target { outline: 3px dashed #f97316 !important; outline-offset: 3px; border-radius: 8px; animation: skAiPulse 1.4s ease-out infinite; }
@media (min-width: 1100px) { body.ai-driving { padding-right: 400px; box-sizing: border-box; } }
@media (max-width: 1099px) { body.ai-driving { padding-bottom: 150px; } }
@media (min-width: 1100px) { body.ai-docked { padding-right: 400px; box-sizing: border-box; } }
@media (max-width: 1099px) { body.ai-docked { padding-bottom: 46vh; } }
@media print { .ai-drive-hl, .ai-drive-target { outline: none !important; animation: none !important; background: none !important; } }
`;
    const el = document.createElement("style");
    el.setAttribute("data-sk-ai-drive", "1");
    el.textContent = css;
    document.head.appendChild(el);
}

function find(key) {
    if (!key) return null;
    const safe = (window.CSS && CSS.escape) ? CSS.escape(key) : String(key).replace(/"/g, '\\"');
    return document.querySelector(`[data-agent="${safe}"]`);
}

export function driving(on) {
    addStyle();
    document.body.classList.toggle("ai-driving", !!on);
    if (!on) clear();
}

export function focus(key, smooth) {
    addStyle();
    const el = find(key);
    if (!el) return false;
    try { el.scrollIntoView({ behavior: smooth ? "smooth" : "auto", block: "center", inline: "nearest" }); } catch { el.scrollIntoView(); }
    el.classList.remove("ai-drive-hl");
    void el.offsetWidth; // restart the pulse
    el.classList.add("ai-drive-hl");
    clearTimeout(el._skAiT);
    el._skAiT = setTimeout(() => el.classList.remove("ai-drive-hl"), 1500);
    return true;
}

export function mark(key, on) {
    addStyle();
    document.querySelectorAll(".ai-drive-target").forEach(x => x.classList.remove("ai-drive-target"));
    if (!on) return false;
    const el = find(key);
    if (!el) return false;
    try { el.scrollIntoView({ behavior: "smooth", block: "center", inline: "nearest" }); } catch { el.scrollIntoView(); }
    el.classList.add("ai-drive-target");
    return true;
}

export function clear() {
    document.querySelectorAll(".ai-drive-hl, .ai-drive-target").forEach(x => x.classList.remove("ai-drive-hl", "ai-drive-target"));
}

export function width() {
    return window.innerWidth || document.documentElement.clientWidth || 0;
}

export function getPref() {
    try { return localStorage.getItem(PREF_KEY) !== "0"; } catch { return true; }
}

export function setPref(on) {
    try { localStorage.setItem(PREF_KEY, on ? "1" : "0"); } catch { }
}

// ------------------------------------------------------------------ generic page driver

const SKIP = ".ai-panel, .ai-fab, .ai-backdrop, .app-sidebar, .sp-side, .sp-bottom, .id-suggest, [role=listbox], [data-ai-skip], .modal-backdrop";
const BUSY = ".acc-loading, .acc-loading-back, .acc-spinner, .sp-report-loading, [aria-busy='true'], .is-busy, .spinner-border, .loading-overlay";
const SKIP_TYPES = new Set(["hidden", "password", "tel", "email", "file", "image", "color", "range", "reset"]);
let seq = 0;

function pageRoot() {
    return document.querySelector("main.app-content") || document.querySelector("main.sp-main") || document.querySelector("main") || document.body;
}

function shown(el) {
    if (!el || !el.isConnected) return false;
    const r = el.getBoundingClientRect();
    if (r.width === 0 && r.height === 0) return false;
    const cs = getComputedStyle(el);
    return cs.visibility !== "hidden" && cs.display !== "none";
}

function clip(t, n) {
    t = (t || "").replace(/\s+/g, " ").trim();
    return t.length > n ? t.slice(0, n - 1) + "…" : t;
}

function textOf(el) {
    if (!el) return "";
    const c = el.cloneNode(true);
    c.querySelectorAll("input, select, textarea, button, svg, script, style, .id-suggest").forEach(x => x.remove());
    return clip(c.textContent, 70);
}

function byId(id) {
    if (!id) return null;
    const safe = (window.CSS && CSS.escape) ? CSS.escape(id) : String(id).replace(/"/g, '\\"');
    return document.querySelector(`[data-ai-id="${safe}"]`);
}

function kindOf(el) {
    const tag = el.tagName;
    if (tag === "SELECT") return "select";
    if (tag === "TEXTAREA") return "textarea";
    if (tag === "INPUT") {
        const t = (el.type || "text").toLowerCase();
        if (SKIP_TYPES.has(t)) return null;
        if (t === "button" || t === "submit") return "button";
        if (["date", "month", "time", "number", "search", "checkbox", "radio"].includes(t)) return t;
        if (t === "datetime-local" || t === "week") return null;
        return "text";
    }
    const role = (el.getAttribute("role") || "").toLowerCase();
    const parentCls = (el.parentElement && el.parentElement.className && typeof el.parentElement.className === "string") ? el.parentElement.className : "";
    if (role === "tab" || /(^|[\s_-])tabs?($|[\s_-])/i.test(parentCls)) return "tab";
    if (tag === "BUTTON" || role === "button") return "button";
    if (tag === "A" && /(^|[\s_-])(btn|button)($|[\s_-])/i.test(el.className || "")) return "button";
    return null;
}

function labelOf(el, kind) {
    let t = el.getAttribute("aria-label") || "";
    if (!t && el.id) {
        const safe = (window.CSS && CSS.escape) ? CSS.escape(el.id) : el.id;
        const l = document.querySelector(`label[for="${safe}"]`);
        if (l) t = textOf(l);
    }
    if (!t && (kind === "button" || kind === "tab")) t = textOf(el) || el.value || "";
    if (!t) { const l = el.closest("label"); if (l) t = textOf(l); }
    if (!t) t = el.getAttribute("title") || el.getAttribute("placeholder") || "";
    if (!t) {
        const prev = el.previousElementSibling;
        if (prev && /^(LABEL|SPAN|STRONG|B|SMALL|P)$/.test(prev.tagName)) t = textOf(prev);
    }
    if (!t && el.parentElement) {
        const l = el.parentElement.querySelector(":scope > label, :scope > span, :scope > strong, :scope > small");
        if (l && !l.contains(el)) t = textOf(l);
    }
    if (!t && el.parentElement && el.parentElement.parentElement) {
        const l = el.parentElement.parentElement.querySelector(":scope > label, :scope > span, :scope > strong");
        if (l && !l.contains(el)) t = textOf(l);
    }
    if (!t && kind === "select" && el.options.length) t = el.options[0].text;
    if (!t) t = el.getAttribute("name") || "";
    return clip(t, 60);
}

function valueOf(el, kind) {
    if (kind === "select") return el.selectedIndex >= 0 && el.options[el.selectedIndex] ? clip(el.options[el.selectedIndex].text, 50) : "";
    if (kind === "checkbox" || kind === "radio") return el.checked ? "on" : "off";
    if (["date", "month", "time", "number"].includes(kind)) return el.value || "";
    if (kind === "text" || kind === "search") {
        const v = (el.value || "").trim();
        return v.length <= 40 && !/\d{6,}/.test(v.replace(/[\s-]/g, "")) ? v : (v ? "…" : "");
    }
    return null;
}

/** Controls of the open page (not the assistant panel, menus, table rows or private inputs). */
export function scan(maxControls, maxOptions) {
    addStyle();
    const root = pageRoot();
    const out = { title: clip(document.title, 80), headings: [], controls: [], tableRows: 0, truncated: false };
    root.querySelectorAll("h1, h2, h3, .page-title, legend").forEach(h => {
        if (out.headings.length >= 8 || h.closest(SKIP) || !shown(h)) return;
        const t = clip(h.textContent, 80);
        if (t && !out.headings.includes(t)) out.headings.push(t);
    });
    root.querySelectorAll("tbody tr").forEach(tr => { if (out.tableRows < 100000 && shown(tr)) out.tableRows++; });
    const els = root.querySelectorAll("input, select, textarea, button, [role=tab], [role=button], a");
    for (const el of els) {
        if (el.closest(SKIP) || el.closest("tbody")) continue;
        const kind = kindOf(el);
        if (!kind || !shown(el)) continue;
        if (out.controls.length >= maxControls) { out.truncated = true; break; }
        let id = el.getAttribute("data-ai-id");
        if (!id) { id = "c" + (++seq); el.setAttribute("data-ai-id", id); }
        const c = {
            id, kind,
            label: labelOf(el, kind),
            value: valueOf(el, kind),
            options: [], moreOptions: 0,
            disabled: !!el.disabled || el.getAttribute("aria-disabled") === "true",
            filter: !!el.closest("[class*='filter'], [class*='search'], [role='search'], [class*='toolbar']")
        };
        if (kind === "select") {
            const opts = Array.from(el.options).map(o => clip(o.text, 50));
            c.options = opts.slice(0, maxOptions);
            c.moreOptions = Math.max(0, opts.length - maxOptions);
        }
        if (kind === "tab" && /(^|\s)(active|is-active|selected|on)(\s|$)/.test(el.className || "")) c.value = "active";
        out.controls.push(c);
    }
    return out;
}

function pulse(el) {
    addStyle();
    try { el.scrollIntoView({ behavior: "smooth", block: "center", inline: "nearest" }); } catch { try { el.scrollIntoView(); } catch { } }
    el.classList.remove("ai-drive-hl");
    void el.offsetWidth;
    el.classList.add("ai-drive-hl");
    clearTimeout(el._skAiT);
    el._skAiT = setTimeout(() => el.classList.remove("ai-drive-hl"), 1500);
}

function nativeSet(el, v) {
    const proto = el.tagName === "TEXTAREA" ? HTMLTextAreaElement.prototype : el.tagName === "SELECT" ? HTMLSelectElement.prototype : HTMLInputElement.prototype;
    const d = Object.getOwnPropertyDescriptor(proto, "value");
    if (d && d.set) d.set.call(el, v); else el.value = v;
}

function fire(el, type) { el.dispatchEvent(new Event(type, { bubbles: true })); }

/** Option texts of a select (current, after any re-render). */
export function options(id) {
    const el = byId(id);
    if (!el || el.tagName !== "SELECT") return null;
    return Array.from(el.options).map(o => (o.text || "").replace(/\s+/g, " ").trim());
}

/** Types a value into an input (Blazor sees input + change). Returns ok / missing / disabled / rejected. */
export function setValue(id, v) {
    const el = byId(id);
    if (!el) return "missing";
    if (el.disabled || el.readOnly) return "disabled";
    pulse(el);
    try { el.focus({ preventScroll: true }); } catch { }
    nativeSet(el, v ?? "");
    fire(el, "input");
    fire(el, "change");
    return (el.value || "") === (v ?? "") || (v && el.value) ? "ok" : "rejected";
}

/** Selects an option by index (Blazor sees change). */
export function choose(id, index) {
    const el = byId(id);
    if (!el || el.tagName !== "SELECT") return "missing";
    if (el.disabled) return "disabled";
    if (index < 0 || index >= el.options.length) return "rejected";
    pulse(el);
    if (el.selectedIndex !== index) {
        el.selectedIndex = index;
        fire(el, "change");
    }
    return "ok";
}

export function check(id, on) {
    const el = byId(id);
    if (!el) return "missing";
    if (el.disabled) return "disabled";
    pulse(el);
    if (!!el.checked !== !!on) el.click();
    return "ok";
}

export function click(id) {
    const el = byId(id);
    if (!el) return "missing";
    if (el.disabled || el.getAttribute("aria-disabled") === "true") return "disabled";
    pulse(el);
    el.click();
    return "ok";
}

/** Enter in a search box (pages search on Enter). Synthetic keys never submit a native form. */
export function enter(id) {
    const el = byId(id);
    if (!el) return "missing";
    for (const type of ["keydown", "keyup"])
        el.dispatchEvent(new KeyboardEvent(type, { key: "Enter", code: "Enter", bubbles: true }));
    return "ok";
}

/** Marks / unmarks the button the assistant is about to press (waiting for Yes). */
export function target(id, on) {
    addStyle();
    document.querySelectorAll(".ai-drive-target").forEach(x => x.classList.remove("ai-drive-target"));
    if (!on) return false;
    const el = byId(id);
    if (!el) return false;
    try { el.scrollIntoView({ behavior: "smooth", block: "center", inline: "nearest" }); } catch { }
    el.classList.add("ai-drive-target");
    return true;
}

/** The page's student-ID / search box: data-ai-id or "". */
export function idInput() {
    const root = pageRoot();
    const list = Array.from(root.querySelectorAll("input.si-find-input, input[type=search], input[type=text]"))
        .filter(el => !el.closest(SKIP) && !el.closest("tbody") && shown(el) && !el.disabled);
    const score = el => {
        const t = ((el.getAttribute("placeholder") || "") + " " + labelOf(el, "text")).toLowerCase();
        return (el.classList.contains("si-find-input") ? 2 : 0) + (/\bid\b|আইডি|student|শিক্ষার্থী|ছাত্র/.test(t) ? 3 : 0) + (el.type === "search" ? 1 : 0);
    };
    let best = null, bestScore = 0;
    for (const el of list) { const s = score(el); if (s > bestScore) { best = el; bestScore = s; } }
    if (!best || bestScore < 2) return "";
    let id = best.getAttribute("data-ai-id");
    if (!id) { id = "c" + (++seq); best.setAttribute("data-ai-id", id); }
    return id;
}

function isBusy() {
    for (const el of pageRoot().querySelectorAll(BUSY)) if (!el.closest(SKIP) && shown(el)) return true;
    return false;
}

export function busy() { return isBusy(); }

/** Resolves when the page has been quiet (no DOM changes, no spinner) for quietMs, or after maxMs. */
export function settle(quietMs, maxMs) {
    return new Promise(resolve => {
        const root = pageRoot();
        const start = Date.now();
        let last = start;
        const mo = new MutationObserver(() => { last = Date.now(); });
        try { mo.observe(root, { childList: true, subtree: true, characterData: true, attributes: true, attributeFilter: ["disabled", "aria-busy"] }); } catch { }
        const tick = () => {
            const now = Date.now();
            if (now - start >= maxMs || (now - last >= quietMs && !isBusy())) { mo.disconnect(); resolve(now - start); }
            else setTimeout(tick, 60);
        };
        setTimeout(tick, Math.min(quietMs, 150));
    });
}

/** Panel docked beside the page (no backdrop): pad the page so the panel does not cover it. */
export function docked(on) {
    addStyle();
    document.body.classList.toggle("ai-docked", !!on);
}

export function path() {
    return location.pathname;
}
