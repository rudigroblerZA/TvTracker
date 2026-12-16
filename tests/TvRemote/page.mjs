// A page for tv.js to run against without a browser: things with a place, a scroll offset and a focus. Only what the
// script asks of a page is here. Each page loads its own copy of the script, which is started once per page.

const SCRIPT = new URL("../../src/Clients/TvTracker.UI/wwwroot/tv.js", import.meta.url);
let pages = 0;

/**
 * Makes a page and starts the remote on it. Each thing is { id, x, y, w, h } and, where it matters:
 *   tag ("a"), type, value, caret (where in the text), within (["main"]: the tags and .classes round it),
 *   lines ([[x, y, w, h], ...]: a wrapped link's pieces), closed (inside a closed <details>), hidden (visibility),
 *   opacity, unrendered (display: none), disabled, label (the thing that is its label), press (false: not a control).
 */
export async function page(things, { height = 540, width = 960, dialog = null } = {}) {
    const classes = new Set();
    const handlers = [];
    let scrollY = 0;

    const elements = things.map(thing => {
        const pinned = (thing.within ?? ["main"]).some(a => a.startsWith(".app-header") || a.startsWith(".bottom-bar") || a.startsWith(".match-answer"));
        const rect = ([x, y, w, h]) => {
            const top = pinned ? y : y - scrollY;
            return { left: x, top, right: x + w, bottom: top + h, width: w, height: h };
        };
        const whole = [thing.x, thing.y, thing.w ?? 100, thing.h ?? 30];
        const el = {
            id: thing.id,
            tagName: (thing.tag ?? "a").toUpperCase(),
            type: thing.type,
            value: thing.value ?? "",
            isContentEditable: false,
            clicks: 0,
            within: thing.within ?? ["main"],
            press: thing.press !== false && !thing.disabled,
            inDialog: !!thing.inDialog,
            style: { visibility: thing.hidden ? "hidden" : "visible", opacity: thing.opacity ?? "1" },
            getBoundingClientRect: () => thing.unrendered ? rect([0, 0, 0, 0]) : rect(whole),
            getClientRects: () => thing.unrendered ? [] : (thing.lines ?? [whole]).map(rect),
            checkVisibility: () => !thing.closed && !thing.unrendered,
            closest(selector) {
                if (selector === "label") return el.label ?? null;
                return selector.split(",").map(s => s.trim()).some(s => el.within.includes(s)) ? el : null;
            },
            focus() { document.activeElement = el; },
            click() { el.clicks++; },
            scrollIntoView({ block }) {
                const [, y, , h] = whole;
                if (pinned) return;
                if (block === "center") scrollY = Math.max(0, y + h / 2 - height / 2);
                else if (y - scrollY < 0) scrollY = y;
                else if (y + h - scrollY > height) scrollY = y + h - height;
            },
        };
        if (thing.caret != null) el.selectionStart = el.selectionEnd = thing.caret;
        return el;
    });
    for (const [i, thing] of things.entries()) {
        if (thing.label) elements[i].label = elements[things.findIndex(t => t.id === thing.label)];
    }

    const pressable = scope => elements.filter(el => el.press && (!scope || el.inDialog));
    const body = { tagName: "BODY" };
    const document = {
        body,
        activeElement: body,
        documentElement: { classList: { add: c => classes.add(c), contains: c => classes.has(c) } },
        addEventListener: (name, handler) => { if (name === "keydown") handlers.push(handler); },
        querySelector: selector => selector === "dialog[open]" && dialog ? { querySelectorAll: () => pressable(true) } : null,
        querySelectorAll: () => pressable(false),
    };
    Object.assign(globalThis, { document, innerHeight: height, innerWidth: width, getComputedStyle: el => el.style });

    const script = await import(`${SCRIPT.href}?page=${++pages}`);
    script.start();

    const find = id => elements.find(el => el.id === id) ?? (() => { throw new Error(`Nothing on the page is called ${id}`); })();
    return {
        script,
        classes,
        handlers,
        find,
        /** Puts the focus on a thing, as a press before would have. */
        focus(id) { find(id).focus(); },
        /** Scrolls the page, as the viewer's earlier presses would have. */
        scrollTo(y) { scrollY = y; },
        get scrollY() { return scrollY; },
        /** What has the focus, by its id; null when nothing has. */
        get focused() { return document.activeElement === body ? null : document.activeElement.id; },
        /** Presses a key. Says whether the script took it (so the page didn't scroll or type with it). */
        press(key, modifiers = {}) {
            const e = { key, defaultPrevented: false, preventDefault() { e.defaultPrevented = true; }, ...modifiers };
            for (const handler of handlers) handler(e);
            return e.defaultPrevented;
        },
    };
}
