// The TV remote (src/Clients/TvTracker.UI/wwwroot/tv.js): where each arrow takes the focus, and when it is left to
// the page or to the field. Run with `node --test tests/TvRemote/tv.test.mjs`; page.mjs is the page it runs against.

import { test } from "node:test";
import assert from "node:assert/strict";
import { page } from "./page.mjs";

test("starting marks the page as a TV's, and listens once however often it is started", async () => {
    const tv = await page([{ id: "a", x: 0, y: 100 }]);

    tv.script.start();

    assert.ok(tv.classes.has("tv"));
    assert.equal(tv.handlers.length, 1);
});

test("with nothing focused, the first press goes to the first thing on screen in the page, not the header", async () => {
    const tv = await page([
        { id: "home", x: 0, y: 10, within: [".app-header"], fixed: true },
        { id: "first", x: 0, y: 100 },
        { id: "second", x: 0, y: 200 },
    ]);

    assert.ok(tv.press("ArrowDown"));

    assert.equal(tv.focused, "first");
});

test("with nothing focused on a scrolled page, the first press goes to the first thing in view", async () => {
    const tv = await page([
        { id: "scrolled-past", x: 0, y: 100 },
        { id: "in-view", x: 0, y: 700 },
        { id: "next-in-view", x: 0, y: 800 },
    ]);
    tv.scrollTo(650);

    tv.press("ArrowDown");

    assert.equal(tv.focused, "in-view");
});

test("with nothing wholly in view, the first press goes to the first thing there is", async () => {
    const tv = await page([{ id: "taller-than-the-screen", x: 0, y: 0, h: 800 }]);

    assert.ok(tv.press("ArrowDown"));

    assert.equal(tv.focused, "taller-than-the-screen");
});

test("down and up go along a column, left and right along a row", async () => {
    const tv = await page([
        { id: "a1", x: 0, y: 100 }, { id: "b1", x: 200, y: 100 },
        { id: "a2", x: 0, y: 200 }, { id: "b2", x: 200, y: 200 },
    ]);
    tv.focus("a1");

    tv.press("ArrowDown");
    assert.equal(tv.focused, "a2");
    tv.press("ArrowRight");
    assert.equal(tv.focused, "b2");
    tv.press("ArrowUp");
    assert.equal(tv.focused, "b1");
    tv.press("ArrowLeft");
    assert.equal(tv.focused, "a1");
});

test("going down, the thing straight below wins over a nearer one that is off to the side", async () => {
    const tv = await page([
        { id: "from", x: 0, y: 100 },
        { id: "askew", x: 400, y: 150 },
        { id: "below", x: 0, y: 500 },
        { id: "under-askew", x: 400, y: 540 },
    ]);
    tv.focus("from");

    tv.press("ArrowDown");

    assert.equal(tv.focused, "below");
});

test("sideways stays in the row: with nothing beside it, the key is left to the page", async () => {
    const tv = await page([
        { id: "from", x: 0, y: 100 },
        { id: "lower-right", x: 300, y: 300 },
        { id: "below", x: 0, y: 300 },
    ]);
    tv.focus("from");

    assert.equal(tv.press("ArrowRight"), false);

    assert.equal(tv.focused, "from");
});

test("a link that wraps is placed by its lines, so what shares its first line can be reached", async () => {
    // "wrapped" starts after "name" on the first line and runs on to a second: the box round both lines covers "name".
    const tv = await page([
        { id: "name", x: 0, y: 100, w: 120, h: 20 },
        { id: "wrapped", x: 0, y: 100, w: 300, h: 44, lines: [[130, 100, 170, 20], [0, 124, 90, 20]] },
    ]);
    tv.focus("wrapped");

    tv.press("ArrowLeft");
    assert.equal(tv.focused, "name");
    tv.press("ArrowRight");
    assert.equal(tv.focused, "wrapped");
});

test("a move on from a wrapped link starts at its last line, and a move back at its first", async () => {
    // The first line is on the right (after a name), the last on the left.
    const tv = await page([
        { id: "over-the-last-line", x: 0, y: 40, w: 90 },
        { id: "over-the-first-line", x: 150, y: 40, w: 150 },
        { id: "wrapped", x: 0, y: 100, w: 300, h: 44, lines: [[130, 100, 170, 20], [0, 124, 90, 20]] },
        { id: "under-the-last-line", x: 0, y: 200, w: 90 },
        { id: "under-the-first-line", x: 150, y: 200, w: 150 },
    ]);

    tv.focus("wrapped");
    tv.press("ArrowDown");
    assert.equal(tv.focused, "under-the-last-line");

    tv.focus("wrapped");
    tv.press("ArrowUp");
    assert.equal(tv.focused, "over-the-first-line");
});

test("what a closed section holds is passed over, and so is anything hidden or see-through", async () => {
    const tv = await page([
        { id: "from", x: 0, y: 100 },
        { id: "in-closed-details", x: 0, y: 150, closed: true },
        { id: "invisible", x: 0, y: 200, hidden: true },
        { id: "see-through", x: 0, y: 250, opacity: "0" },
        { id: "disabled", x: 0, y: 300, tag: "button", disabled: true },
        { id: "next", x: 0, y: 350 },
    ]);
    tv.focus("from");

    tv.press("ArrowDown");

    assert.equal(tv.focused, "next");
});

test("a button alone at the far end of a row is stopped at on the way past, and the next press goes on", async () => {
    // Nothing's nearest thing is "remove": the left column's links are each other's, up and down.
    const tv = await page([
        { id: "one", x: 0, y: 100 },
        { id: "remove", x: 800, y: 200, tag: "button" },
        { id: "two", x: 0, y: 300 },
    ]);
    tv.focus("one");

    tv.press("ArrowDown");
    assert.equal(tv.focused, "remove");
    tv.press("ArrowDown");
    assert.equal(tv.focused, "two");
});

test("a button alone at the end of the page's last row is reached too", async () => {
    const tv = await page([
        { id: "one", x: 0, y: 100 },
        { id: "two", x: 0, y: 200 },
        { id: "remove", x: 800, y: 300, tag: "button" },
    ]);
    tv.focus("one");

    tv.press("ArrowDown");
    tv.press("ArrowDown");

    assert.equal(tv.focused, "remove");
});

test("a stop is made only at what is nearer than where the press is headed", async () => {
    // Nothing's nearest thing is "remove", and it is further down than "two".
    const tv = await page([
        { id: "one", x: 0, y: 100 },
        { id: "two", x: 0, y: 300 },
        { id: "remove", x: 800, y: 400, tag: "button" },
        { id: "three", x: 0, y: 500 },
    ]);
    tv.focus("one");

    tv.press("ArrowDown");
    assert.equal(tv.focused, "two");
    tv.press("ArrowDown");
    assert.equal(tv.focused, "remove");
    tv.press("ArrowDown");
    assert.equal(tv.focused, "three");
});

test("of two things to stop at, the nearer is stopped at first", async () => {
    const tv = await page([
        { id: "one", x: 0, y: 100 },
        { id: "nearer", x: 800, y: 200, tag: "button" },
        { id: "further", x: 400, y: 300, tag: "button" },
        { id: "two", x: 0, y: 400 },
    ]);
    tv.focus("one");

    tv.press("ArrowDown");

    assert.equal(tv.focused, "nearer");
});

test("going on from a stop ends where the press was headed, though something else is nearer the stop", async () => {
    const tv = await page([
        { id: "one", x: 0, y: 100 },
        { id: "remove", x: 800, y: 200, tag: "button" },
        { id: "under-remove", x: 800, y: 260, tag: "button" },
        { id: "two", x: 0, y: 400 },
    ]);
    tv.focus("one");

    tv.press("ArrowDown");
    assert.equal(tv.focused, "remove");
    tv.press("ArrowDown");
    assert.equal(tv.focused, "two");
});

test("turning another way at a stop goes by what is nearest, not on to where the press was headed", async () => {
    const tv = await page([
        { id: "one", x: 0, y: 100 },
        { id: "remove", x: 800, y: 200, tag: "button" },
        { id: "two", x: 0, y: 300 },
    ]);
    tv.focus("one");

    tv.press("ArrowDown");
    assert.equal(tv.focused, "remove");
    tv.press("ArrowUp");
    assert.equal(tv.focused, "one");
});

test("a stop on the way past isn't made at something the arrows reach anyway", async () => {
    // "aside" is lower than "one" and nearer than "two", but Right gets to it: Down has no call to stop there.
    const tv = await page([
        { id: "one", x: 0, y: 100 },
        { id: "aside", x: 300, y: 150 },
        { id: "two", x: 0, y: 300 },
    ]);
    tv.focus("one");

    tv.press("ArrowDown");

    assert.equal(tv.focused, "two");
});

test("going on from a stop finds where it was headed afresh, the page having scrolled", async () => {
    const tv = await page([
        { id: "one", x: 0, y: 100 },
        { id: "remove", x: 800, y: 500, tag: "button" },
        // Where "two" was before that scroll is far enough down the screen to be left to the page.
        { id: "two", x: 0, y: 700 },
    ]);
    tv.focus("one");

    tv.press("ArrowDown");
    assert.equal(tv.focused, "remove");
    assert.ok(tv.scrollY > 0, "the stop was scrolled to");
    assert.ok(tv.press("ArrowDown"));
    assert.equal(tv.focused, "two");
});

test("up the page goes to the page's own links before the pinned header, which is reached from the top", async () => {
    // The header's link is straight above "right"; the page's links are off to the left.
    const tv = await page([
        { id: "header", x: 700, y: 10, within: [".app-header"], fixed: true },
        { id: "top", x: 0, y: 150 },
        { id: "middle", x: 0, y: 250 },
        { id: "right", x: 700, y: 350, tag: "button" },
    ]);
    tv.focus("right");

    tv.press("ArrowUp");
    assert.equal(tv.focused, "middle");
    tv.press("ArrowUp");
    assert.equal(tv.focused, "top");
    tv.press("ArrowUp");
    assert.equal(tv.focused, "header");
});

test("a bar pinned to the foot of the screen is gone to only when the page has nothing further down", async () => {
    const tv = await page([
        { id: "card", x: 0, y: 100 },
        { id: "answer", x: 0, y: 480, tag: "button", within: [".match-answer"], fixed: true },
        { id: "next-row", x: 300, y: 600 },
    ]);
    tv.focus("card");

    tv.press("ArrowDown");
    assert.equal(tv.focused, "next-row");
    tv.press("ArrowDown");
    assert.equal(tv.focused, "answer");
});

test("from a pinned bar the arrows go by nearness alone, another pinned bar included", async () => {
    // The answer bar's button is straight below the header's link; the page's link is off to the left, under "home".
    const tv = await page([
        { id: "home", x: 0, y: 10, within: [".app-header"], fixed: true },
        { id: "header", x: 700, y: 10, within: [".app-header"], fixed: true },
        { id: "in-the-page", x: 0, y: 150 },
        { id: "answer", x: 700, y: 480, tag: "button", within: [".match-answer"], fixed: true },
    ]);

    tv.focus("header");
    tv.press("ArrowDown");
    assert.equal(tv.focused, "answer");

    tv.press("ArrowUp");
    assert.equal(tv.focused, "header");
});

test("a long stretch of reading is scrolled through: the key is left to the page until the next thing is near", async () => {
    const tv = await page([
        { id: "from", x: 0, y: 100 },
        { id: "far", x: 0, y: 1500 },
    ]);
    tv.focus("from");

    assert.equal(tv.press("ArrowDown"), false, "more than a screen and a quarter away");
    assert.equal(tv.focused, "from");

    tv.scrollTo(900);
    assert.ok(tv.press("ArrowDown"));
    assert.equal(tv.focused, "far");
});

test("what is moved to is brought into view", async () => {
    const tv = await page([
        { id: "from", x: 0, y: 100 },
        { id: "below-the-fold", x: 0, y: 600 },
    ]);
    tv.focus("from");

    tv.press("ArrowDown");

    assert.equal(tv.focused, "below-the-fold");
    assert.ok(tv.scrollY > 60, `scrolled ${tv.scrollY}`);
});

test("a text field keeps left and right for its caret until the end of the text, and gives up and down", async () => {
    const tv = await page([
        { id: "above", x: 0, y: 40 },
        { id: "name", x: 0, y: 100, tag: "input", type: "text", value: "Maria", caret: 2 },
        { id: "save", x: 200, y: 100, tag: "button" },
    ]);
    tv.focus("name");

    assert.equal(tv.press("ArrowRight"), false, "mid-text, the arrow is the caret's");
    assert.equal(tv.focused, "name");

    tv.find("name").selectionStart = tv.find("name").selectionEnd = 5;
    assert.ok(tv.press("ArrowRight"));
    assert.equal(tv.focused, "save");

    tv.focus("name");
    assert.ok(tv.press("ArrowUp"));
    assert.equal(tv.focused, "above");
});

test("a text area keeps up and down too, until its caret is at an end", async () => {
    const tv = await page([
        { id: "above", x: 0, y: 40 },
        { id: "comment", x: 0, y: 100, h: 80, tag: "textarea", value: "two\nlines", caret: 5 },
    ]);
    tv.focus("comment");

    assert.equal(tv.press("ArrowUp"), false);
    assert.equal(tv.focused, "comment");

    tv.find("comment").selectionStart = tv.find("comment").selectionEnd = 0;
    assert.ok(tv.press("ArrowUp"));
    assert.equal(tv.focused, "above");
});

test("a slider keeps left and right for its value, and gives up and down", async () => {
    const tv = await page([
        { id: "volume", x: 0, y: 100, tag: "input", type: "range" },
        { id: "beside", x: 200, y: 100 },
        { id: "below", x: 0, y: 200 },
    ]);
    tv.focus("volume");

    assert.equal(tv.press("ArrowRight"), false);
    assert.equal(tv.focused, "volume");
    assert.ok(tv.press("ArrowDown"));
    assert.equal(tv.focused, "below");
});

test("OK ticks a tick box, and is left alone on anything else", async () => {
    const tv = await page([
        { id: "watched", x: 0, y: 100, tag: "input", type: "checkbox" },
        { id: "link", x: 0, y: 200 },
    ]);
    tv.focus("watched");

    assert.ok(tv.press("Enter"));
    assert.equal(tv.find("watched").clicks, 1);

    tv.focus("link");
    assert.equal(tv.press("Enter"), false, "the browser follows a link itself");
    assert.equal(tv.find("link").clicks, 0);
});

test("a file picker hidden behind its label is where the label is", async () => {
    const tv = await page([
        { id: "remove", x: 300, y: 100, tag: "button" },
        { id: "upload-label", x: 0, y: 100, w: 150, tag: "label", press: false },
        { id: "upload", x: 0, y: 100, w: 1, h: 1, opacity: "0", tag: "input", type: "file", label: "upload-label" },
    ]);
    tv.focus("remove");

    tv.press("ArrowLeft");

    assert.equal(tv.focused, "upload");
});

test("a field that can't take the focus isn't placed by its label", async () => {
    const tv = await page([
        { id: "remove", x: 300, y: 100, tag: "button" },
        { id: "label", x: 0, y: 100, w: 150, tag: "label", press: false },
        { id: "not-there", x: 0, y: 100, unrendered: true, tag: "input", type: "file", label: "label" },
        { id: "hidden-label", x: 0, y: 100, w: 150, tag: "label", press: false },
        { id: "hidden-picker", x: 0, y: 100, w: 1, h: 1, hidden: true, tag: "input", type: "file", label: "hidden-label" },
        { id: "tick-label", x: 0, y: 100, w: 150, tag: "label", press: false },
        { id: "see-through-tick", x: 0, y: 100, w: 1, h: 1, opacity: "0", tag: "input", type: "checkbox", label: "tick-label" },
    ]);
    tv.focus("remove");

    assert.equal(tv.press("ArrowLeft"), false);

    assert.equal(tv.focused, "remove");
});

test("an open dialog keeps the focus inside it", async () => {
    const tv = await page([
        { id: "behind", x: 0, y: 100 },
        { id: "cancel", x: 0, y: 200, tag: "button", inDialog: true },
        { id: "confirm", x: 200, y: 200, tag: "button", inDialog: true },
        { id: "behind-too", x: 0, y: 300 },
    ]);
    tv.focus("cancel");

    assert.equal(tv.press("ArrowUp"), false);
    assert.equal(tv.press("ArrowDown"), false);
    assert.equal(tv.focused, "cancel");
    tv.press("ArrowRight");
    assert.equal(tv.focused, "confirm");
});

test("a key held with Ctrl, Alt or the like, or one something else has taken, is not the remote's", async () => {
    const tv = await page([{ id: "a", x: 0, y: 100 }, { id: "b", x: 0, y: 200 }]);
    tv.focus("a");

    tv.press("ArrowDown", { ctrlKey: true });
    tv.press("ArrowDown", { altKey: true });
    tv.press("ArrowDown", { metaKey: true });
    tv.press("ArrowDown", { defaultPrevented: true });
    tv.press("a");

    assert.equal(tv.focused, "a");
});

// A header over the top of the page, `h` tall, with a link in it.
const header = h => [
    { id: "header", is: ".app-header", press: false, fixed: true, within: [".app-header"], x: 0, y: 0, w: 960, h },
    { id: "home", fixed: true, within: [".app-header"], x: 0, y: 10 },
];
const onScreen = (tv, id) => tv.find(id).getBoundingClientRect();

for (const h of [60, 104, 160]) {
    test(`going up and down, a poster is never left under a header ${h} tall`, async () => {
        const posters = [0, 1, 2, 3, 4, 5].map(i => ({ id: `p${i}`, x: 0, y: 200 + i * 340, w: 160, h: 320 }));
        const tv = await page([...header(h), ...posters]);
        tv.focus("p0");

        for (const key of [...Array(5).fill("ArrowDown"), ...Array(5).fill("ArrowUp")]) {
            tv.press(key);
            const { top, bottom } = onScreen(tv, tv.focused);
            assert.ok(top > h && bottom < 540, `${tv.focused} is at ${top} to ${bottom}`);
        }
        assert.equal(tv.focused, "p0");
    });
}

test("what is taller than the room under the header is shown from its top", async () => {
    const tv = await page([...header(100), { id: "above", x: 0, y: 200 }, { id: "tall", x: 0, y: 500, h: 700 }]);
    tv.focus("above");

    tv.press("ArrowDown");

    assert.equal(tv.focused, "tall");
    assert.equal(onScreen(tv, "tall").top, 120);
});

test("what is pinned at the foot of the screen doesn't cover what has the focus either", async () => {
    const tv = await page([
        { id: "bar", is: ".match-answer", press: false, fixed: true, x: 0, y: 440, w: 960, h: 100 },
        { id: "one", x: 0, y: 300 },
        { id: "two", x: 0, y: 430 },
    ]);
    tv.focus("one");

    tv.press("ArrowDown");

    assert.equal(tv.focused, "two");
    assert.ok(onScreen(tv, "two").bottom < 440);
});

test("what is in the clear isn't scrolled to, nor is what is in a dialog over the header", async () => {
    const clear = await page([...header(60), { id: "a", x: 0, y: 200 }, { id: "b", x: 0, y: 300 }]);
    clear.focus("a");
    clear.press("ArrowDown");
    assert.equal(clear.scrollY, 0);

    const dialog = await page([...header(160), { id: "c", x: 0, y: 200, inDialog: true }, { id: "d", x: 0, y: 100, inDialog: true }]);
    dialog.scrollTo(50);
    dialog.focus("c");
    dialog.press("ArrowUp");
    assert.equal(dialog.focused, "d");
    assert.equal(dialog.scrollY, 50);
});

test("scrolling to a thing leaves its own style as it was", async () => {
    const tv = await page([...header(60), { id: "a", x: 0, y: 200 }, { id: "b", x: 0, y: 900 }]);
    tv.focus("a");
    tv.scrollTo(400);

    tv.press("ArrowDown");

    assert.equal(tv.focused, "b");
    assert.equal(tv.find("b").style.scrollMarginTop, "");
});
