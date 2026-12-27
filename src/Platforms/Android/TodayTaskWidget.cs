// ============================================================================
// DueDone / Rixu · 文件职责与维护注释
// 运行维护说明（与 `运行维护说明.md` 配套）：
// 今日任务桌面小部件 AppWidgetProvider：读取当天全部任务生成可滚动集合小部件，
// 头部显示日期、完成数与进度条；按当前暖阳/晴空/夜幕主题切换配色。
// 列表行点击交给 WidgetCompleteActivity 进行 1 秒长按确认；保存/提醒同步/日期变化时调用 RefreshAll 刷新。
// ============================================================================
using Android.App;
using Android.Appwidget;
using Android.Content;
using Android.Graphics;
using Android.OS;
using Android.Util;
using Android.Views;
using Android.Widget;
using Rixu.Core;
using Rixu.Services;
using Color = Android.Graphics.Color;

// AppWidget collection APIs used here still work on API 24-37; the newer Android 15
// collection API has no need on our minSdk 24 single-list widget, and PendingIntent
// mutability is guarded by the platform's compatibility handling.
#pragma warning disable CA1416, CA1422

namespace Rixu;

[BroadcastReceiver(Enabled = true, Exported = true, Label = "今日任务")]
[IntentFilter(new[]
{
    "android.appwidget.action.APPWIDGET_UPDATE",
    Intent.ActionBootCompleted,
    Intent.ActionTimeChanged,
    Intent.ActionDateChanged,
    "android.intent.action.TIMEZONE_CHANGED",
    "android.intent.action.MY_PACKAGE_REPLACED"
})]
[MetaData("android.appwidget.provider", Resource = "@xml/due_today_widget_info")]
public sealed class TodayTaskWidget : AppWidgetProvider
{
    internal const string LogTag = "DueDone.TodayWidget";
    internal const int RequestCodeTemplate = 7801;

    internal sealed record WidgetSnapshot(
        string DateKey,
        string DateLabel,
        int Total,
        int DoneCount,
        string Style,
        bool ShowItemTimes,
        IReadOnlyList<PlanItem> Items);

    internal sealed record WidgetPalette(
        int BackgroundResource,
        Color TitleColor,
        Color MutedColor,
        Color CountColor,
        int PendingIcon,
        int DoneIcon,
        Color AccentColor);

    internal static WidgetPalette PaletteFor(string? style) => UiStyleIds.Normalize(style) switch
    {
        UiStyleIds.Night => new WidgetPalette(
            Resource.Drawable.widget_bg_night,
            Color.ParseColor("#E8F0F2"),
            Color.ParseColor("#AFBDC4"),
            Color.ParseColor("#F3D29C"),
            Resource.Drawable.widget_check_night_pending,
            Resource.Drawable.widget_check_night_done,
            Color.ParseColor("#E7A43B")),
        UiStyleIds.Cool => new WidgetPalette(
            Resource.Drawable.widget_bg_cool,
            Color.ParseColor("#172832"),
            Color.ParseColor("#506471"),
            Color.ParseColor("#173E59"),
            Resource.Drawable.widget_check_light_pending,
            Resource.Drawable.widget_check_light_done,
            Color.ParseColor("#25628B")),
        _ => new WidgetPalette(
            Resource.Drawable.widget_bg_warm,
            Color.ParseColor("#202622"),
            Color.ParseColor("#59645D"),
            Color.ParseColor("#16443D"),
            Resource.Drawable.widget_check_light_pending,
            Resource.Drawable.widget_check_light_done,
            Color.ParseColor("#1F5E54")),
    };

    internal static WidgetSnapshot ReadSnapshot(Context context)
    {
        var now = DateTime.Now;
        DateOnly fallbackDate = DateOnly.FromDateTime(now);
        try
        {
            var dataDirectory = context.FilesDir?.AbsolutePath;
            if (string.IsNullOrEmpty(dataDirectory))
            {
                return EmptySnapshot(fallbackDate, UiStyleIds.Warm);
            }

            var repository = new PlanRepository(System.IO.Path.Combine(dataDirectory, "rixu-data.json"));
            repository.Load();
            var planner = new PlanService(repository);
            var today = planner.Today;
            var items = planner.GetItemsForDisplay(today);
            return new WidgetSnapshot(
                PlanService.DateKey(today),
                $"{today.Month}月{today.Day}日 · {UiKit.WeekdayZh(today.DayOfWeek)}",
                items.Count,
                items.Count(item => item.IsCompleted),
                UiStyleIds.Normalize(planner.Data.Settings.UiStyle),
                planner.Data.Settings.ShowWidgetTimes,
                items);
        }
        catch (Exception ex)
        {
            Log.Warn(LogTag, "读取今日任务小部件数据失败：" + ex.Message);
            return EmptySnapshot(fallbackDate, UiStyleIds.Warm);
        }
    }

    private static WidgetSnapshot EmptySnapshot(DateOnly date, string style) =>
        new(PlanService.DateKey(date),
            $"{date.Month}月{date.Day}日 · {UiKit.WeekdayZh(date.DayOfWeek)}",
            0, 0, style, false, Array.Empty<PlanItem>());

    internal static PendingIntent? CreateTemplatePendingIntent(Context context)
    {
        try
        {
            var intent = new Intent(context, typeof(WidgetCompleteActivity));
            intent.SetAction(WidgetCompleteActivity.ActionOpen);
            intent.AddFlags(ActivityFlags.NewTask | ActivityFlags.ClearTop);
            return PendingIntent.GetActivity(
                context,
                RequestCodeTemplate,
                intent,
                PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Mutable);
        }
        catch (Exception ex)
        {
            Log.Warn(LogTag, "创建小部件点击 PendingIntent 失败：" + ex.Message);
            return null;
        }
    }

    internal static RemoteViews BuildRemoteViews(Context context, WidgetSnapshot snapshot)
    {
        var views = new RemoteViews(context.PackageName!, Resource.Layout.widget_today);
        var palette = PaletteFor(snapshot.Style);
        views.SetInt(Resource.Id.widget_root, "setBackgroundResource", palette.BackgroundResource);
        views.SetTextColor(Resource.Id.widget_title, palette.TitleColor);
        views.SetTextColor(Resource.Id.widget_date, palette.MutedColor);
        views.SetTextColor(Resource.Id.widget_count, palette.CountColor);
        views.SetTextColor(Resource.Id.widget_hint, palette.MutedColor);
        views.SetTextColor(Resource.Id.widget_empty, palette.MutedColor);
        views.SetTextViewText(Resource.Id.widget_date, snapshot.DateLabel);
        views.SetTextViewText(Resource.Id.widget_title, "今日任务");
        views.SetTextViewText(
            Resource.Id.widget_count,
            snapshot.Total == 0 ? "今天还没有安排" : $"已完成 {snapshot.DoneCount} / {snapshot.Total}");
        var percent = snapshot.Total == 0 ? 0 : (int)Math.Round(snapshot.DoneCount * 100.0 / snapshot.Total);
        views.SetProgressBar(Resource.Id.widget_progress_bar, 100, percent, false);
        views.SetViewVisibility(
            Resource.Id.widget_empty,
            snapshot.Total == 0 ? ViewStates.Visible : ViewStates.Gone);

        var serviceIntent = new Intent(context, typeof(TodayTaskWidgetService));
        serviceIntent.SetData(Android.Net.Uri.Parse(serviceIntent.ToUri(IntentUriType.Scheme)));
        views.SetRemoteAdapter(Resource.Id.widget_list, serviceIntent);
        var template = CreateTemplatePendingIntent(context);
        if (template is not null)
        {
            views.SetPendingIntentTemplate(Resource.Id.widget_list, template);
        }

        return views;
    }

    private static void UpdateWidgets(
        Context context,
        AppWidgetManager manager,
        int[]? widgetIds,
        WidgetSnapshot? snapshot = null)
    {
        if (widgetIds is null || widgetIds.Length == 0)
        {
            return;
        }

        snapshot ??= ReadSnapshot(context);
        var views = BuildRemoteViews(context, snapshot);
        Log.Info(LogTag, $"刷新小部件：{snapshot.DoneCount}/{snapshot.Total}，ids={string.Join(',', widgetIds)}");
        // Notify the collection first, then push the header/progress RemoteViews last.
        // Sending the header update before the adapter refresh lets some launchers restore
        // the previous header snapshot when the adapter binds, leaving the count one step stale.
        manager.NotifyAppWidgetViewDataChanged(widgetIds, Resource.Id.widget_list);
        foreach (var widgetId in widgetIds)
        {
            manager.UpdateAppWidget(widgetId, views);
        }
    }

    /// <summary>
    /// Refreshes every placed widget. Safe to call after any in-app write, notification action,
    /// background alarm pass, app resume, and system date/time change; no widget = no-op.
    /// </summary>
    public static void RefreshAll(Context? context)
    {
        if (context is null)
        {
            return;
        }

        try
        {
            var manager = AppWidgetManager.GetInstance(context);
            if (manager is null)
            {
                return;
            }

            var component = new ComponentName(context, Java.Lang.Class.FromType(typeof(TodayTaskWidget)));
            var ids = manager.GetAppWidgetIds(component);
            UpdateWidgets(context, manager, ids);
        }
        catch (Exception ex)
        {
            Log.Warn(LogTag, "刷新今日任务小部件失败：" + ex.Message);
        }
    }

    public override void OnUpdate(Context? context, AppWidgetManager? appWidgetManager, int[]? appWidgetIds)
    {
        base.OnUpdate(context, appWidgetManager, appWidgetIds);
        if (context is null || appWidgetManager is null)
        {
            return;
        }

        try
        {
            UpdateWidgets(context, appWidgetManager, appWidgetIds);
        }
        catch (Exception ex)
        {
            Log.Warn(LogTag, "小部件 OnUpdate 失败：" + ex.Message);
        }
    }

    public override void OnReceive(Context? context, Intent? intent)
    {
        base.OnReceive(context, intent);
        if (context is null || intent?.Action is null)
        {
            return;
        }

        var action = intent.Action;
        if (action == Intent.ActionTimeChanged
            || action == Intent.ActionDateChanged
            || action == "android.intent.action.TIMEZONE_CHANGED"
            || action == Intent.ActionBootCompleted
            || action == Intent.ActionMyPackageReplaced)
        {
            RefreshAll(context);
        }
    }

    public override void OnAppWidgetOptionsChanged(
        Context? context,
        AppWidgetManager? appWidgetManager,
        int appWidgetId,
        Bundle? newOptions)
    {
        base.OnAppWidgetOptionsChanged(context, appWidgetManager, appWidgetId, newOptions);
        // Launchers can temporarily stop dispatching collection clicks while a widget is
        // selected/resized. Re-push the view/template after any options change so a simple
        // return from the home-screen edit state cannot leave the rows inert.
        RefreshAll(context);
    }
}
