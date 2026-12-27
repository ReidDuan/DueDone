// ============================================================================
// DueDone / Rixu · 文件职责与维护注释
// 运行维护说明（与 `运行维护说明.md` 配套）：
// 每日提醒（前一晚「明日未安排」）闹钟接收器：不导出，仅接受本应用显式 action；
// 调用 ReminderScheduler.ShowTomorrowReminderIfNeeded，并重新 ApplyFromSettings 对齐本地钟面时间。
// ============================================================================
using Android.App;
using Android.Content;
using Android.Util;

namespace Rixu;

/// <summary>
/// 每日提醒闹钟的接收端。不导出，仅由本应用通过显式 PendingIntent 触发。
/// 触发时检查“明天是否没有任何事项”，满足设置与条件时发送本地通知。
/// </summary>
[BroadcastReceiver(Enabled = true, Exported = false)]
public sealed class DailyReminderReceiver : BroadcastReceiver
{
    public override void OnReceive(Context? context, Intent? intent)
    {
        if (context is null)
        {
            return;
        }

        try
        {
            // 只接受本应用 ReminderScheduler 发出的显式闹钟 Intent。
            if (!string.Equals(intent?.Action, ReminderScheduler.DailyReminderAction, StringComparison.Ordinal))
            {
                Log.Warn(ReminderScheduler.LogTag, "忽略 action 不匹配的提醒广播：" + (intent?.Action ?? "(null)"));
                return;
            }

            ReminderScheduler.ShowTomorrowReminderIfNeeded(context);

            // 触发后按当前本地时间重新对齐下一次提醒：SetInexactRepeating 固定 24 小时的周期在
            // 夏令时切换后会偏离本地钟面时间；用同一个 PendingIntent 重设会把下一次触发点拉回
            // 设定的本地时刻。重复调用是幂等的；若重排失败，原来的重复闹钟仍然保留。
            ReminderScheduler.ApplyFromSettings(context);
        }
        catch (Exception ex)
        {
            Log.Error(ReminderScheduler.LogTag, "处理每日提醒广播失败：" + ex);
        }
    }
}
