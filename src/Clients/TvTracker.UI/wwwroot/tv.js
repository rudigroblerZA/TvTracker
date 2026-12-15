// Getting around with a TV remote: the arrows move the focus to the nearest thing to press in that direction, and OK
// (Enter) presses it. Loaded only where the host says it is a TV (MainLayout); app.css styles the page under html.tv.

const PRESSABLE = "a[href], button:not([disabled]), input:not([disabled]):not([type=hidden]), select:not([disabled]), "
    + "textarea:not([disabled]), summary, [tabindex]:not([tabindex='-1'])";

// Sideways, a row is a row: nothing further off its line than this is "next to" what has the focus.
const ROW_SLACK = 60;

const DIRECTIONS = { ArrowUp: "up", ArrowDown: "down", ArrowLeft: "left", ArrowRight: "right" };

function box(el) {
    const r = el.getBoundingClientRect();
    if (r.width < 2 || r.height < 2) return null;
    const style = getComputedStyle(el);
    return style.visibility === "hidden" || style.opacity === "0" ? null : r;
}

function candidates() {
    // An open dialog keeps the focus inside it.
    const scope = document.querySelector("dialog[open]") ?? document;
    return [...scope.querySelectorAll(PRESSABLE)].map(el => [el, box(el)]).filter(([, r]) => r);
}

// How far b is from a going that way, or null when b isn't that way. Along the way counts once; off to the side
// counts several times over, so the next thing in a row or column wins over a nearer one that is askew.
export function distance(a, b, direction) {
    const vertical = direction === "up" || direction === "down";
    const along = direction === "down" ? b.top - a.bottom : direction === "up" ? a.top - b.bottom
        : direction === "right" ? b.left - a.right : a.left - b.right;
    if (along < -4) return null;
    const [a1, a2, b1, b2] = vertical ? [a.left, a.right, b.left, b.right] : [a.top, a.bottom, b.top, b.bottom];
    const aside = Math.max(0, b1 - a2, a1 - b2);
    if (!vertical && aside > ROW_SLACK) return null;
    const centres = Math.abs((a1 + a2) / 2 - (b1 + b2) / 2);
    return { along: Math.max(0, along), score: Math.max(0, along) + (vertical ? 3 : 5) * aside + centres / 100 };
}

// Whether an arrow belongs to the field itself: moving the caret in text, or a slider's value.
function keepsArrow(el, direction) {
    const sideways = direction === "left" || direction === "right";
    if (el.isContentEditable) return true;
    if (el.tagName === "TEXTAREA" || (el.tagName === "INPUT" && !["checkbox", "radio", "button", "submit", "range", "file"].includes(el.type))) {
        let start, end;
        try { [start, end] = [el.selectionStart, el.selectionEnd]; } catch { }
        if (start == null) return sideways;
        if (el.tagName === "INPUT" && !sideways) return false;
        const back = direction === "left" || direction === "up";
        return back ? start > 0 : end < el.value.length;
    }
    return el.tagName === "INPUT" && el.type === "range" && sideways;
}

function show(el, r) {
    el.focus({ preventScroll: true });
    const comfortable = r.top >= 90 && r.bottom <= innerHeight - 40 && r.left >= 0 && r.right <= innerWidth;
    el.scrollIntoView({ block: comfortable ? "nearest" : "center", inline: comfortable ? "nearest" : "center" });
}

// The element to move to, or null to leave the key to the page (which scrolls).
export function next(direction) {
    const all = candidates();
    const active = document.activeElement;
    const from = active && active !== document.body ? active.getBoundingClientRect() : null;
    if (!from || (from.width === 0 && from.height === 0)) {
        const onScreen = all.filter(([, r]) => r.top >= 0 && r.bottom <= innerHeight);
        const inPage = onScreen.filter(([el]) => el.closest("main"));
        return (inPage[0] ?? onScreen[0] ?? all[0]) ?? null;
    }
    let best = null;
    for (const [el, r] of all) {
        if (el === active) continue;
        const d = distance(from, r, direction);
        if (d && (!best || d.score < best.d.score)) best = { el, r, d };
    }
    return best ? [best.el, best.r] : null;
}

// Whether that is well off the screen that way: a long stretch of reading with nothing to press in it lies between,
// and the page scrolls through it rather than leaping over it. Scrolled near enough, the next press goes there.
function farOff(r, direction) {
    return direction === "down" ? r.top > innerHeight * 1.25 : direction === "up" && r.bottom < -innerHeight * 0.25;
}

function onKey(e) {
    if (e.ctrlKey || e.altKey || e.metaKey || e.defaultPrevented) return;
    const active = document.activeElement;
    if (e.key === "Enter" && active?.tagName === "INPUT" && (active.type === "checkbox" || active.type === "radio")) {
        e.preventDefault();
        active.click();
        return;
    }
    const direction = DIRECTIONS[e.key];
    if (!direction || (active && active !== document.body && keepsArrow(active, direction))) return;
    const to = next(direction);
    if (!to || farOff(to[1], direction)) return;
    e.preventDefault();
    show(to[0], to[1]);
}

let started = false;

export function start() {
    if (started) return;
    started = true;
    document.documentElement.classList.add("tv");
    document.addEventListener("keydown", onKey);
}
