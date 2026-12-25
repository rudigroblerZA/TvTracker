// The theme picked in Settings ("light" or "dark"; unset follows the device), as data-theme on <html>. Loaded in the
// page head, before the stylesheet, so a saved choice applies before the first paint instead of flashing the other one.
// The choice is also kept in localStorage under the web app's preference key, so the phone gets it early too.
window.tvtrackerTheme = {
    // The theme showing now: the chosen one, else the device's.
    effective: () => document.documentElement.dataset.theme
        || (window.matchMedia("(prefers-color-scheme: dark)").matches ? "dark" : "light"),

    apply: (theme) => {
        const root = document.documentElement;
        if (theme === "light" || theme === "dark") root.dataset.theme = theme;
        else delete root.dataset.theme;
        window.tvtrackerTheme.paintRound(theme);
        try {
            if (theme === "light" || theme === "dark") localStorage.setItem("tvtracker.theme", theme);
            else localStorage.removeItem("tvtracker.theme");
        } catch { }
    },

    // The colour a phone or an installed app gives the bar round the page, as the page's own (app.css's --bg). The web
    // page's head has it for each of the device's themes; a theme picked here goes over both.
    paintRound: (theme) => {
        const colours = { light: "#fafaf9", dark: "#0c0a09" };
        for (const meta of document.querySelectorAll("meta[name=theme-color]"))
            meta.content = colours[theme] ?? colours[meta.media.includes("dark") ? "dark" : "light"];
    }
};

(() => {
    try {
        const theme = localStorage.getItem("tvtracker.theme");
        if (theme === "light" || theme === "dark") {
            document.documentElement.dataset.theme = theme;
            window.tvtrackerTheme.paintRound(theme);
        }
    } catch { }
})();
