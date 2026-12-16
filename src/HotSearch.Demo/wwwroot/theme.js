// Light or dark. A page follows the device until the person presses the switch in the bar, and from then on keeps their
// choice on every page of the site. It runs in the head, so that the page is drawn in its colours from the start.
(() => {
    const key = "hotsearch-theme";
    const root = document.documentElement;
    const device = matchMedia("(prefers-color-scheme: dark)");

    /** The choice that the browser keeps, or null when there is none or the browser keeps nothing. */
    const kept = () => {
        try {
            const theme = localStorage.getItem(key);
            return theme === "light" || theme === "dark" ? theme : null;
        } catch {
            return null;
        }
    };

    let chosen = kept();

    const show = theme => {
        root.dataset.theme = theme;
        document.querySelector(".bar .theme")?.setAttribute("aria-pressed", String(theme === "dark"));
    };

    show(chosen ?? (device.matches ? "dark" : "light"));

    device.addEventListener("change", event => {
        if (!chosen) {
            show(event.matches ? "dark" : "light");
        }
    });

    document.addEventListener("DOMContentLoaded", () => {
        const button = document.querySelector(".bar .theme");
        if (!button) {
            return;
        }

        show(root.dataset.theme);
        button.addEventListener("click", () => {
            chosen = root.dataset.theme === "dark" ? "light" : "dark";
            try {
                localStorage.setItem(key, chosen);
            } catch {
                // A browser that keeps nothing keeps the choice for as long as the page is open.
            }

            show(chosen);
        });
    });
})();
