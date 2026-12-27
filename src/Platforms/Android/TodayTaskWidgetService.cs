// ============================================================================
// DueDone / Rixu · 文件职责与维护注释
// 运行维护说明（与 `运行维护说明.md` 配套）：
// 今日任务小部件集合服务与 RemoteViewsFactory：从私有 rixu-data.json 读取今天全部任务，
// 每行只保留单行省略标题 + 末尾勾选图标；标题截断保证同一高度可显示更多任务。
// 行点击通过 onClickFillInIntent 传入日期/任务ID，模板 PendingIntent 打开 WidgetCompleteActivity（1秒长按）。
// ============================================================================
using Android.Appwidget;
using Android.App;
using Android.Content;
using Android.Widget;
using Android.Views;
using Rixu.Core;

namespace Rixu;

[Service(Enabled = true, Exported = true, Permission = "android.permission.BIND_REMOTEVIEWS")]
[IntentFilter(new[] { "android.widget.RemoteViewsService" })]
public sealed class TodayTaskWidgetService : RemoteViewsService
{
    public override IRemoteViewsFactory OnGetViewFactory(Intent? intent)
    {
        return new TodayTaskWidgetFactory(ApplicationContext!);
    }

    private sealed class TodayTaskWidgetFactory : Java.Lang.Object, IRemoteViewsFactory
    {
        private readonly Context _context;
        private TodayTaskWidget.WidgetSnapshot _snapshot = TodayTaskWidget.ReadSnapshot(Android.App.Application.Context);

        public TodayTaskWidgetFactory(Context context)
        {
            _context = context;
        }

        public int Count => _snapshot.Total;

        public bool HasStableIds => false;

        public int ViewTypeCount => 1;

        public void OnCreate()
        {
            OnDataSetChanged();
        }

        public void OnDataSetChanged()
        {
            _snapshot = TodayTaskWidget.ReadSnapshot(_context);
        }

        public void OnDestroy()
        {
        }

        public RemoteViews? LoadingView => null;

        public long GetItemId(int position)
        {
            return position;
        }

        public RemoteViews? GetViewAt(int position)
        {
            if (position < 0 || position >= _snapshot.Items.Count)
            {
                return null;
            }

            var item = _snapshot.Items[position];
            var palette = TodayTaskWidget.PaletteFor(_snapshot.Style);
            var row = new RemoteViews(_context.PackageName!, Resource.Layout.widget_task_row);
            row.SetTextViewText(Resource.Id.widget_row_title, item.Title);
            row.SetTextColor(
                Resource.Id.widget_row_title,
                item.IsCompleted ? palette.MutedColor : palette.TitleColor);
            row.SetViewVisibility(
                Resource.Id.widget_row_times,
                _snapshot.ShowItemTimes ? ViewStates.Visible : ViewStates.Gone);
            if (_snapshot.ShowItemTimes)
            {
                row.SetTextViewText(Resource.Id.widget_row_start, WidgetTimeDisplay.StartText(item));
                row.SetTextViewText(Resource.Id.widget_row_end, WidgetTimeDisplay.LatestEndText(item));
                row.SetTextColor(Resource.Id.widget_row_start, palette.MutedColor);
                row.SetTextColor(Resource.Id.widget_row_end, palette.MutedColor);
            }
            row.SetImageViewResource(
                Resource.Id.widget_row_check,
                item.IsCompleted ? palette.DoneIcon : palette.PendingIcon);
            var fillIn = new Intent();
            fillIn.PutExtra(WidgetCompleteActivity.ExtraDate, _snapshot.DateKey);
            fillIn.PutExtra(WidgetCompleteActivity.ExtraItemId, item.Id);
            row.SetOnClickFillInIntent(Resource.Id.widget_row_root, fillIn);
            // The check glyph and title are child views on top of the row. Bind the same
            // fill-in click to each of them explicitly so tapping the right-hand ✓ works
            // exactly like tapping the task title (not only tapping the empty row padding).
            row.SetOnClickFillInIntent(Resource.Id.widget_row_title, fillIn);
            row.SetOnClickFillInIntent(Resource.Id.widget_row_times, fillIn);
            row.SetOnClickFillInIntent(Resource.Id.widget_row_start, fillIn);
            row.SetOnClickFillInIntent(Resource.Id.widget_row_end, fillIn);
            row.SetOnClickFillInIntent(Resource.Id.widget_row_check, fillIn);
            return row;
        }
    }
}
