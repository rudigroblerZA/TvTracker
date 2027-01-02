// Browser helpers called from WebPlatformServices.
window.tvtracker = {
    timeZone: () => Intl.DateTimeFormat().resolvedOptions().timeZone,

    // Device settings (the spoiler shield, the theme). Storage can be blocked (private windows), which reads as unset.
    getPreference: (key) => {
        try { return localStorage.getItem("tvtracker." + key); } catch { return null; }
    },
    setPreference: (key, value) => {
        try {
            if (value === null) localStorage.removeItem("tvtracker." + key);
            else localStorage.setItem("tvtracker." + key, value);
        } catch { }
    },

    // Something half written, kept while signing in again leaves the page: this tab's only, and gone once taken.
    keepDraft: (key, draft) => {
        try { sessionStorage.setItem("tvtracker.draft." + key, draft); } catch { }
    },
    takeDraft: (key) => {
        try {
            const draft = sessionStorage.getItem("tvtracker.draft." + key);
            sessionStorage.removeItem("tvtracker.draft." + key);
            return draft;
        } catch { return null; }
    },

    // A touch device's share sheet when it has one, else the clipboard. False when neither worked or the sheet was
    // dismissed.
    shareLink: async (title, url) => {
        if (navigator.share && matchMedia("(pointer: coarse)").matches) {
            try { await navigator.share({ title, url }); return true; } catch { return false; }
        }
        try { await navigator.clipboard.writeText(url); return true; } catch { return false; }
    },

    downloadText: (fileName, text) => {
        const blob = new Blob([text], { type: "application/json" });
        const link = document.createElement("a");
        link.href = URL.createObjectURL(blob);
        link.download = fileName;
        document.body.appendChild(link);
        link.click();
        link.remove();
        setTimeout(() => URL.revokeObjectURL(link.href), 1000);
    },

    // Whether push is on here: "unavailable" (the browser has none), "install" (an iPhone or iPad has it once the site is
    // opened from the Home Screen; navigator.standalone is theirs alone, and says whether it was), "blocked" (refused,
    // which only the browser's own settings undo), "on" or "off". A subscription made for another server key counts as
    // off: nothing sent now reaches it.
    pushStatus: async (publicKey) => {
        if (!canPush()) return navigator.standalone === false ? "install" : "unavailable";
        if (Notification.permission === "denied") return "blocked";
        const subscription = await currentSubscription();
        return Notification.permission === "granted" && subscription && isFor(subscription, publicKey) ? "on" : "off";
    },

    // Asks for permission, registers the service worker and subscribes to push.
    // Returns { endpoint, p256dh, auth } or null if push isn't available or was refused.
    subscribePush: async (publicKey, appName) => {
        if (!canPush() || await Notification.requestPermission() !== "granted") return null;

        await navigator.serviceWorker.register("/sw.js?app=" + encodeURIComponent(appName));
        const registration = await navigator.serviceWorker.ready;

        let subscription = await registration.pushManager.getSubscription();
        if (subscription && !isFor(subscription, publicKey)) {
            await subscription.unsubscribe();
            subscription = null;
        }
        try {
            subscription ??= await registration.pushManager.subscribe({
                userVisibleOnly: true,
                applicationServerKey: urlBase64ToUint8Array(publicKey)
            });
        } catch (error) {
            // The browser's push service can't be reached, or the browser has it switched off (Brave, unless allowed).
            console.warn("Push couldn't be turned on", error);
            return null;
        }

        return asDevice(subscription);
    },

    // The subscription as subscribePush returns it, when push is on here; null otherwise. Asks nothing.
    pushSubscription: async (publicKey) => {
        if (await window.tvtracker.pushStatus(publicKey) !== "on") return null;
        return asDevice(await currentSubscription());
    },

    // Signing out: what is sent to the subscription from now on goes nowhere, and what is already showing is closed.
    unsubscribePush: async () => {
        const registration = canPush() ? await navigator.serviceWorker.getRegistration("/") : null;
        if (!registration) return;
        await (await registration.pushManager.getSubscription())?.unsubscribe();
        for (const shown of await registration.getNotifications()) shown.close();
    }
};

function canPush() {
    return "serviceWorker" in navigator && "PushManager" in window && "Notification" in window;
}

// A subscription as Social.API registers it (BrowserPush's BrowserSubscription).
function asDevice(subscription) {
    const { endpoint, keys } = subscription.toJSON();
    return { endpoint, p256dh: keys.p256dh, auth: keys.auth };
}

async function currentSubscription() {
    const registration = await navigator.serviceWorker.getRegistration("/");
    return registration ? await registration.pushManager.getSubscription() : null;
}

function isFor(subscription, publicKey) {
    const made = subscription.options?.applicationServerKey;
    if (!made) return true; // The browser doesn't say.
    const wanted = urlBase64ToUint8Array(publicKey);
    const bytes = new Uint8Array(made);
    return bytes.length === wanted.length && bytes.every((b, i) => b === wanted[i]);
}

function urlBase64ToUint8Array(base64) {
    const padding = "=".repeat((4 - (base64.length % 4)) % 4);
    const raw = atob((base64 + padding).replace(/-/g, "+").replace(/_/g, "/"));
    return Uint8Array.from([...raw].map(c => c.charCodeAt(0)));
}
