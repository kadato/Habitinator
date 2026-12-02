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

    // Header button plus the root's vertical padding.
    private const int HeaderHeight = 60;

    // One row is 36dp plus its 1dp divider.
    private const int RowHeight = 37;

    // The more-line's 6dp top padding, 2dp bottom padding, and 12sp line.
    private const int MoreRowHeight = 26;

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
            : BuildForTheWidgetHeight(manager, appWidgetId, snapshot, today);

        views.RemoveAllViews(Resource.Id.widget_rows);
        views.SetViewVisibility(Resource.Id.widget_more, ViewStates.Gone);
        views.SetViewVisibility(Resource.Id.widget_empty, ViewStates.Gone);
        views.SetViewVisibility(Resource.Id.widget_progress, ViewStates.Gone);

        var openApp = OpenAppPendingIntent(context);

        if (content is not null && content.IsSignedIn)
        {
            var rows = content.Rows;
            for (var index = 0; index < rows.Count; index++)
            {
                // Keep the last row's hairline when the more-row follows it, like the
                // divider above a card's foot.
                var isLast = index == rows.Count - 1 && !content.HasMore;
                views.AddView(Resource.Id.widget_rows, BuildRow(context, rows[index], isLast));
            }

            if (rows.Count == 0)
            {
                ShowMessage(views, Resource.Id.widget_empty, context.GetString(Resource.String.today_dailies_widget_nothing_due));
            }
            else
            {
                ShowProgress(context, views, content);
            }

            if (content.HasMore)
            {
                views.SetViewVisibility(Resource.Id.widget_more, ViewStates.Visible);
                views.SetTextViewText(
                    Resource.Id.widget_more,
                    context.GetString(Resource.String.today_dailies_widget_more, content.TotalCount - rows.Count));
                views.SetOnClickPendingIntent(Resource.Id.widget_more, openApp);
            }
        }
        else if (snapshot is null)
        {
            ShowMessage(views, Resource.Id.widget_empty, context.GetString(Resource.String.today_dailies_widget_open_to_load));
        }
        else
        {
            ShowMessage(views, Resource.Id.widget_empty, context.GetString(Resource.String.today_dailies_widget_open_to_sign_in));
        }

        views.SetOnClickPendingIntent(Resource.Id.widget_root, openApp);
        views.SetOnClickPendingIntent(Resource.Id.widget_quick_add, QuickAddPendingIntent(context));

        manager.UpdateAppWidget(appWidgetId, views);
    }

    /// <summary>
    ///     Shows the day's progress the way the board's today strip does: completed over
    ///     scheduled, in the success color once every daily is done.
    /// </summary>
    private static void ShowProgress(Context context, RemoteViews views, TodayDailiesWidgetContent content)
    {
        views.SetViewVisibility(Resource.Id.widget_progress, ViewStates.Visible);

        if (content.DueCount == 0 && content.DoneCount == content.TotalCount)
        {
            views.SetTextViewText(Resource.Id.widget_progress, context.GetString(Resource.String.today_dailies_widget_all_done));
            views.SetTextColor(Resource.Id.widget_progress, new Android.Graphics.Color(context.GetColor(Resource.Color.widget_success)));
            return;
        }

        views.SetTextViewText(
            Resource.Id.widget_progress,
            context.GetString(Resource.String.today_dailies_widget_progress, content.DoneCount, content.TotalCount));
        views.SetTextColor(Resource.Id.widget_progress, new Android.Graphics.Color(context.GetColor(Resource.Color.widget_text_secondary)));
    }

    private static RemoteViews BuildRow(Context context, TodayDailiesWidgetRow row, bool isLast)
    {
        var views = new RemoteViews(context.PackageName!, Resource.Layout.today_dailies_widget_row);

        views.SetImageViewResource(Resource.Id.widget_row_mark, MarkResource(row));
        views.SetTextViewText(Resource.Id.widget_row_title, row.Title);
        views.SetTextColor(Resource.Id.widget_row_title, new Android.Graphics.Color(context.GetColor(TitleColor(row))));
        views.SetContentDescription(
            Resource.Id.widget_row,
            context.GetString(
                Resource.String.today_dailies_widget_row_description,
                new Java.Lang.String(row.Title),
                new Java.Lang.String(StateLabel(context, row))));

        if (row.IsDone)
        {
            // The board strikes through a completed daily's title.
            views.SetInt(
                Resource.Id.widget_row_title,
                "setPaintFlags",
                (int)(Android.Graphics.PaintFlags.StrikeThruText | Android.Graphics.PaintFlags.AntiAlias));
        }

        views.SetViewVisibility(Resource.Id.widget_row_divider, isLast ? ViewStates.Gone : ViewStates.Visible);
        views.SetOnClickPendingIntent(Resource.Id.widget_row, OpenAppPendingIntent(context));
        return views;
    }

    private static int MarkResource(TodayDailiesWidgetRow row)
    {
        if (row.IsDone)
        {
            return Resource.Drawable.widget_mark_done;
        }

        return row.IsSkipped ? Resource.Drawable.widget_mark_skipped : Resource.Drawable.widget_mark_pending;
    }

    private static string StateLabel(Context context, TodayDailiesWidgetRow row)
    {
        if (row.IsDone)
        {
            return context.GetString(Resource.String.today_dailies_widget_done);
        }

        return row.IsSkipped
            ? context.GetString(Resource.String.today_dailies_widget_skipped)
            : context.GetString(Resource.String.today_dailies_widget_not_done);
    }

    private static int TitleColor(TodayDailiesWidgetRow row) =>
        row.IsDone || row.IsSkipped ? Resource.Color.widget_text_secondary : Resource.Color.widget_text_primary;

    private static void ShowMessage(RemoteViews views, int viewId, string message)
    {
        views.SetViewVisibility(viewId, ViewStates.Visible);
        views.SetTextViewText(viewId, message);
    }

    /// <summary>
    ///     Builds the rows for the space the launcher gave the widget. When dailies do not
    ///     fit, the more-line takes one row's worth of space, so the count is rebuilt with
    ///     that line reserved instead of letting it hang past the card's bottom edge.
    /// </summary>
    private static TodayDailiesWidgetContent BuildForTheWidgetHeight(
        AppWidgetManager manager,
        int appWidgetId,
        TodayDailiesWidgetSnapshot snapshot,
        DateOnly today)
    {
        var content = TodayDailiesWidget.Build(snapshot, today, RowsThatFit(manager, appWidgetId, reserveMoreRow: false));
        if (!content.HasMore)
        {
            return content;
        }

        return TodayDailiesWidget.Build(snapshot, today, RowsThatFit(manager, appWidgetId, reserveMoreRow: true));
    }

    /// <summary>
    ///     Uses the height the launcher gave the widget so a small widget shows fewer rows
    ///     instead of clipping them. The header and padding take about 60dp, a row with its
    ///     divider takes 37dp, and the more-line takes 26dp when it has to fit as well.
    /// </summary>
    private static int RowsThatFit(AppWidgetManager manager, int appWidgetId, bool reserveMoreRow)
    {
        var options = manager.GetAppWidgetOptions(appWidgetId);
        var minHeight = options?.GetInt(AppWidgetManager.OptionAppwidgetMinHeight) ?? 0;
        if (minHeight <= 0)
        {
            return 3;
        }

        var reserved = reserveMoreRow ? MoreRowHeight : 0;
        return Math.Clamp((minHeight - HeaderHeight - reserved) / RowHeight, 1, TodayDailiesWidget.MaxRows);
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
