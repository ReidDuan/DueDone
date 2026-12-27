// ============================================================================
// DueDone / Rixu · 文件职责与维护注释
// 运行维护说明（与 `运行维护说明.md` 配套）：
// 计划提醒闹钟广播接收器（不导出）：校验 PlanAlertScheduler.PlanAlertAction 后调用 HandleAlarm，
// 触发事项开始/结束时间、未来事件提醒、每日结算和自动月度备份的处理入口。
// ============================================================================
using Android.App;
using Android.Content;
using Android.Util;

namespace Rixu;

[BroadcastReceiver(Enabled = true, Exported = false)]
public sealed class PlanAlertReceiver : BroadcastReceiver
{
    public override void OnReceive(Context? context, Intent? intent)
    {
        if (context is null)
        {
            return;
        }

        if (!string.Equals(intent?.Action, PlanAlertScheduler.PlanAlertAction, StringComparison.Ordinal))
        {
            Log.Warn("Rixu.PlanAlerts", "忽略 action 不匹配的完成期限/结算提醒广播：" + (intent?.Action ?? "(null)"));
            return;
        }

        PlanAlertScheduler.HandleAlarm(context);
    }
}
