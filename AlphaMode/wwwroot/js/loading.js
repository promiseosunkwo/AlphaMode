(() => {
    const progress = () => document.getElementById("navigation-progress");
    const navigationTimeout = 15000;
    const submittedForms = new Map();
    let stopTimer;
    let completionVersion = 0;
    let lastUrl = new URL(location.href);

    function setProgress(active) {
        const bar = progress();
        bar?.classList.toggle("is-active", active);
        bar?.setAttribute("aria-hidden", String(!active));
    }

    function stop() {
        completionVersion++;
        clearTimeout(stopTimer);
        setProgress(false);
        lastUrl = new URL(location.href);
    }

    function start() {
        clearTimeout(stopTimer);
        setProgress(true);
        // .NET 8 has no public completion event for a failed enhanced fetch.
        stopTimer = setTimeout(stop, navigationTimeout);
    }

    const sameDocumentPath = (left, right) =>
        left.origin === right.origin && left.pathname === right.pathname && left.search === right.search;

    window.addEventListener("click", event => {
        if (event.defaultPrevented || event.button !== 0 || event.altKey || event.ctrlKey || event.metaKey || event.shiftKey) return;
        const link = event.target instanceof Element && event.target.closest("a[href]");
        if (!link || link.hasAttribute("download")) return;

        const target = link.target || document.querySelector("base[target]")?.target;
        if (target && target.toLowerCase() !== "_self") return;

        const from = new URL(location.href);
        const destination = new URL(link.href, document.baseURI);
        const base = new URL(document.baseURI);
        if (destination.origin !== from.origin || !destination.pathname.startsWith(base.pathname) ||
            sameDocumentPath(from, destination)) return;

        // Blazor cancels the native click and updates history synchronously when it enhances a link.
        // Check after dispatch so a canceled click with no route change stays idle.
        const clickedBeforeCompletion = completionVersion;
        setTimeout(() => {
            if (clickedBeforeCompletion !== completionVersion) return;
            const current = new URL(location.href);
            if (!event.defaultPrevented || (!sameDocumentPath(from, current) && sameDocumentPath(destination, current))) {
                lastUrl = current;
                start();
            }
        }, 0);
    }, { capture: true });

    document.addEventListener("submit", event => {
        const form = event.target;
        if (event.defaultPrevented || !(form instanceof HTMLFormElement) || submittedForms.has(form)) return;
        // A named submitter contributes to the native POST payload and must stay enabled.
        const buttons = [...form.querySelectorAll("[data-loading-submit]:enabled")].filter(button => !button.name);
        if (buttons.length === 0) return;

        submittedForms.set(form, buttons);
        form.classList.add("is-submitting");
        form.setAttribute("aria-busy", "true");
        buttons.forEach(button => button.disabled = true);
    });

    function restoreForms() {
        for (const [form, buttons] of submittedForms) {
            form.classList.remove("is-submitting");
            form.removeAttribute("aria-busy");
            buttons.forEach(button => button.disabled = false);
        }
        submittedForms.clear();
    }

    window.Blazor?.addEventListener("enhancedload", () => {
        stop();
        restoreForms();
    });
    window.addEventListener("pageshow", () => {
        stop();
        restoreForms();
    });
    window.addEventListener("pagehide", stop);
    window.addEventListener("popstate", () => {
        const destination = new URL(location.href);
        if (!sameDocumentPath(lastUrl, destination)) start();
        lastUrl = destination;
    });
})();
