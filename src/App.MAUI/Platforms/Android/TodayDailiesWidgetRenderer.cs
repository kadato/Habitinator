using Android.App;
using Android.Appwidget;
using Android.Content;
using Android.Views;
using Android.Widget;

using App.Shared.RCL.Services;
using App.Shared.RCL.Services.Widgets;

namespace App.MAUI;

/// <summary>
///     Draws the home-screen widget from the snapshot the app saved. The rows are computed for
///     the device's current day, so a widget left on the home screen still shows the right
///     schedule after midnight without the app running.
/// </summary>
internal static class TodayDailiesWidgetRenderer
{
    private const int OpenAppRequestCode = 100;
    private const int QuickAddRequestCode = 101;

    public static void RefreshAll()
    {
        var context = global::Android.App.Application.Context;
        var manager = AppWidgetManager.GetInstance(context);
        if (manager is null)
        {
            return;
        }

        var component = new ComponentName(context, Java.Lang.Class.FromType(typeof(TodayDailiesWidgetProvider)));
        var ids = manager.GetAppWidgetIds(component);
        if (ids is null)
        {
            return;
        }

        foreach (var appWidgetId in ids)
        {
            Update(context, manager, appWidgetId);
        }
    }

    public static void Update(Context context, AppWidgetManager manager, int appWidgetId)
    {
        var views = new RemoteViews(context.PackageName!, Resource.Layout.today_dailies_widget);
        var snapshot = ReadSnapshot(context);
        var today = DateOnly.FromDateTime(DateTime.Now);
        var content = snapshot is null
            ? null
            : TodayDailiesWidget.Build(snapshot, today, RowsThatFit(manager, appWidgetId));

        views.RemoveAllViews(Resource.Id.widget_rows);
        views.SetViewVisibility(Resource.Id.widget_more, ViewStates.Gone);
        views.SetViewVisibility(Resource.Id.widget_empty, ViewStates.Gone);
        views.SetViewVisibility(Resource.Id.widget_progress, ViewStates.Gone);

        if (content is not null && content.IsSignedIn)
        {
            foreach (var row in content.Rows)
            {
                views.AddView(Resource.Id.widget_rows, BuildRow(context, row));
            }

            if (content.Rows.Count == 0)
            {
                ShowMessage(views, Resource.Id.widget_empty, "Nothing due today.");
            }
            else if (content.DueCount == 0)
            {
                views.SetViewVisibility(Resource.Id.widget_progress, ViewStates.Visible);
                views.SetTextViewText(Resource.Id.widget_progress, "All done");
            }
            else
            {
                views.SetViewVisibility(Resource.Id.widget_progress, ViewStates.Visible);
                views.SetTextViewText(Resource.Id.widget_progress, $"{content.DueCount} left");
            }

            if (content.HasMore)
            {
                views.SetViewVisibility(Resource.Id.widget_more, ViewStates.Visible);
                views.SetTextViewText(
                    Resource.Id.widget_more,
                    $"+{content.TotalCount - content.Rows.Count} more");
            }
        }
        else if (snapshot is null)
        {
            ShowMessage(views, Resource.Id.widget_empty, "Open Habitinator to see today's dailies.");
        }
        else
        {
            ShowMessage(views, Resource.Id.widget_empty, "Open Habitinator to sign in.");
        }

        var openApp = OpenAppPendingIntent(context);
        views.SetOnClickPendingIntent(Resource.Id.widget_root, openApp);
        views.SetOnClickPendingIntent(Resource.Id.widget_quick_add, QuickAddPendingIntent(context));

        manager.UpdateAppWidget(appWidgetId, views);
    }

    private static RemoteViews BuildRow(Context context, TodayDailiesWidgetRow row)
    {
        var views = new RemoteViews(context.PackageName!, Resource.Layout.today_dailies_widget_row);
        var (mark, state) = MarkFor(row);
        var markColor = row.IsDone
            ? new Android.Graphics.Color(context.GetColor(Resource.Color.widget_accent))
            : new Android.Graphics.Color(context.GetColor(Resource.Color.widget_text_secondary));
        var titleColor = row.IsDone || row.IsSkipped
            ? new Android.Graphics.Color(context.GetColor(Resource.Color.widget_text_secondary))
            : new Android.Graphics.Color(context.GetColor(Resource.Color.widget_text_primary));

        views.SetTextViewText(Resource.Id.widget_row_mark, mark);
        views.SetTextColor(Resource.Id.widget_row_mark, markColor);
        views.SetTextViewText(Resource.Id.widget_row_title, row.Title);
        views.SetTextColor(Resource.Id.widget_row_title, titleColor);
        views.SetContentDescription(Resource.Id.widget_row, $"{row.Title}, {state}");
        views.SetOnClickPendingIntent(Resource.Id.widget_row, OpenAppPendingIntent(context));
        return views;
    }

    private static (string Mark, string State) MarkFor(TodayDailiesWidgetRow row)
    {
        if (row.IsDone)
        {
            return ("✓", "done");
        }

        return row.IsSkipped ? ("-", "skipped") : ("○", "not done");
    }

    private static void ShowMessage(RemoteViews views, int viewId, string message)
    {
        views.SetViewVisibility(viewId, ViewStates.Visible);
        views.SetTextViewText(viewId, message);
    }

    /// <summary>
    ///     Uses the height the launcher gave the widget so a small widget shows fewer rows
    ///     instead of clipping them. The header and padding take about 60dp.
    /// </summary>
    private static int RowsThatFit(AppWidgetManager manager, int appWidgetId)
    {
        var options = manager.GetAppWidgetOptions(appWidgetId);
        var minHeight = options?.GetInt(AppWidgetManager.OptionAppwidgetMinHeight) ?? 0;
        if (minHeight <= 0)
        {
            return 3;
        }

        return Math.Clamp((minHeight - 60) / 36, 1, TodayDailiesWidget.MaxRows);
    }

    private static TodayDailiesWidgetSnapshot? ReadSnapshot(Context context)
    {
        var directory = context.FilesDir?.AbsolutePath;
        if (string.IsNullOrWhiteSpace(directory))
        {
            return null;
        }

        var path = Path.Combine(directory, TodayDailiesWidgetSnapshot.FileName);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            return SharedJson.Deserialize<TodayDailiesWidgetSnapshot>(File.ReadAllText(path));
        }
        catch
        {
            // A half-written or older file renders the empty state instead of crashing the host.
            return null;
        }
    }

    private static PendingIntent OpenAppPendingIntent(Context context)
    {
        var intent = new Intent(context, typeof(MainActivity));
        intent.SetFlags(ActivityFlags.SingleTop | ActivityFlags.ClearTop);
        return PendingIntent.GetActivity(
            context,
            OpenAppRequestCode,
            intent,
            PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable)!;
    }

    private static PendingIntent QuickAddPendingIntent(Context context)
    {
        var intent = new Intent(context, typeof(MainActivity));
        intent.SetAction(MainActivity.QuickAddAction);
        intent.PutExtra(MainActivity.ExtraQuickAddSection, "Daily");
        intent.SetFlags(ActivityFlags.SingleTop | ActivityFlags.ClearTop);
        return PendingIntent.GetActivity(
            context,
            QuickAddRequestCode,
            intent,
            PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable)!;
    }
}
