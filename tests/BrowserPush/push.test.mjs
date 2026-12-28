// The browser's side of push, against stand-ins for the browser: the page's script (tvtracker.js) and the service
// worker (sw.js). Run with: node --test tests/BrowserPush/push.test.mjs
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

const source = name => readFileSync(new URL(`../../src/Clients/WebApp/wwwroot/${name}`, import.meta.url), "utf8");
const key = fill => Buffer.alloc(65, fill);
const text = bytes => bytes.toString("base64url");

// A page whose browser has the subscription given (made for `madeFor`), or none.
function page({ permission = "default", answers = "granted", madeFor = null, push = true, fails = false, standalone } = {}) {
    const did = [];
    let subscription = madeFor && subscribed(madeFor);
    function subscribed(bytes) {
        return {
            options: { applicationServerKey: Uint8Array.from(bytes).buffer },
            unsubscribe: async () => { did.push("unsubscribe"); subscription = null; return true; },
            toJSON: () => ({ endpoint: "https://push.test/1", keys: { p256dh: "p", auth: "a" } })
        };
    }
    const registration = {
        pushManager: {
            getSubscription: async () => subscription,
            subscribe: async options => {
                if (fails) throw new Error("push service error");
                did.push("subscribe");
                return subscription = subscribed(options.applicationServerKey);
            }
        },
        getNotifications: async () => [{ close: () => did.push("close") }]
    };
    const Notification = { permission, requestPermission: async () => Notification.permission = answers };
    const window = { Notification, ...(push ? { PushManager: class { } } : {}) };
    const navigator = {
        standalone,
        serviceWorker: {
            register: async url => { did.push(`register ${url}`); return registration; },
            ready: Promise.resolve(registration),
            getRegistration: async () => registration
        }
    };
    vm.runInNewContext(source("js/tvtracker.js"), { window, navigator, Notification, atob, Uint8Array, console: { warn() { } } });
    return { tvtracker: window.tvtracker, did };
}

test("push is on, off, blocked or not there", async () => {
    const status = options => page(options).tvtracker.pushStatus(text(key(4)));
    assert.equal(await status({ push: false }), "unavailable");
    // An iPhone in the browser, then from the Home Screen on an iOS too old for push.
    assert.equal(await status({ push: false, standalone: false }), "install");
    assert.equal(await status({ push: false, standalone: true }), "unavailable");
    assert.equal(await status({ permission: "denied" }), "blocked");
    assert.equal(await status({ permission: "granted" }), "off");
    assert.equal(await status({ permission: "granted", madeFor: key(4) }), "on");
});

test("a subscription made for another server key is off, and is made again when turned on", async () => {
    const { tvtracker, did } = page({ permission: "granted", madeFor: key(5) });
    assert.equal(await tvtracker.pushStatus(text(key(4))), "off");

    const made = await tvtracker.subscribePush(text(key(4)), "Couch Club");

    assert.deepEqual({ ...made }, { endpoint: "https://push.test/1", p256dh: "p", auth: "a" });
    assert.deepEqual(did, ["register /sw.js?app=Couch%20Club", "unsubscribe", "subscribe"]);
    assert.equal(await tvtracker.pushStatus(text(key(4))), "on");
});

test("a subscription that is still good is kept", async () => {
    const { tvtracker, did } = page({ permission: "granted", madeFor: key(4) });
    assert.ok(await tvtracker.subscribePush(text(key(4)), "TV"));
    assert.deepEqual(did, ["register /sw.js?app=TV"]);
});

test("refused, or with no push service to be had, there is no subscription", async () => {
    assert.equal(await page({ answers: "denied" }).tvtracker.subscribePush(text(key(4)), "TV"), null);
    assert.equal(await page({ fails: true }).tvtracker.subscribePush(text(key(4)), "TV"), null);
});

test("the subscription is told again only where push is on, and nothing is asked", async () => {
    const told = async options => {
        const { tvtracker, did } = page(options);
        const subscription = await tvtracker.pushSubscription(text(key(4)));
        assert.deepEqual(did, []);
        return subscription && { ...subscription };
    };
    assert.deepEqual(await told({ permission: "granted", madeFor: key(4) }), { endpoint: "https://push.test/1", p256dh: "p", auth: "a" });
    assert.equal(await told({ permission: "granted", madeFor: key(5) }), null);
    assert.equal(await told({ permission: "granted" }), null);
    assert.equal(await told({ permission: "default" }), null);
    assert.equal(await told({ push: false }), null);
});

test("signing out ends the subscription and closes what is showing", async () => {
    const { tvtracker, did } = page({ permission: "granted", madeFor: key(4) });
    await tvtracker.unsubscribePush();
    assert.deepEqual(did, ["unsubscribe", "close"]);
});

// The service worker, with the windows given; fire(type, event) waits for what the handler waits for.
function worker(windows = []) {
    const did = [], handlers = {};
    const self = {
        location: { href: "https://tv.test/sw.js?app=Couch%20Club", origin: "https://tv.test", toString() { return this.href; } },
        addEventListener: (type, handler) => handlers[type] = handler,
        skipWaiting: () => did.push("skipWaiting"),
        registration: { showNotification: async (title, options) => did.push({ title, ...options }) },
        clients: {
            claim: async () => did.push("claim"),
            // As a browser has it: windows this worker doesn't control are only listed when asked for.
            matchAll: async ({ includeUncontrolled = false } = {}) => windows.filter(w => w.controlled || includeUncontrolled).map(w => ({
                focus: async () => {
                    if (w.late) throw new TypeError("not allowed to focus a window");
                    did.push("focus");
                },
                navigate: async url => {
                    if (!w.controlled) throw new TypeError("not controlled");
                    did.push(`navigate ${url}`);
                }
            })),
            openWindow: async url => did.push(`open ${url}`)
        }
    };
    vm.runInNewContext(source("sw.js"), { self, URL });
    return {
        did,
        fire: async (type, event = {}) => {
            let waited;
            handlers[type]({ ...event, waitUntil: promise => waited = promise });
            await waited;
        }
    };
}

const click = link => ({ notification: { data: { link }, close() { } } });

test("a push shows its title and body, and something even when it can't be read", async () => {
    const { did, fire } = worker();
    await fire("push", { data: { json: () => ({ title: "Harbor", body: "S1E2 is out", link: "/shows/1" }) } });
    await fire("push", { data: { json: () => { throw new SyntaxError(); } } });
    await fire("push", { data: null });
    assert.deepEqual(did.map(n => [n.title, n.body, n.tag, n.renotify]),
        [["Harbor", "S1E2 is out", "/shows/1", true], ["Couch Club", "", undefined, false], ["Couch Club", "", undefined, false]]);
});

test("a click takes the open page to the link", async () => {
    // In front first: a slow page would use up the moment in which the click allows it.
    const { did, fire } = worker([{ controlled: true }]);
    await fire("notificationclick", click("/shows/1"));
    assert.deepEqual(did, ["focus", "navigate https://tv.test/shows/1"]);

    const late = worker([{ controlled: true, late: true }]);
    await late.fire("notificationclick", click("/shows/1"));
    assert.deepEqual(late.did, ["navigate https://tv.test/shows/1"]);
});

test("a click opens a window when none is open, or the one that is can't be sent there", async () => {
    for (const windows of [[], [{ controlled: false }]]) {
        const { did, fire } = worker(windows);
        await fire("notificationclick", click("/shows/1"));
        assert.deepEqual(did, ["open https://tv.test/shows/1"]);
    }
});

test("a link to another site opens the site itself", async () => {
    const { did, fire } = worker();
    await fire("notificationclick", click("//elsewhere.test/x"));
    assert.deepEqual(did, ["open https://tv.test/"]);
});

test("a new worker takes over the pages that are open", async () => {
    const { did, fire } = worker();
    await fire("install");
    await fire("activate");
    assert.deepEqual(did, ["skipWaiting", "claim"]);
});
