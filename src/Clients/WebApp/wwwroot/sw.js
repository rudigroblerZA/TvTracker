// Service worker for browser push notifications from Social.API.
// Payload: { title, body, link }. Registered as /sw.js?app=<app name>, the title when a payload has none.

const appName = new URL(self.location).searchParams.get("app") || "TV Tracker";

// A new worker takes over at once, and takes over the pages already open: a page can only be sent to a notification's
// link by the worker that controls it.
self.addEventListener("install", () => self.skipWaiting());
self.addEventListener("activate", event => event.waitUntil(self.clients.claim()));

self.addEventListener("push", event => {
    // Something is always shown: a browser takes push away from a site that receives it silently.
    let data = {};
    try { data = event.data?.json() ?? {}; } catch { }
    event.waitUntil(
        self.registration.showNotification(data.title || appName, {
            body: data.body || "",
            icon: "/favicon.png",
            data: { link: data.link || "/" },
            // A newer alert for the same page takes the older one's place, and still makes itself noticed.
            tag: data.link || undefined,
            renotify: !!data.link
        })
    );
});

self.addEventListener("notificationclick", event => {
    event.notification.close();
    event.waitUntil(open(event.notification.data?.link));
});

// Takes a window that is open to the link, or opens one. Only the site's own pages. A browser lets a click bring one
// window to the front, and only in the moment after it, so that comes first and the page loads in view; and only a
// window this worker controls is taken, as it couldn't send another one anywhere.
async function open(link) {
    const url = new URL(link || "/", self.location.origin);
    const target = url.origin === self.location.origin ? url.href : self.location.origin + "/";
    const [page] = await self.clients.matchAll({ type: "window" });
    if (!page) return await self.clients.openWindow(target);
    try {
        await page.focus();
    } catch {
        // Not allowed any more; it is still sent there.
    }
    return await page.navigate(target);
}
