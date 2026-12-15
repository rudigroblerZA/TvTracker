// Getting around with a TV remote: the arrows move the focus to the nearest thing to press in that direction, and OK
// (Enter) presses it. Loaded only where the host says it is a TV (MainLayout); app.css styles the page under html.tv.

const PRESSABLE = "a[href], button:not([disabled]), input:not([disabled]):not([type=hidden]), select:not([disabled]), "
    + "textarea:not([disabled]), summary, [tabindex]:not([tabindex='-1'])";

// Sideways, a row is a row: nothing further off its line than this is "next to" what has the focus.
const ROW_SLACK = 60;

const DIRECTIONS = { ArrowUp: "up", ArrowDown: "down", ArrowLeft: "left", ArrowRight: "right" };

// Where an element is, or null when it can't be seen. A link that wraps is a piece on each line, and the box around
// them all takes in whatever else is on those lines, so it is known by its pieces.
function box(el) {
    const r = el.getBoundingClientRect();
    if (r.width < 2 || r.height < 2) return null;
    // What a closed <details> holds still has a size.
    if (el.checkVisibility && !el.checkVisibility()) return null;
    const style = getComputedStyle(el);
    if (style.visibility === "hidden" || style.opacity === "0") return null;
    const lines = [...el.getClientRects()].filter(l => l.width >= 2 && l.height >= 2);
    return place(r, lines.length > 1 ? lines : [r]);
}

// A rectangle as plain numbers (they are read many times over at each press), with the pieces it is in.
function place(r, lines) {
    const plain = ({ left, top, right, bottom, width, height }) => ({ left, top, right, bottom, width, height });
    return { ...plain(r), lines: lines.map(plain) };
}

// Something with the focus that isn't to be seen (a heading, a thing since hidden) still has a place to move from.
function unseen(el) {
    const r = el.getBoundingClientRect();
    return place(r, [r]);
}

// The piece of a wrapped link that a move that way starts from: its last line going on, its first going back.
function leaving(r, direction) {
    return direction === "down" || direction === "right" ? r.lines.at(-1) : r.lines[0];
}

function candidates() {
    // An open dialog keeps the focus inside it.
    const scope = document.querySelector("dialog[open]") ?? document;
    return [...scope.querySelectorAll(PRESSABLE)].map(el => [el, box(el)]).filter(([, r]) => r);
}

// How far b is from a going that way, or null when b isn't that way. Along the way counts once; off to the side
// counts several times over, so the next thing in a row or column wins over a nearer one that is askew.
export function distance(a, b, direction) {
    return measure(a, b, direction) ? { along, score } : null;
}

// The same, left in `along` and `score`: it is asked of every pair of things on the page at each press.
let along = 0, score = 0;

function measure(a, b, direction) {
    const vertical = direction === "up" || direction === "down";
    along = direction === "down" ? b.top - a.bottom : direction === "up" ? a.top - b.bottom
        : direction === "right" ? b.left - a.right : a.left - b.right;
    if (along < -4) return false;
    if (along < 0) along = 0;
    const a1 = vertical ? a.left : a.top, a2 = vertical ? a.right : a.bottom;
    const b1 = vertical ? b.left : b.top, b2 = vertical ? b.right : b.bottom;
    const aside = Math.max(0, b1 - a2, a1 - b2);
    if (!vertical && aside > ROW_SLACK) return false;
    score = along + (vertical ? 3 : 5) * aside + Math.abs(a1 + a2 - b1 - b2) / 200;
    return true;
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
    const around = active && active !== document.body ? box(active) ?? unseen(active) : null;
    if (!around || (around.width === 0 && around.height === 0)) {
        const onScreen = all.filter(([, r]) => r.top >= 0 && r.bottom <= innerHeight);
        const inPage = onScreen.filter(([el]) => el.closest("main"));
        return (inPage[0] ?? onScreen[0] ?? all[0]) ?? null;
    }
    const best = nearest(active, around, direction, all);
    // Going on the same way from a stop made on the way past (below) ends where that press was headed.
    const headed = detour?.el === active && detour.direction === direction && detour.to.el.isConnected ? detour.to : null;
    // The nearest thing each way can leave something out for good: a button alone at the far end of a row, say. What
    // can't be got to from here by any presses is stopped at on the way past it.
    const from = leaving(around, direction);
    const limit = headed ? distance(from, headed.r, direction)?.along : best?.along;
    let passed = null;
    for (const [el, r] of stranded(active, around, all)) {
        if (measure(from, r, direction) && (limit == null || along < limit) && (!passed || along < passed.along)) passed = { el, r, along };
    }
    const to = passed ?? headed ?? best;
    detour = passed && (headed ?? best) ? { el: passed.el, direction, to: headed ?? best } : null;
    return to ? [to.el, to.r] : null;
}

let detour = null;

// The nearest thing that way from an element, by the pieces of each.
function nearest(active, around, direction, all) {
    const from = leaving(around, direction);
    let best = null, least = Infinity, gap = 0;
    for (const pair of all) {
        if (pair[0] === active) continue;
        for (const line of pair[1].lines) {
            if (measure(from, line, direction) && score < least) {
                [best, least, gap] = [pair, score, along];
            }
        }
    }
    return best ? { el: best[0], r: best[1], along: gap } : null;
}

// What no run of presses reaches from an element, going by the nearest thing each way alone.
function stranded(active, around, all) {
    const reached = new Set([active]);
    const queue = [[active, around]];
    while (queue.length) {
        const [el, r] = queue.pop();
        for (const direction of Object.values(DIRECTIONS)) {
            const to = nearest(el, r, direction, all);
            if (to && !reached.has(to.el)) {
                reached.add(to.el);
                queue.push([to.el, to.r]);
            }
        }
    }
    return all.filter(([el]) => !reached.has(el));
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
