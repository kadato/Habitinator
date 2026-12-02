using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Content.Res;
using Android.OS;

using AndroidX.Core.View;

using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

namespace App.MAUI;

[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, WindowSoftInputMode = Android.Views.SoftInput.AdjustResize,
    ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode |
                           ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density | ConfigChanges.KeyboardHidden)]
public class MainActivity : MauiAppCompatActivity
{
    /// <summary>Action the home-screen widget sends when its quick-add button is pressed.</summary>
    public const string QuickAddAction = "com.habitinator.app.action.QUICK_ADD";

    /// <summary>Board section the widget's quick add should open. Value is a <see cref="BoardSection" /> name.</summary>
    public const string ExtraQuickAddSection = "habitinator.quick_add_section";

    private BackPressCallback? _backCallback;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        HandleWidgetLaunch(Intent);
        EnableEdgeToEdge(Window, Resources);

        // Route the system back gesture to the Blazor overlay stack first. The handler closes
        // dialogs, drawers, and the palette before the app exits. On the board root, a double
        // press confirms exit. The BlazorWebView handler adds its own callback while it builds
        // and AndroidX dispatches to the most recently added callback, so register here, again
        // once the first layout has produced the WebView, and on every resume.
        RegisterBackCallback();
        Window?.DecorView?.ViewTreeObserver?.AddOnGlobalLayoutListener(new FirstLayoutListener(this));
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        HandleWidgetLaunch(intent);
    }

    /// <summary>
    ///     Turns a widget quick-add tap into a one-shot request the board consumes after it loads.
    ///     The request survives the app being cold-started by the tap.
    /// </summary>
    private static void HandleWidgetLaunch(Intent? intent)
    {
        if (intent?.GetStringExtra(ExtraQuickAddSection) is not { } value)
        {
            return;
        }

        intent.RemoveExtra(ExtraQuickAddSection);
        if (!Enum.TryParse<BoardSection>(value, ignoreCase: true, out var section))
        {
            return;
        }

        if (IPlatformApplication.Current?.Services?.GetService(typeof(IQuickAddRequestStore)) is IQuickAddRequestStore store)
        {
            store.Request(section);
        }
    }

    protected override void OnPostResume()
    {
        base.OnPostResume();
        RegisterBackCallback();
    }

    private void RegisterBackCallback()
    {
        _backCallback?.Remove();

        _backCallback = new BackPressCallback(this);
        OnBackPressedDispatcher.AddCallback(this, _backCallback);
    }

    private async Task HandleBackPressedAsync()
    {
        try
        {
            var services = IPlatformApplication.Current?.Services;
            var handler = services?.GetService(typeof(global::App.Shared.RCL.Services.MobileBackHandler))
                as global::App.Shared.RCL.Services.MobileBackHandler;
            if (handler is not null && await handler.RequestBackAsync())
            {
                return;
            }
        }
        catch
        {
            // Fall through to the platform default.
        }

        try
        {
            RunOnUiThread(Finish);
        }
        catch
        {
            // Ignore the error. The OS still finishes the activity on a second press.
        }
    }

    private sealed class BackPressCallback(MainActivity activity)
        : AndroidX.Activity.OnBackPressedCallback(true)
    {
        public override void HandleOnBackPressed() => _ = activity.HandleBackPressedAsync();
    }

    /// <summary>Moves the app callback ahead of the BlazorWebView one once the view tree exists.</summary>
    private sealed class FirstLayoutListener(MainActivity activity)
        : Java.Lang.Object, Android.Views.ViewTreeObserver.IOnGlobalLayoutListener
    {
        public void OnGlobalLayout()
        {
            activity.RegisterBackCallback();
            activity.Window?.DecorView?.ViewTreeObserver?.RemoveOnGlobalLayoutListener(this);
        }
    }

    private static void EnableEdgeToEdge(Android.Views.Window? window, Resources? resources)
    {
        if (window == null)
        {
            return;
        }

        // Allow content to draw behind system bars, the status bar and navigation bar.
        WindowCompat.SetDecorFitsSystemWindows(window, false);

        // Make status bar and navigation bar transparent so the app background shows through
        if (!OperatingSystem.IsAndroidVersionAtLeast(35))
        {
            window.SetStatusBarColor(Android.Graphics.Color.Transparent);
            window.SetNavigationBarColor(Android.Graphics.Color.Transparent);
        }

        UpdateStatusBarAppearance(window, resources);
    }

    public override void OnConfigurationChanged(Configuration newConfig)
    {
        base.OnConfigurationChanged(newConfig);

        // When following system theme, UserAppTheme == Unspecified, react to
        // system dark mode changes so status bar icons stay readable
        if (Microsoft.Maui.Controls.Application.Current?.UserAppTheme ==
            Microsoft.Maui.ApplicationModel.AppTheme.Unspecified)
        {
            UpdateStatusBarAppearance(Window, Resources);
        }
    }

    private static void UpdateStatusBarAppearance(Android.Views.Window? window, Resources? resources)
    {
        if (window?.DecorView == null)
        {
            return;
        }

        var insetsController = WindowCompat.GetInsetsController(window, window.DecorView);
        if (insetsController == null)
        {
            return;
        }

        var isDarkMode = ResolveIsDarkMode(resources);

        // On dark backgrounds we need light, white status bar icons. AppearanceLightStatusBars = false
        // On light backgrounds we need dark status bar icons. AppearanceLightStatusBars = true
        insetsController.AppearanceLightStatusBars = !isDarkMode;
        insetsController.AppearanceLightNavigationBars = !isDarkMode;
    }

    private static bool ResolveIsDarkMode(Resources? resources)
    {
        // Respect the app's explicit theme choice when set
        var userAppTheme = Microsoft.Maui.Controls.Application.Current?.UserAppTheme;
        if (userAppTheme == Microsoft.Maui.ApplicationModel.AppTheme.Dark)
        {
            return true;
        }

        if (userAppTheme == Microsoft.Maui.ApplicationModel.AppTheme.Light)
        {
            return false;
        }

        // Fall back to the system dark mode setting
        if (OperatingSystem.IsAndroidVersionAtLeast(30))
        {
            return resources?.Configuration?.IsNightModeActive ?? false;
        }

        var uiMode = resources?.Configuration?.UiMode;
        return uiMode.HasValue && ((int)uiMode.Value & (int)UiMode.NightMask) == (int)UiMode.NightYes;
    }
}
