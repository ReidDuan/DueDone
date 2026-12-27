// ============================================================================
// DueDone / Rixu · 文件职责与维护注释
// 运行维护说明（与 `运行维护说明.md` 配套）：
// 开机与应用更新广播接收器：仅处理 ACTION_BOOT_COMPLETED/ACTION_MY_PACKAGE_REPLACED，
// 调用 ReminderScheduler.ApplyFromSettings 恢复本地通知调度；只重排提醒，不修改日程数据。
// ============================================================================
using Android.App;
using Android.Content;
using Android.Util;

namespace Rixu;

/// <summary>
/// 系统重启（以及应用更新）后，系统会清空已注册的闹钟；这里重新读取本地设置并恢复每日提醒。
/// 广播只触发“按本机已保存的设置重新安排”，不会修改任何用户数据。
/// </summary>
[BroadcastReceiver(Enabled = true, Exported = true)]
[IntentFilter(new[] { Intent.ActionBootCompleted, Intent.ActionMyPackageReplaced })]
public sealed class BootReceiver : BroadcastReceiver
{
    public override void OnReceive(Context? context, Intent? intent)
    {
        if (context is null)
        {
            return;
        }

        try
        {
            var action = intent?.Action;
            if (!string.Equals(action, Intent.ActionBootCompleted, StringComparison.Ordinal)
                && !string.Equals(action, Intent.ActionMyPackageReplaced, StringComparison.Ordinal))
            {
                return;
            }

            ReminderScheduler.ApplyFromSettings(context);
        }
        catch (Exception ex)
        {
            Log.Error(ReminderScheduler.LogTag, "系统广播后恢复每日提醒失败：" + ex);
        }
    }
}
