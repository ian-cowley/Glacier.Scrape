window.glacierScrape = (() => {
    let shortcutHandler = null;

    function setTheme(theme) {
        const resolved = theme === "light" ? "light" : "dark";
        document.documentElement.setAttribute("data-theme", resolved);
    }

    function setZoom(percent) {
        const clamped = Math.max(75, Math.min(175, Number(percent) || 100));
        document.documentElement.style.zoom = "";
        document.documentElement.style.setProperty("--gs-zoom", (clamped / 100).toString());
    }

    async function copyText(text) {
        if (!text) return false;
        try {
            if (navigator.clipboard && typeof navigator.clipboard.writeText === "function") {
                await navigator.clipboard.writeText(text);
                return true;
            }
        } catch {
            // Fallback for WebView2 focus edge cases
        }

        try {
            const ta = document.createElement("textarea");
            ta.value = text;
            ta.setAttribute("readonly", "");
            ta.style.position = "fixed";
            ta.style.opacity = "0";
            ta.style.left = "-9999px";
            document.body.appendChild(ta);
            ta.select();
            const ok = document.execCommand("copy");
            document.body.removeChild(ta);
            return !!ok;
        } catch {
            return false;
        }
    }

    function registerShortcuts(dotNetRef) {
        unregisterShortcuts();
        shortcutHandler = (e) => {
            if (!dotNetRef) return;
            const activeTag = (document.activeElement && document.activeElement.tagName || "").toLowerCase();
            const isTyping = activeTag === "input" || activeTag === "textarea" || activeTag === "select";

            if (e.key === "F1" || (e.key === "?" && !isTyping) || ((e.ctrlKey || e.metaKey) && e.key === "?")) {
                e.preventDefault();
                dotNetRef.invokeMethodAsync("OnShortcut", "toggle-help");
            } else if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === "l") {
                e.preventDefault();
                dotNetRef.invokeMethodAsync("OnShortcut", "focus-selector");
            } else if (e.key === "Escape") {
                dotNetRef.invokeMethodAsync("OnShortcut", "escape");
            }
        };
        window.addEventListener("keydown", shortcutHandler, true);
    }

    function unregisterShortcuts() {
        if (shortcutHandler) {
            window.removeEventListener("keydown", shortcutHandler, true);
            shortcutHandler = null;
        }
    }

    return {
        setTheme,
        setZoom,
        copyText,
        registerShortcuts,
        unregisterShortcuts
    };
})();
