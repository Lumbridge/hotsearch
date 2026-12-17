// The things that the pages need from the browser and .NET cannot do.
window.hotsearch = {
    /** Copies a text. Gives false when the browser does not allow it. */
    async copy(text) {
        try {
            await navigator.clipboard.writeText(text);
            return true;
        } catch {
            return false;
        }
    },

    /**
     * Brings an element to the top of the window and moves the focus there. It jumps when asked to or for reduced
     * motion.
     */
    show(element, jump = false) {
        const still = jump || matchMedia("(prefers-reduced-motion: reduce)").matches;
        element.focus({ preventScroll: true });
        element.scrollIntoView({ behavior: still ? "auto" : "smooth", block: "start" });
    },

    /** Brings the element with this id to the top of the window and moves the focus there, if there is one. */
    showId(id, jump = false) {
        const element = document.getElementById(id);
        if (element) {
            this.show(element, jump);
        }
    },

    /** Shows the element with this id and puts the id in the address without loading the page again. */
    goTo(id) {
        history.replaceState(history.state, "", `${location.pathname}${location.search}#${encodeURIComponent(id)}`);
        this.showId(id);
    },

    /** Moves the focus to the element with this id. */
    focus(id) {
        document.getElementById(id)?.focus();
    },

    /** A setting that the tool kept in this browser. Otherwise null. */
    kept(key) {
        try {
            return localStorage.getItem(key);
        } catch {
            return null;
        }
    },

    /** Keeps a setting or forgets it when the value is null. Gives false when the browser refuses. */
    keep(key, value) {
        try {
            if (value === null) {
                localStorage.removeItem(key);
            } else {
                localStorage.setItem(key, value);
            }
            return true;
        } catch {
            return false;
        }
    },

    /**
     * The keys of the tool: / goes to the box, Esc in the box clears it, Ctrl+Enter copies, Alt+1 to Alt+9 picks a
     * meaning. Esc and the meanings press a button of the page. Ctrl+Enter asks the page, which works out what to copy
     * from the text as it is now: the buttons can still be those of the text before.
     */
    keys(page) {
        this.page = page;
        if (this.listening) {
            return;
        }
        this.listening = true;
        document.addEventListener("keydown", e => {
            const box = document.getElementById("text");
            const target = e.target;
            const typing = target instanceof HTMLElement
                && (target.isContentEditable || ["INPUT", "TEXTAREA", "SELECT"].includes(target.tagName));
            const press = selector => {
                const button = document.querySelector(selector);
                if (button) {
                    e.preventDefault();
                    button.click();
                }
            };

            // While an input method composes a word, its keys belong to it.
            if (e.isComposing) {
                return;
            }

            if (e.key === "/" && !typing && !e.ctrlKey && !e.metaKey && !e.altKey && box) {
                e.preventDefault();
                box.focus();
            } else if (e.key === "Escape" && target === box) {
                press("[data-key=clear]");
            } else if (e.key === "Enter" && (e.ctrlKey || e.metaKey) && !e.altKey && this.page) {
                e.preventDefault();
                this.page.invokeMethodAsync("CopyFirstAsync");
            } else if (e.altKey && !e.ctrlKey && !e.metaKey && /^Digit[1-9]$/.test(e.code)) {
                press(`[data-reading="${e.code.slice(5)}"]`);
            }
        });
    },
};
