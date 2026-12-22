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
     * Offers the text of the box with this id. Where the pointer can hover, the focus goes there with the text
     * selected. On a phone it does not: the keyboard stays closed. While the box still holds that text, putting the
     * focus there selects it. Either way the first key replaces it.
     */
    offer(id) {
        const box = document.getElementById(id);
        if (!box) {
            return;
        }

        const sample = box.value;
        const select = () => {
            if (box.value !== sample) {
                box.removeEventListener("focus", select);
                return;
            }

            box.select();
            // A click puts the caret where it ends. This keeps the text selected.
            box.addEventListener("mouseup", e => e.preventDefault(), { once: true });
        };
        box.addEventListener("focus", select);
        box.addEventListener("input", () => box.removeEventListener("focus", select), { once: true });
        if (matchMedia("(hover: hover)").matches) {
            box.focus();
            box.select();
        }
    },

    /**
     * Brings the element with the id viewId to the top of the window when its top is out of view. It jumps for reduced
     * motion. Where the pointer can hover, the focus then goes to the element with the id focusId. On a phone it does
     * not: the keyboard stays closed.
     */
    reveal(viewId, focusId) {
        const view = document.getElementById(viewId);
        const top = view?.getBoundingClientRect().top;
        if (view && (top < 0 || top >= innerHeight)) {
            const still = matchMedia("(prefers-reduced-motion: reduce)").matches;
            view.scrollIntoView({ behavior: still ? "auto" : "smooth", block: "start" });
        }

        if (matchMedia("(hover: hover)").matches) {
            document.getElementById(focusId)?.focus({ preventScroll: true });
        }
    },

    /** Opens the fold with this id and moves the focus to the element with the id focusId in it. */
    open(id, focusId) {
        const fold = document.getElementById(id);
        if (fold) {
            fold.open = true;
            document.getElementById(focusId)?.focus();
        }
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

    /**
     * Lays out BigQuery SQL with sql-formatter, which is loaded the first time it is needed. Only the spaces and the
     * line breaks change. When the formatter cannot load or cannot read the SQL, gives the SQL as it was.
     */
    async formatSql(sql) {
        try {
            sqlFormatterLoad ??= new Promise((resolve, reject) => {
                const script = document.createElement("script");
                script.src = new URL("vendor/sql-formatter-15.10.1.min.js", appScript).href;
                script.onload = resolve;
                script.onerror = reject;
                document.head.append(script);
            });
            await sqlFormatterLoad;
            return sqlFormatter.format(sql, { language: "bigquery", keywordCase: "preserve", tabWidth: 2 });
        } catch {
            sqlFormatterLoad = null;
            return sql;
        }
    },
};

// The grips around the translator. The one under it adds height to the box and the answer. The ones at its sides add
// width, the same on both sides. Each is kept for the next visit. Arrow keys move a grip by 2rem. Home and a
// double-click put it back.
(() => {
    const step = 32;
    const sizes = {
        grow: { key: "hotsearch-grow", property: "--grow", px: 0, max: () => 4000 },
        // No wider than the window leaves room for, as app.css works it out: the page is 68rem at most and 1.5rem is
        // spare on each side.
        widen: {
            key: "hotsearch-widen",
            property: "--widen",
            px: 0,
            max: () => {
                const rem = parseFloat(getComputedStyle(document.documentElement).fontSize);
                return Math.max(0, (innerWidth - 68 * rem) / 2 - 1.5 * rem);
            },
        },
    };

    const set = (size, px) => {
        size.px = Math.max(0, Math.min(Math.round(px), 4000));
        document.documentElement.style.setProperty(size.property, `${size.px}px`);
    };

    const keep = size => window.hotsearch.keep(size.key, size.px > 0 ? String(size.px) : null);

    // A grip and what it changes. A grip on the left grows to the left, so its moves count the other way.
    const gripAt = target => {
        const grip = target instanceof Element ? target.closest(".grow, .widen") : null;
        if (!grip) {
            return null;
        }

        const size = grip.matches(".grow") ? sizes.grow : sizes.widen;
        return { grip, size, sign: grip.matches(".left") ? -1 : 1 };
    };

    for (const size of Object.values(sizes)) {
        set(size, Number(window.hotsearch.kept(size.key)) || 0);
    }

    document.addEventListener("pointerdown", e => {
        const found = gripAt(e.target);
        if (!found || e.button !== 0) {
            return;
        }

        e.preventDefault();
        const { grip, size, sign } = found;
        const across = size === sizes.widen;
        const from = across ? e.clientX : e.clientY;
        const start = size.px;
        const max = size.max();
        grip.setPointerCapture(e.pointerId);
        grip.classList.add("dragging");
        const move = m => set(size, Math.min(max, start + sign * ((across ? m.clientX : m.clientY) - from)));
        const end = () => {
            grip.removeEventListener("pointermove", move);
            grip.classList.remove("dragging");
            keep(size);
        };
        grip.addEventListener("pointermove", move);
        grip.addEventListener("lostpointercapture", end, { once: true });
    });

    document.addEventListener("dblclick", e => {
        const found = gripAt(e.target);
        if (found) {
            set(found.size, 0);
            keep(found.size);
        }
    });

    document.addEventListener("keydown", e => {
        const found = e.target instanceof Element && e.target.matches(".grow, .widen") ? gripAt(e.target) : null;
        if (!found) {
            return;
        }

        const { size, sign } = found;
        const keys = size === sizes.grow
            ? { ArrowDown: step, ArrowUp: -step }
            : { ArrowRight: sign * step, ArrowLeft: -sign * step };
        const next = e.key === "Home" ? 0 : keys[e.key] === undefined ? undefined : size.px + keys[e.key];
        if (next !== undefined) {
            e.preventDefault();
            set(size, Math.min(size.max(), next));
            keep(size);
        }
    });
})();

// The copy buttons of the install commands. Each names the element whose text it copies. When the browser does not allow
// the copy, the text is selected for the person to copy.
document.addEventListener("click", async e => {
    const button = e.target instanceof Element ? e.target.closest("[data-copies]") : null;
    const source = button && document.getElementById(button.dataset.copies);
    if (!source) {
        return;
    }

    const copied = await window.hotsearch.copy(source.textContent);
    if (!copied) {
        getSelection().selectAllChildren(source);
    }

    button.textContent = copied ? "Copied" : "Selected";
    clearTimeout(button.back);
    button.back = setTimeout(() => button.textContent = "Copy", 2000);
});

// Where this file is, so that the formatter is found from any page.
const appScript = document.currentScript.src;
let sqlFormatterLoad = null;
