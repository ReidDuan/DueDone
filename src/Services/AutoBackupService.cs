// ============================================================================
// DueDone / Rixu · 文件职责与维护注释
// 运行维护说明（与 `运行维护说明.md` 配套）：
// 自动月度备份服务（仅 Android 编译）：GetDueMonth 判定每月最后一天或次月1日补做上月；
// TryRunIfDue 用 PlanService.CreateAutomaticMonthlyBackup 生成整月归档，按 DueDone-auto-月-时间.json
// 保存到独立的 AutoBackupFolder（默认 DueDone自动备份），并用 Preferences 键 rixu.auto_backup_last_month 去重；
// GetNextAutoBackupAt 给出每月最后一天 00:00 的下一次唤醒/重试时间。失败不写完成标记，可重试。
// 维护要点：与手动备份路径/文件名保持独立；修改调度时间需与 PlanAlertScheduler 的自动备份候选同步。
// ============================================================================
#if ANDROID
using Android.Content;
using Android.Util;
using Rixu.Core;

namespace Rixu.Services;

/// <summary>
/// Automatic month-end backups: the last calendar day at 00:00. If the device/app was
/// off then, the first day of the next month catches up the previous month once.
/// Successful months are remembered in Preferences. Auto and manual backups use
/// different file names and different configured folders.
/// </summary>
public static class AutoBackupService
{
    private const string LastAutoMonthKey = "rixu.auto_backup_last_month";
    private const string LogTag = "DueDone.AutoBackup";

    public static string LastAutoBackupMonth => Preferences.Default.Get(LastAutoMonthKey, string.Empty);

    public static DateOnly? GetDueMonth(DateTime now)
    {
        var today = DateOnly.FromDateTime(now);
        var currentFirst = new DateOnly(today.Year, today.Month, 1);
        var currentKey = currentFirst.ToString("yyyy-MM");
        var last = LastAutoBackupMonth;
        var currentLastDay = DateTime.DaysInMonth(today.Year, today.Month);
        if (today.Day == currentLastDay && last != currentKey)
        {
            return currentFirst;
        }

        if (today.Day == 1)
        {
            var previous = currentFirst.AddMonths(-1);
            if (last != previous.ToString("yyyy-MM"))
            {
                return previous;
            }
        }

        return null;
    }

    public static bool TryRunIfDue(PlanService planner, DateTime now, Context context)
    {
        try
        {
            var dueMonth = GetDueMonth(now);
            if (dueMonth is null)
            {
                return false;
            }

            var backup = planner.CreateAutomaticMonthlyBackup(dueMonth.Value);
            if (!backup.Success || backup.Value is null)
            {
                Log.Warn(LogTag, "自动月度备份生成失败：" + backup.Error);
                return false;
            }

            var document = backup.Value;
            var json = MonthlyBackupCodec.Serialize(document);
            var monthKey = dueMonth.Value.ToString("yyyy-MM");
            var fileName = $"DueDone-auto-{monthKey}-{now:yyyyMMdd-HHmmss}.json";
            var saved = BackupStorage.SaveMonthlyBackup(
                context,
                planner.Data.Settings.AutoBackupFolder,
                fileName,
                json,
                "DueDone自动备份");
            if (!saved.Success)
            {
                Log.Warn(LogTag, "自动月度备份保存失败：" + saved.Error);
                return false;
            }

            Preferences.Default.Set(LastAutoMonthKey, monthKey);
            Log.Info(LogTag, $"已自动备份 {monthKey} 到 {fileName}");
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn(LogTag, "自动月度备份异常：" + ex.Message);
            return false;
        }
    }

    /// <summary>Next wake-up for the automatic backup (00:00 on the last day of the month).</summary>
    public static DateTime? GetNextAutoBackupAt(DateTime now)
    {
        var today = DateOnly.FromDateTime(now);
        var currentFirst = new DateOnly(today.Year, today.Month, 1);
        var currentKey = currentFirst.ToString("yyyy-MM");
        var thisMonthLastDay = DateTime.DaysInMonth(today.Year, today.Month);
        var thisMonthCandidate = new DateTime(today.Year, today.Month, thisMonthLastDay, 0, 0, 0);
        var last = LastAutoBackupMonth;

        if (GetDueMonth(now) is not null)
        {
            if (today.Day == thisMonthLastDay && now < thisMonthCandidate && last != currentKey)
            {
                return thisMonthCandidate;
            }

            return now.AddMinutes(15);
        }

        if (last != currentKey && thisMonthCandidate > now)
        {
            return thisMonthCandidate;
        }

        var nextFirst = currentFirst.AddMonths(1);
        var nextLastDay = DateTime.DaysInMonth(nextFirst.Year, nextFirst.Month);
        return new DateTime(nextFirst.Year, nextFirst.Month, nextLastDay, 0, 0, 0);
    }
}
#endif
