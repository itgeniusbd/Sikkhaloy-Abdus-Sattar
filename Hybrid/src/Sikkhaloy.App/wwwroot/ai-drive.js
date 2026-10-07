// AI assistant visual mode: highlight / scroll the page control the assistant is filling. Only DOM decoration;
// values are set by the page's own Blazor state (normal bindings, validation and save path).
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
