// A page for tv.js to run against without a browser: things with a place, a scroll offset and a focus. Only what the
// script asks of a page is here. Each page loads its own copy of the script, which is started once per page.

const SCRIPT = new URL("../../src/Clients/TvTracker.UI/wwwroot/tv.js", import.meta.url);
let pages = 0;

/**
 * Makes a page and starts the remote on it. Each thing is { id, x, y, w, h } and, where it matters:
 *   tag ("a"), type, value, caret (where in the text), within (["main"]: the tags and .classes round it),
 *   fixed (stays put while the page scrolls, as what tv.js calls pinned does), is (".app-header": what is itself pinned,
 *   covering the page where it is), inDialog (inside the open dialog),
 *   lines ([[x, y, w, h], ...]: a wrapped link's pieces), closed (inside a closed <details>), hidden (visibility),
 *   opacity, unrendered (display: none), disabled, label (the thing that is its label), press (false: not a control).
 */
export async function page(things, { height = 540 } = {}) {
    const classes = new Set();
    const handlers = [];
    let scrollY = 0;

    const elements = things.map(thing => {
        const pinned = !!thing.fixed;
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
            clicks: 0,
            within: thing.within ?? ["main"],
            press: thing.press !== false && !thing.disabled,
            inDialog: !!thing.inDialog,
            is: thing.is,
            style: { visibility: thing.hidden ? "hidden" : "visible", opacity: thing.opacity ?? "1", scrollMarginTop: "", scrollMarginBottom: "" },
            getBoundingClientRect: () => thing.unrendered ? rect([0, 0, 0, 0]) : rect(whole),
            getClientRects: () => thing.unrendered ? [] : (thing.lines ?? [whole]).map(rect),
            checkVisibility: () => !thing.closed && !thing.unrendered,
            closest(selector) {
                if (selector === "label") return el.label ?? null;
                if (selector === "dialog") return el.inDialog ? el : null;
                return selector.split(",").map(s => s.trim()).some(s => el.within.includes(s)) ? el : null;
            },
            focus() { document.activeElement = el; },
            click() { el.clicks++; },
            scrollIntoView({ block }) {
                if (pinned) return;
                // As a browser does, the margins count as part of the thing.
                const top = whole[1] - (parseFloat(el.style.scrollMarginTop) || 0);
                const bottom = whole[1] + whole[3] + (parseFloat(el.style.scrollMarginBottom) || 0);
                if (block === "center") scrollY = (top + bottom - height) / 2;
                else if (block === "start" || top < scrollY) scrollY = top;
                else if (bottom - scrollY > height) scrollY = bottom - height;
                scrollY = Math.max(0, scrollY);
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
        documentElement: { classList: { add: c => classes.add(c) } },
        addEventListener: (name, handler) => { if (name === "keydown") handlers.push(handler); },
        querySelector: selector => selector === "dialog[open]" && elements.some(el => el.inDialog) ? { querySelectorAll: () => pressable(true) } : null,
        querySelectorAll: selector => selector.startsWith(".") ? elements.filter(el => selector.split(",").some(s => s.trim() === el.is)) : pressable(false),
    };
    Object.assign(globalThis, { document, innerHeight: height, innerWidth: 960, getComputedStyle: el => el.style });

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
