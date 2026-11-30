using Microsoft.Playwright;

namespace App.Web.E2E;

/// <summary>Shared Playwright setup. Set <c>E2E_BASE_URL</c> to the running web app.</summary>
internal static class WebE2E
{
    private static bool? _isBaseUrlReachable;

    public static string BaseUrl =>
        Environment.GetEnvironmentVariable("E2E_BASE_URL")?.TrimEnd('/')
        ?? "http://127.0.0.1:5050";

    public static async Task EnsureBaseUrlReachableAsync()
    {
        if (_isBaseUrlReachable.HasValue)
        {
            Skip.If(!_isBaseUrlReachable.Value, $"E2E_BASE_URL '{BaseUrl}' is not reachable (cached check).");
            return;
        }

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
        try
        {
            using var res = await client.GetAsync($"{BaseUrl}/health", cts.Token);
            if (res.IsSuccessStatusCode)
            {
                _isBaseUrlReachable = true;
                return;
            }
        }
        catch
        {
            // Fall through to the skip below.
        }

        _isBaseUrlReachable = false;
        Skip.If(true, $"E2E_BASE_URL '{BaseUrl}' is not reachable. Start App.Web before running Playwright tests.");
    }

    /// <summary>Waits until the browser's IndexedDB mirror has board rows to read offline.</summary>
    public static async Task WaitForLocalMirrorAsync(IPage page)
    {
        await page.WaitForFunctionAsync(
            """
            async () => {
              if (!globalThis.habBoardStore) return false;
              try {
                const state = JSON.parse(await globalThis.habBoardStore.load() || '{}');
                return Array.isArray(state.items) && state.items.length > 0;
              } catch (err) {
                return false;
              }
            }
            """,
            null,
            new PageWaitForFunctionOptions { Timeout = 60_000 });
    }

    /// <summary>
    ///     Waits for the board shell and the interactive runtime. The top bar switches from its
    ///     first-paint layout to the hydrated layout, so a click can keep chasing a moving button
    ///     when the runner is slow.
    /// </summary>
    public static async Task WaitForBoardReadyAsync(IPage page)
    {
        await page.WaitForSelectorAsync(
            ".board-shell",
            new PageWaitForSelectorOptions { Timeout = 60_000 });
        await page.WaitForFunctionAsync(
            "() => !!window.HabitinatorKeyboardShortcuts",
            null,
            new PageWaitForFunctionOptions { Timeout = 60_000 });
    }

    /// <summary>Opens the landing page, starts a private demo clone, and waits for the board shell and scripts.</summary>
    public static async Task SignInAsGuestAsync(IPage page)
    {
        await page.GotoAsync(
            $"{BaseUrl}/",
            new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });

        // The demo clone always starts with yesterday's uncompleted dailies, so the retro
        // prompt opens once the first sync lands. Its key carries the guest email, which is
        // unknown before the guest login redirects. Answer "already resolved" for any such
        // key until the app writes the real one, so a slow parallel run cannot leave the
        // dialog over the board.
        await page.AddInitScriptAsync(
            """
            (() => {
              const prefix = 'habitinator.dailyRetro.ymd';
              const original = Storage.prototype.getItem;
              Storage.prototype.getItem = function (key) {
                const value = original.call(this, key);
                if (value || typeof key !== 'string' || !key.startsWith(prefix)) {
                  return value;
                }
                const d = new Date();
                return d.getFullYear() + '-' + String(d.getMonth() + 1).padStart(2, '0') + '-' + String(d.getDate()).padStart(2, '0');
              };
            })();
            """);

        await page.GetByRole(AriaRole.Button, new() { Name = "Try the demo board" })
            .ClickAsync(new LocatorClickOptions { Timeout = 30_000 });
        // A guest sign-in clones the demo board before it redirects. Many classes
        // boot at once, so the clone can take longer than a bare page load.
        await WaitForBoardReadyAsync(page);

        // The demo template has uncompleted dailies from yesterday, so the board
        // offers the retro dialog on the first load. Resolve it before the prompt
        // reads local state, then close one that already opened.
        await page.EvaluateAsync(
            """
            () => {
              const email = document.documentElement.getAttribute('data-user-email') || '';
              if (!email) return;
              const d = new Date();
              const ymd = d.getFullYear() + '-' + String(d.getMonth() + 1).padStart(2, '0') + '-' + String(d.getDate()).padStart(2, '0');
              localStorage.setItem('habitinator.dailyRetro.ymd_' + email, ymd);
            }
            """);

        // Other collections run in parallel and each guest sign-in clones the demo
        // board, so the runtime can boot slowly on a loaded CI runner. Use the same
        // 60s budget as the board data wait below.
        await page.WaitForFunctionAsync(
            "() => !!window.HabitinatorKeyboardShortcuts",
            null,
            new PageWaitForFunctionOptions { Timeout = 60_000 });

        // The demo clone pulls a large board after the runtime boots, and the first run on
        // an empty database also seeds the template. Wait for the sync to settle before a
        // test opens a menu that a re-render can replace. The sync icon is hidden on phones,
        // so the wait must accept an attached but invisible node.
        try
        {
            await page.WaitForSelectorAsync(
                ".sync-state--ok",
                new PageWaitForSelectorOptions { State = WaitForSelectorState.Attached, Timeout = 30_000 });
        }
        catch (TimeoutException)
        {
            // A test that starts offline or paused does not reach the synced state.
        }

        var dialog = page.Locator(".mud-dialog-container .mud-dialog").First;
        try
        {
            await dialog.WaitForAsync(new LocatorWaitForOptions
            {
                State = WaitForSelectorState.Visible,
                Timeout = 1_000
            });
            await page.Keyboard.PressAsync("Escape");
            await dialog.WaitForAsync(new LocatorWaitForOptions
            {
                State = WaitForSelectorState.Hidden,
                Timeout = 5_000
            });
        }
        catch (TimeoutException)
        {
            // No prompt, or a test opens its own dialog next.
        }
    }
}
