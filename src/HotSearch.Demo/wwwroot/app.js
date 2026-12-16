// The two things that the page needs from the browser and .NET cannot do.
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

    /** Brings an element to the top of the window and moves the focus there. */
    show(element) {
        const still = matchMedia("(prefers-reduced-motion: reduce)").matches;
        element.focus({ preventScroll: true });
        element.scrollIntoView({ behavior: still ? "auto" : "smooth", block: "start" });
    },
};
