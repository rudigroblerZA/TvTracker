// Getting around with a TV remote: the arrows move the focus to the nearest thing to press in that direction, and OK
// (Enter) presses it. Loaded only where the host says it is a TV (MainLayout); app.css styles the page under html.tv.

const PRESSABLE = "a[href], button:not([disabled]), input:not([disabled]):not([type=hidden]), select:not([disabled]), "
    + "textarea:not([disabled]), summary, [tabindex]:not([tabindex='-1'])";

// Sideways, a row is a row: nothing further off its line than this is "next to" what has the focus.
const ROW_SLACK = 60;

const DIRECTIONS = { ArrowUp: "up", ArrowDown: "down", ArrowLeft: "left", ArrowRight: "right" };
const WAYS = Object.values(DIRECTIONS);

// What stays put while the page scrolls under it. It is always above or below whatever has the focus, so going up or
// down the page it is gone to only when the page has nothing further that way.
const PINNED = ".app-header, .bottom-bar, .match-answer";

// Where an element is, or null when it can't be seen. A link that wraps is a piece on each line, and the box around
// them all takes in whatever else is on those lines, so it is known by its pieces.
function box(el) {
    // A file picker's own field is hidden behind its label, which is its button, so it is where the label is: as
    // long as it is there to take the focus (app.css rings the label).
    return seen(el) ?? (el.type === "file" && el.getClientRects().length && getComputedStyle(el).visibility !== "hidden"
        ? seen(el.closest("label")) : null);
}

function seen(el) {
    if (!el) return null;
    const r = el.getBoundingClientRect();
    if (r.width < 2 || r.height < 2) return null;
    // What a closed <details> holds still has a size.
    if (el.checkVisibility && !el.checkVisibility()) return null;
    const style = getComputedStyle(el);
    if (style.visibility === "hidden" || style.opacity === "0") return null;
    const lines = [...el.getClientRects()].filter(l => l.width >= 2 && l.height >= 2);
    return place(r, lines);
}

// A rectangle as plain numbers (they are read many times over at each press), with the pieces it is in.
const plain = ({ left, top, right, bottom }) => ({ left, top, right, bottom });

function place(r, lines) {
    const whole = plain(r);
    whole.lines = lines.length > 1 ? lines.map(plain) : [whole];
    return whole;
}

// Something with the focus that isn't to be seen (a heading, a thing since hidden) still has a place to move from,
// unless it has no place at all.
function unseen(el) {
    const r = el.getBoundingClientRect();
    return r.width || r.height ? place(r, [r]) : null;
}

// The piece of a wrapped link that a move that way starts from: its last line going on, its first going back.
function leaving(r, direction) {
    return direction === "down" || direction === "right" ? r.lines.at(-1) : r.lines[0];
}

function candidates() {
    // An open dialog keeps the focus inside it.
    const scope = document.querySelector("dialog[open]") ?? document;
    return [...scope.querySelectorAll(PRESSABLE)].map(el => ({ el, r: box(el), pinned: !!el.closest(PINNED) })).filter(c => c.r);
}

// How far b is from a going that way, left in `along` and `score` (every pair of things on the page is asked at each
// press, so nothing is made to hold the answer); false when b isn't that way. Along the way counts once; off to the
// side counts several times over, so the next thing in a row or column wins over a nearer one that is askew.
let along = 0, score = 0;

const upOrDown = direction => direction === "up" || direction === "down";

function measure(a, b, direction) {
    const vertical = upOrDown(direction);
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

// Room for the ring round what has the focus, and a little of what is above and below it.
const MARGIN = 20;

// How much of the top and the foot of the screen what is pinned there covers, as tall as it is now: a long app name
// can put the header on two rows. Nothing covers an open dialog.
function covered(el) {
    let top = 0, foot = 0;
    if (!el.closest("dialog")) {
        for (const pinned of document.querySelectorAll(PINNED)) {
            const r = seen(pinned);
            if (!r) continue;
            if (r.top <= 0) top = Math.max(top, r.bottom);
            else if (r.bottom >= innerHeight - MARGIN) foot = Math.max(foot, innerHeight - r.top);
        }
    }
    return { top, foot };
}

function show(el, r) {
    el.focus({ preventScroll: true });
    const { top, foot } = el.closest(PINNED) ? { top: 0, foot: 0 } : covered(el);
    const room = innerHeight - top - foot - 2 * MARGIN;
    const comfortable = r.top >= top + MARGIN && r.bottom <= innerHeight - foot - MARGIN && r.left >= 0 && r.right <= innerWidth;
    // The margin keeps it clear of what is pinned while it scrolls. Taller than the room there is, its top is shown.
    const { scrollMarginTop, scrollMarginBottom } = el.style;
    el.style.scrollMarginTop = `${top + MARGIN}px`;
    el.style.scrollMarginBottom = `${foot + MARGIN}px`;
    el.scrollIntoView({ block: comfortable ? "nearest" : r.bottom - r.top > room ? "start" : "center", inline: comfortable ? "nearest" : "center" });
    Object.assign(el.style, { scrollMarginTop, scrollMarginBottom });
}

// Where to move to (the element and its place), or null to leave the key to the page (which scrolls).
function next(direction) {
    const all = candidates();
    const active = document.activeElement;
    const me = active && active !== document.body ? all.find(c => c.el === active) ?? elsewhere(active) : null;
    if (!me) {
        const onScreen = all.filter(c => c.r.top >= 0 && c.r.bottom <= innerHeight);
        return onScreen.find(c => c.el.closest("main")) ?? onScreen[0] ?? all[0] ?? null;
    }
    const best = nearest(me, direction, all);
    // Going on the same way from a stop made on the way past (below) ends where that press was headed.
    // (Found afresh: the page has scrolled since.)
    const headed = detour?.el === active && detour.direction === direction ? all.find(c => c.el === detour.to) ?? null : null;
    const goal = headed ?? best;
    // The nearest thing each way can leave something out for good: a button alone at the far end of a row, say. What
    // can't be got to from here by any presses is stopped at on the way past it.
    const from = leaving(me.r, direction);
    const limit = !goal ? Infinity : goal === best ? best.along : measure(from, goal.r, direction) ? along : Infinity;
    // (What is pinned is never passed on the way up or down the page: it is got to from the page's end.)
    const pageOnly = inPage(me, direction);
    const before = [];
    for (const c of all) {
        if (c.el !== active && !(pageOnly && c.pinned) && measure(from, c.r, direction) && along < limit) before.push({ ...c, along });
    }
    let passed = null;
    for (const c of stranded(me, all, before)) {
        if (!passed || c.along < passed.along) passed = c;
    }
    detour = passed && goal ? { el: passed.el, direction, to: goal.el } : null;
    return passed ?? goal;
}

let detour = null;

// What has the focus when it isn't one of the things to press: a heading, or a thing since hidden. Null when it has
// no place at all.
function elsewhere(el) {
    const r = box(el) ?? unseen(el);
    return r ? { el, r, pinned: !!el.closest(PINNED) } : null;
}

// Whether a move that way is one up or down the page, from something of the page's.
const inPage = (at, direction) => upOrDown(direction) && !at.pinned;

// The nearest thing that way from one, by the pieces of each. In the page, anything of the page's beats anything
// pinned.
function nearest(at, direction, all) {
    const from = leaving(at.r, direction);
    const pageFirst = inPage(at, direction);
    // 0 for the page's own, 1 for what is pinned where the page comes first: a lower tier beats any score.
    let best = null, tier = 2, least = Infinity, gap = 0;
    for (const c of all) {
        if (c.el === at.el) continue;
        const its = pageFirst && c.pinned ? 1 : 0;
        if (its > tier) continue;
        for (const line of c.r.lines) {
            if (measure(from, line, direction) && (its < tier || score < least)) {
                best = c;
                tier = its;
                least = score;
                gap = along;
            }
        }
    }
    return best ? { ...best, along: gap } : null;
}

// Which of `wanted` no run of presses reaches from one, going by the nearest thing each way alone.
function stranded(at, all, wanted) {
    if (!wanted.length) return wanted;
    const reached = new Set([at.el]);
    const queue = [at];
    let left = wanted.length;
    const sought = new Set(wanted.map(c => c.el));
    while (queue.length && left) {
        const here = queue.pop();
        for (const direction of WAYS) {
            const to = nearest(here, direction, all);
            if (to && !reached.has(to.el)) {
                reached.add(to.el);
                queue.push(to);
                if (sought.has(to.el)) left--;
            }
        }
    }
    return wanted.filter(c => !reached.has(c.el));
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
    if (!to || farOff(to.r, direction)) return;
    e.preventDefault();
    show(to.el, to.r);
}

let started = false;

export function start() {
    if (started) return;
    started = true;
    document.documentElement.classList.add("tv");
    document.addEventListener("keydown", onKey);
}
