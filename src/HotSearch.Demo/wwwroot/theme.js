// Light or dark. A page is dark until the person turns the switch in the bar. From then on it keeps their choice on
// every page of the site. It runs in the head so that the page is drawn in its colours from the start.
(() => {
    const key = "hotsearch-theme";
    const root = document.documentElement;

    /** The choice that the browser keeps. Null when there is none or the browser keeps nothing. */
    const kept = () => {
        try {
            const theme = localStorage.getItem(key);
            return theme === "light" || theme === "dark" ? theme : null;
        } catch {
            return null;
        }
    };

    let chosen = null;

    const show = theme => {
        root.dataset.theme = theme;
        document.querySelector(".bar .theme")?.setAttribute("aria-pressed", String(theme === "dark"));
    };

    /** Shows the choice that is kept now. Without one the page is dark. */
    const follow = () => {
        chosen = kept() ?? chosen;
        show(chosen ?? "dark");
    };

    follow();

    // A page that the browser brings back from the history shows the choice that is kept now. So does a page that stays
    // open while another page keeps a new choice.
    addEventListener("pageshow", event => {
        if (event.persisted) {
            follow();
        }
    });
    addEventListener("storage", event => {
        if (event.key === key) {
            follow();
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
