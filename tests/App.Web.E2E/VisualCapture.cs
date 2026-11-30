using Microsoft.Playwright;

namespace App.Web.E2E;

/// <summary>Shared capture and mask helpers for the visual comparison tests.</summary>
internal static class VisualCapture
{
    /// <summary>
    ///     Chrome that depends on the host or the session, not the layout: the signed-in
    ///     email, the sync state, and a running timer.
    /// </summary>
    public static IReadOnlyList<ILocator> ChromeMasks(IPage page) =>
    [
        page.Locator(".app-header-username-btn"),
        page.Locator(".app-header-profile-btn"),
        page.Locator(".sync-indicator-wrap"),
        page.Locator(".global-timer-chip")
    ];

    public static async Task ComparePageAsync(
        IPage page,
        string name,
        string theme,
        IReadOnlyList<ILocator>? masks = null)
    {
        // The PWA update banner only exists when a published worker takes control.
        // Hiding it keeps the baseline identical with and without the worker.
        await HideAsync(page, "hab-visual-hide-update-banner", "#habitinator-update-banner");

        var bytes = await page.ScreenshotAsync(new PageScreenshotOptions
        {
            Animations = ScreenshotAnimations.Disabled,
            Caret = ScreenshotCaret.Hide,
            Mask = masks ?? [],
            MaskColor = "#ff00ff"
        });
        VisualRegressionComparer.AssertMatches(name, theme, bytes);
    }

    /// <summary>Hides a data-dependent surface so its size cannot move the rest of the page.</summary>
    public static Task HideAsync(IPage page, string id, string selector)
    {
        return page.EvaluateAsync(
            """
            ({ id, selector }) => {
              if (document.getElementById(id)) return;
              const style = document.createElement('style');
              style.id = id;
              style.textContent = selector + ' { display: none !important; }';
              document.head.appendChild(style);
            }
            """,
            new { id, selector });
    }

    public static async Task CompareElementAsync(ILocator element, string name, string theme)
    {
        var bytes = await element.ScreenshotAsync(new LocatorScreenshotOptions
        {
            Animations = ScreenshotAnimations.Disabled,
            Caret = ScreenshotCaret.Hide
        });
        VisualRegressionComparer.AssertMatches(name, theme, bytes);
    }

    public static async Task SettleAsync(IPage page, string theme)
    {
        // The server renders dark when it has no theme cookie, then the client resolves the
        // system theme and may reload once. Wait for the requested theme before capturing so a
        // slow runner cannot screenshot the pre-resolution page.
        await page.WaitForFunctionAsync(
            "theme => document.documentElement.classList.contains(theme + '-theme')",
            theme,
            new PageWaitForFunctionOptions { Timeout = 30_000 });

        await page.EvaluateAsync(
            """
            async () => {
              if (document.fonts) {
                await document.fonts.ready;
              }
              await Promise.all(
                Array.from(document.images)
                  .filter(image => !image.complete)
                  .map(image => new Promise(resolve => {
                    image.onload = resolve;
                    image.onerror = resolve;
                  })));
            }
            """);
        await page.WaitForTimeoutAsync(500);
    }

    public static string FindBaselineDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "App.Web.E2E.csproj")))
        {
            directory = directory.Parent;
        }

        var projectDirectory = directory?.FullName ?? AppContext.BaseDirectory;
        return Path.Combine(projectDirectory, "VisualBaselines");
    }
}
