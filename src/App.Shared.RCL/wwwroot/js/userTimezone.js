// Timezone detection for user local time
globalThis.habitinatorGetUserTimezone = function () {
    try {
        return Intl.DateTimeFormat().resolvedOptions().timeZone || "";
    } catch (e) {
        console.warn("Timezone detection failed, defaulting to empty.", e);
        return "";
    }
};

globalThis.habitinatorGetTimezoneOffsetMinutes = function () {
    try {
        return new Date().getTimezoneOffset();
    } catch (e) {
        console.warn("Timezone offset detection failed, defaulting to 0.", e);
        return 0;
    }
};

globalThis.habitinatorSetTheme = function (theme) {
    try {
        const root = document.documentElement;
        const updateTheme = () => {
            if (theme === "dark") {
                root.classList.add("dark-theme");
                root.classList.remove("light-theme");
                root.style.colorScheme = "dark";
            } else {
                root.classList.add("light-theme");
                root.classList.remove("dark-theme");
                root.style.colorScheme = "light";
            }
            // The cookie is only a render hint for the next server response, so the
            // server can pick the matching MudBlazor palette on the first paint. The
            // saved preference stays in user settings. Skip the write when unchanged
            // to avoid a Set-Cookie header on every page view.
            const current = document.cookie
                .split("; ")
                .find(row => row.startsWith("habitinator_theme="));
            if (current !== "habitinator_theme=" + theme) {
                const secureSuffix = globalThis.location?.protocol === "https:" ? "; Secure" : "";
                document.cookie = "habitinator_theme=" + theme + "; path=/; max-age=31536000; SameSite=Lax" + secureSuffix;
            }
        };

        if (document.startViewTransition && globalThis.matchMedia('(prefers-reduced-motion: no-preference)').matches) {
            const transition = document.startViewTransition(updateTheme);
            // A newer transition can start before this one finishes. Both promises
            // then reject with AbortError, which the browser reports as a page error.
            transition.ready.catch(() => { });
            transition.finished.catch(() => { });
        } else {
            updateTheme();
        }
    } catch (e) {
        console.error(e);
    }
};

