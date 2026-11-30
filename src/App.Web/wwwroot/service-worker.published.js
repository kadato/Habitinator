const CACHE_NAME = 'habitinator-v9';
const FRAMEWORK_CACHE = 'habitinator-framework-v9';
// API responses are authenticated and are not safe to share between accounts in
// one cache. The app's local mirror already covers offline reads.

// The offline shell must be interactive. An anonymous prerender would freeze the
// app on the signed-out landing page and the local board could never render. The
// query flag makes the server render the WASM routes for this one response.
const OFFLINE_SHELL_URL = '/?offlineShell=1';

// Shell assets are always precached for offline rendering.
const SHELL_ASSETS = [
    '/manifest.webmanifest',
    '/favicon.ico',
    '/favicon.png',
    '/favicon.svg',
    '/apple-touch-icon.png',
    '/_content/App.Shared.RCL/css/tokens.css',
    '/_content/App.Shared.RCL/css/typography.css',
    '/_content/App.Shared.RCL/css/app.css',
    '/_content/App.Shared.RCL/css/dialogs.css',
    '/_content/App.Shared.RCL/css/auth-pages.css',
    '/_content/MudBlazor/MudBlazor.min.css',
    '/_content/MudBlazor/MudBlazor.min.js',
    '/_framework/blazor.web.js',
    '/_content/App.Shared.RCL/js/boardLocalStore.js',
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

// Match all wasm, js, and pdb files under the framework directory.
const FRAMEWORK_ASSET_PATTERN = /^\/_framework\/(.+\.(wasm|js|pdb))$/i;
const CONTENT_ASSET_PATTERN = /^\/_content\/(.+\.(wasm|js|css|woff2?))$/i;

globalThis.addEventListener('install', event => {
    event.waitUntil((async () => {
        const cache = await caches.open(CACHE_NAME);
        let discoveredLazyAssets = [];
        try {
            const shell = await fetch(OFFLINE_SHELL_URL, { cache: 'reload' });
            if (shell.ok) {
                discoveredLazyAssets = readLazyAssets(await shell.clone().text());
                await cache.put('/', shell);
            } else {
                console.warn(`Habitinator SW: Failed to precache the offline shell (status: ${shell.status})`);
            }
        } catch (err) {
            console.warn('Habitinator SW: Network error precaching the offline shell:', err);
        }

        await precacheAssets(CACHE_NAME, SHELL_ASSETS);
        const lazyAssets = discoveredLazyAssets.length > 0 ? discoveredLazyAssets : LAZY_ASSETS;
        await precacheAssets(FRAMEWORK_CACHE, lazyAssets);
    })().then(() => globalThis.skipWaiting()));
});

// The shell names the lazy assembly, its debug symbols, and its scoped CSS
// through a meta tag. The server fills in the fingerprinted URLs so the offline
// router asks the cache for the exact files the browser and WebAssembly runtime load.
function readLazyAssets(html) {
    const meta = html.match(/<meta\b[^>]*\bname="habitinator-lazy-assets"[^>]*>/i);
    const content = meta && meta[0].match(/\bcontent="([^"]*)"/i);
    return content
        ? content[1].replace(/&amp;/g, '&').split(/\s+/).filter(Boolean)
        : [];
}

async function precacheAssets(cacheName, urls) {
    const cache = await caches.open(cacheName);
    await Promise.allSettled(
        urls.map(async url => {
            try {
                const response = await fetch(url, { cache: 'reload' });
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

    // Navigation requests are network-first and fall back to the cached shell.
    // The shell boots the Blazor router, which then renders board, statistics,
    // or settings from the local mirror. Deep links work offline this way.
    if (event.request.mode === 'navigate') {
        event.respondWith(
            fetch(event.request).catch(async () => {
                const shell = await caches.match('/');
                if (shell) {
                    return shell;
                }
                return Response.error();
            })
        );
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
        event.waitUntil((async () => {
            try {
                await fetch('/health', { cache: 'no-store' });
            } catch {
                // Wake-up ping is best effort. Clients sync on their own tick.
            }
            const list = await globalThis.clients.matchAll({ includeUncontrolled: true });
            list.forEach(client => {
                try {
                    client.postMessage({ type: 'habitinator-sync' });
                } catch {
                    // A closed client drops the message. The next tick covers it.
                }
            });
        })());
    }
});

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
            const response = await fetch(absolute.href, { cache: 'reload' });
            if (response.ok) {
                await cache.put(absolute.href, response);
            }
        } catch (err) {
            // A failed item is retried by the next boot's warm pass.
        }
    }));
}
