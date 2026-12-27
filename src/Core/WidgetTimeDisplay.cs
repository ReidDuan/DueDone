// ============================================================================
// DueDone / Rixu · 文件职责与维护注释
// 小卡片任务行的纯展示文本：开始时间、最晚结束时间；未设置时返回空字符串。
// 与 Android RemoteViews 解耦，供桌面小部件和自动化测试共同使用。
// ============================================================================
using System.Globalization;

namespace Rixu.Core;

public static class WidgetTimeDisplay
{
    public static string StartText(PlanItem? item) =>
        item?.Start is TimeOnly start ? Format(start) : string.Empty;

    public static string LatestEndText(PlanItem? item) =>
        item?.LatestEnd is TimeOnly latestEnd ? Format(latestEnd) : string.Empty;

    private static string Format(TimeOnly time) =>
        time.ToString("HH:mm", CultureInfo.InvariantCulture);
}
