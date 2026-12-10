const CACHE_NAME = 'habitinator-v12';
const FRAMEWORK_CACHE = 'habitinator-framework-v12';
// API responses are authenticated and are not safe to share between accounts in
// one cache. The app's local mirror already covers offline reads.

// The offline shell must be interactive. An anonymous prerender would freeze the
// app on the signed-out landing page and the local board could never render. The
// query flag makes the server render the WASM routes for this one response.
const OFFLINE_SHELL_URL = '/?offlineShell=1';

// Static root assets the HTML shell does not reference with <link> or <script> tags.
const CORE_SHELL_ASSETS = [
    '/manifest.webmanifest',
    '/favicon.ico',
    '/favicon.png',
    '/favicon.svg',
    '/apple-touch-icon.png'
];

// Fallback shell assets used only if fetching /?offlineShell=1 fails during install.
// When the offline shell succeeds, readShellAssets() extracts the exact fingerprinted URLs
// instead of downloading duplicate unfingerprinted copies.
const FALLBACK_SHELL_ASSETS = [
    '/_content/App.Shared.RCL/css/tokens.css',
    '/_content/App.Shared.RCL/css/typography.css',
    '/_content/App.Shared.RCL/css/app.css',
    '/_content/App.Shared.RCL/css/dialogs.css',
    '/_content/App.Shared.RCL/css/auth-pages.css',
    '/_content/MudBlazor/MudBlazor.min.css',
    '/_content/MudBlazor/MudBlazor.min.js',
    '/_framework/blazor.web.js',
    '/_content/App.Shared.RCL/js/boardLocalStore.js',
    '/_content/App.Shared.RCL/js/localFirstWeb.js',
    '/_content/App.Shared.RCL/js/boardVisibility.js',
    '/js/boardHub.js',
    '/lib/microsoft-signalr/signalr.min.js',
    '/_content/App.Shared.RCL/fonts/karla-400.woff2',
    '/_content/App.Shared.RCL/fonts/karla-500.woff2',
    '/_content/App.Shared.RCL/fonts/karla-600.woff2',
    '/_content/App.Shared.RCL/fonts/karla-700.woff2',
    '/_content/App.Shared.RCL/fonts/karla-800.woff2'
];

// The router fetches this assembly on the first Settings, Statistics, or
// Upcoming visit. Precache it with the shell so those routes also open offline
// before the user has visited one of them. The file name comes from the
// BlazorWebAssemblyLazyLoad item in App.Web.Client.csproj.
const LAZY_ASSETS = [
    '/_framework/App.Shared.RCL.Features.wasm'
];

// Match all wasm, js, pdb, dat, and json files under the framework directory.
const FRAMEWORK_ASSET_PATTERN = /^\/_framework\/(.+\.(wasm|js|pdb|dat|json))$/i;
const CONTENT_ASSET_PATTERN = /^\/_content\/(.+\.(wasm|js|css|woff2?))$/i;

globalThis.addEventListener('install', event => {
    event.waitUntil((async () => {
        const cache = await caches.open(CACHE_NAME);
        let discoveredLazyAssets = [];
        let discoveredShellAssets = [];
        try {
            // Omit credentials so the cached shell never contains one account's
            // email, theme, or prerendered board. The client restores identity from
            // its local mirror and the auth provider.
            const shell = await fetch(OFFLINE_SHELL_URL, { cache: 'reload', credentials: 'omit' });
            if (shell.ok) {
                const shellHtml = await shell.clone().text();
                discoveredLazyAssets = readLazyAssets(shellHtml);
                discoveredShellAssets = readShellAssets(shellHtml, discoveredLazyAssets);
                await cache.put('/', shell);
            } else {
                console.warn(`Habitinator SW: Failed to precache the offline shell (status: ${shell.status})`);
            }
        } catch (err) {
            console.warn('Habitinator SW: Network error precaching the offline shell:', err);
        }

        const resolvedShellAssets = discoveredShellAssets.length > 0
            ? discoveredShellAssets
            : FALLBACK_SHELL_ASSETS;
        const shellUrls = [...new Set([...CORE_SHELL_ASSETS, ...resolvedShellAssets])];
        const frameworkAndContentUrls = shellUrls.filter(u => FRAMEWORK_ASSET_PATTERN.test(u) || CONTENT_ASSET_PATTERN.test(u));
        const appShellUrls = shellUrls.filter(u => !FRAMEWORK_ASSET_PATTERN.test(u) && !CONTENT_ASSET_PATTERN.test(u));
        await Promise.all([
            precacheAssets(CACHE_NAME, appShellUrls),
            precacheAssets(FRAMEWORK_CACHE, frameworkAndContentUrls)
        ]);
        const lazyAssets = discoveredLazyAssets.length > 0 ? discoveredLazyAssets : LAZY_ASSETS;
        await precacheAssets(FRAMEWORK_CACHE, lazyAssets);
    })().then(() => globalThis.skipWaiting()));
});

// The shell names the lazy assembly, its debug symbols, and its scoped CSS
// through a meta tag. The server fills in the fingerprinted URLs so the offline
// router asks the cache for the exact files the browser and WebAssembly runtime load.
function readLazyAssets(html) {
    const meta = html.match(/<meta\b[^>]*\bname="habitinator-lazy-assets"[^>]*>/i);
    const content = meta?.[0].match(/\bcontent="([^"]*)"/i);
    return content
        ? content[1].replaceAll('&amp;', '&').split(/\s+/).filter(Boolean)
        : [];
}

function readShellAssets(html, excludedUrls) {
    const excluded = new Set((excludedUrls || []).map(normalizeAssetPath).filter(Boolean));
    const found = new Set();
    const attrPattern = /<(?:link|script)\b[^>]*\b(?:href|src)=["']([^"']+)["'][^>]*>/gi;
    for (const match of html.matchAll(attrPattern)) {
        const normalized = normalizeAssetPath(match[1].replaceAll('&amp;', '&'));
        if (normalized && !normalized.startsWith('/api/') && !excluded.has(normalized)) {
            found.add(normalized);
        }
    }
    const fontUrlPattern = /url\(["']?([^"')]+?\.woff2?)["']?\)/gi;
    for (const match of html.matchAll(fontUrlPattern)) {
        const normalized = normalizeAssetPath(match[1].replaceAll('&amp;', '&'));
        if (normalized && !excluded.has(normalized)) {
            found.add(normalized);
        }
    }
    return [...found];
}

function normalizeAssetPath(raw) {
    if (!raw || raw.startsWith('data:') || raw.startsWith('javascript:') || raw.startsWith('#')) {
        return null;
    }
    try {
        const parsed = new URL(raw, globalThis.location.origin);
        if (parsed.origin !== globalThis.location.origin || parsed.search) {
            return null;
        }
        return parsed.pathname;
    } catch {
        return null;
    }
}

async function precacheAssets(cacheName, urls) {
    const cache = await caches.open(cacheName);
    const cacheMode = cacheName === FRAMEWORK_CACHE ? 'default' : 'reload';
    await Promise.allSettled(
        urls.map(async url => {
            try {
                const response = await fetch(url, { cache: cacheMode });
                if (response.ok) {
                    await cache.put(url, response);
                } else {
                    console.warn(`Habitinator SW: Failed to precache ${url} (status: ${response.status})`);
                }
            } catch (err) {
                console.warn(`Habitinator SW: Network error precaching ${url}:`, err);
            }
        })
    );
}

globalThis.addEventListener('activate', event => {
    event.waitUntil(
        caches.keys().then(cacheNames => {
            return Promise.all(
                cacheNames.map(cacheName => {
                    if (cacheName !== CACHE_NAME && cacheName !== FRAMEWORK_CACHE) {
                        console.log('Habitinator SW: deleting old cache:', cacheName);
                        return caches.delete(cacheName);
                    }
                })
            );
        }).then(() => globalThis.clients.claim())
    );
});

globalThis.addEventListener('fetch', event => {
    if (event.request.method !== 'GET') {
        return;
    }

    const url = new URL(event.request.url);

    // Only cache requests from our origin
    if (url.origin !== globalThis.location.origin) {
        return;
    }

    // API responses are authenticated. Never cache them: one cache keyed only by
    // URL can serve the previous account's board, activity, or auth status to the
    // next user of the same browser. The local mirror is the offline read path.
    if (url.pathname.startsWith('/api/')) {
        return;
    }

    // Framework assets are cache-first because they are immutable and fingerprinted.
    // The runtime scripts are included so an offline boot never depends on the browser
    // HTTP cache, which Development serves with revalidation headers.
    if (FRAMEWORK_ASSET_PATTERN.test(url.pathname) || CONTENT_ASSET_PATTERN.test(url.pathname)) {
        event.respondWith((async () => {
            const cache = await caches.open(FRAMEWORK_CACHE);
            const cached = await cache.match(event.request);
            if (cached) {
                return cached;
            }
            const response = await fetch(event.request);
            if (response?.status === 200) {
                event.waitUntil(cache.put(event.request, response.clone()));
            }
            return response;
        })());
        return;
    }

    // App navigations go to the network first. A cached shell is rendered for an
    // anonymous visitor, so serving it while online leaves the document without the
    // signed-in email and with the language the cache was built in. The WebAssembly
    // client restores both from local state, but the server-rendered document should
    // already be correct. The cached shell stays as the offline fallback.
    if (event.request.mode === 'navigate') {
        const path = url.pathname;
        const isAppRoute = !/\.[a-z0-9]+$/i.test(path);
        if (!isAppRoute) {
            return;
        }

        event.respondWith((async () => {
            try {
                const response = await fetch(event.request);
                if (response?.ok) {
                    return response;
                }

                return (await caches.match('/')) || response;
            } catch {
                const cached = await caches.match('/');
                return cached || Response.error();
            }
        })());
        return;
    }

    // Other assets use cache-first.
    event.respondWith((async () => {
        const cachedResponse = await caches.match(event.request);
        if (cachedResponse) {
            return cachedResponse;
        }

        const networkResponse = await fetch(event.request);
        if (networkResponse?.status === 200 && networkResponse?.type === 'basic') {
            const responseToCache = networkResponse.clone();
            event.waitUntil((async () => {
                const cache = await caches.open(CACHE_NAME);
                await cache.put(event.request, responseToCache);
            })());
        }
        return networkResponse;
    })());
});

globalThis.addEventListener('sync', event => {
    if (event.tag === 'habitinator-sync') {
        event.waitUntil(notifyClientsToSync());
    }
});

// Chrome and Edge also wake installed apps periodically. The same wake-up runs
// the pull and drain path while a client is alive.
globalThis.addEventListener('periodicsync', event => {
    if (event.tag === 'habitinator-sync-periodic') {
        event.waitUntil(notifyClientsToSync());
    }
});

async function notifyClientsToSync() {
    // The service worker cannot run the .NET outbox logic. It wakes every live
    // client, including a hidden tab, so the page drains its local queue.
    const list = await globalThis.clients.matchAll({ includeUncontrolled: true, type: 'window' });
    list.forEach(client => {
        try {
            client.postMessage({ type: 'habitinator-sync' });
        } catch {
            // A closed client drops the message. The next launch covers it.
        }
    });
}

globalThis.addEventListener('message', event => {
    if (event.origin !== globalThis.location.origin) {
        return;
    }
    if (event.data === 'habitinator-skip-waiting') {
        globalThis.skipWaiting();
        return;
    }

    if (event.data?.type === 'habitinator-warm-cache' && Array.isArray(event.data.urls)) {
        event.waitUntil(warmFrameworkCache(event.data.urls));
    }
});

// The page reports the resources its boot used. Fetching them here fills
// the cache with the fingerprinted runtime and assembly files that the shell page
// names. That includes files the browser already served from its HTTP cache.
async function warmFrameworkCache(urls) {
    const cache = await caches.open(FRAMEWORK_CACHE);
    await Promise.allSettled(urls.map(async url => {
        try {
            const absolute = new URL(url, globalThis.location.origin);
            if (absolute.origin !== globalThis.location.origin || absolute.pathname.startsWith('/api/')) {
                return;
            }
            if (await cache.match(absolute.href)) {
                return;
            }
            const response = await fetch(absolute.href);
            if (response.ok) {
                await cache.put(absolute.href, response);
            }
        } catch (err) {
            // A failed item is retried by the next boot's warm pass.
        }
    }));
}
