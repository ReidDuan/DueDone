// ============================================================================
// DueDone / Rixu · 文件职责与维护注释
// 运行维护说明（与 `运行维护说明.md` 配套）：
// 通知栏动作接收器（不导出）：解析「完成/未完成」action 与日期、事项 ID 附加字段，
// 调用 PlanAlertScheduler.HandleCompletionAction 直接更新该事项完成状态（应用存活时同步 UI）。
// 维护要点：只接受 ActionMarkComplete/ActionMarkIncomplete 两种 action，其他忽略。
// ============================================================================
using Android.App;
using Android.Content;
using Android.Util;

namespace Rixu;

[BroadcastReceiver(Enabled = true, Exported = false)]
public sealed class PlanActionReceiver : BroadcastReceiver
{
    public override void OnReceive(Context? context, Intent? intent)
    {
        if (context is null || intent?.Action is null)
        {
            return;
        }

        bool completed;
        if (string.Equals(intent.Action, PlanAlertScheduler.ActionMarkComplete, StringComparison.Ordinal))
        {
            completed = true;
        }
        else if (string.Equals(intent.Action, PlanAlertScheduler.ActionMarkIncomplete, StringComparison.Ordinal))
        {
            completed = false;
        }
        else
        {
            Log.Warn("Rixu.PlanAlerts", "忽略未知的通知栏操作：" + intent.Action);
            return;
        }

        PlanAlertScheduler.HandleCompletionAction(
            context,
            intent.GetStringExtra(PlanAlertScheduler.ExtraDateKey),
            intent.GetStringExtra(PlanAlertScheduler.ExtraItemId),
            completed);
    }
}
