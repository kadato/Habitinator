using Android.App;
using Android.Appwidget;
using Android.Content;
using Android.OS;

namespace App.MAUI;

/// <summary>
///     Home-screen widget for today's dailies. It renders from the snapshot the app writes, so
///     the launcher can draw it without booting the MAUI app.
/// </summary>
[BroadcastReceiver(Enabled = true, Exported = true, Label = "Today's dailies")]
[IntentFilter([AppWidgetManager.ActionAppwidgetUpdate])]
[MetaData("android.appwidget.provider", Resource = "@xml/today_dailies_widget_info")]
public sealed class TodayDailiesWidgetProvider : AppWidgetProvider
{
    public override void OnUpdate(Context? context, AppWidgetManager? appWidgetManager, int[]? appWidgetIds)
    {
        if (context is null || appWidgetManager is null || appWidgetIds is null)
        {
            return;
        }

        foreach (var appWidgetId in appWidgetIds)
        {
            TodayDailiesWidgetRenderer.Update(context, appWidgetManager, appWidgetId);
        }
    }

    public override void OnAppWidgetOptionsChanged(
        Context? context,
        AppWidgetManager? appWidgetManager,
        int appWidgetId,
        Bundle? newOptions)
    {
        if (context is null || appWidgetManager is null)
        {
            return;
        }

        TodayDailiesWidgetRenderer.Update(context, appWidgetManager, appWidgetId);
    }
}
