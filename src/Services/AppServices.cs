// ============================================================================
// DueDone / Rixu · 文件职责与维护注释
// 运行维护说明（与 `运行维护说明.md` 配套）：
// 应用组合根（静态门面）：初始化应用私有目录下 rixu-data.json → PlanRepository → PlanService → 旧数据迁移/结算；
// 向页面统一提供 Planner、备份保存/目录描述、通知权限、提醒同步、测试通知、外部变更事件等。
// 维护要点：Initialize 幂等并吞掉存储异常保留默认数据；修改数据后由 AppServices.Run 统一结算/同步提醒。
// ============================================================================
using Rixu.Core;

namespace Rixu.Services;

/// <summary>
/// Wires the platform-independent planner to app-private storage and Android capabilities.
/// </summary>
public static class AppServices
{
    private static readonly object Gate = new();
    private static bool _initialized;

    public static PlanRepository Repository { get; private set; } = null!;
    public static PlanService Planner { get; private set; } = null!;
    public static string? LastStorageError { get; private set; }

    /// <summary>Raised after a notification action reloads the store while the app is alive.</summary>
    public static event Action? ExternalDataChanged;

    public const string StorageErrorMessage = "保存失败：无法写入本机存储，请检查设备剩余空间后再试。";

    /// <summary>A date requested by another tab; consumed by the Today page when it appears.</summary>
    public static DateOnly? RequestedDate { get; set; }

    public static void Initialize()
    {
        if (_initialized)
        {
            return;
        }

        lock (Gate)
        {
            if (_initialized)
            {
                return;
            }

            var dataDirectory = FileSystem.AppDataDirectory;
            Directory.CreateDirectory(dataDirectory);
            Repository = new PlanRepository(Path.Combine(dataDirectory, "rixu-data.json"));
            try
            {
                Repository.Load();
            }
            catch (Exception ex)
            {
                // Keep the default in-memory plan so the UI can still open and explain save failures.
                LastStorageError = ex.Message;
                System.Diagnostics.Debug.WriteLine($"Planner storage load failed: {ex}");
            }

            Planner = new PlanService(Repository);
            try
            {
                Planner.MigrateLegacyEndTimes();
            }
            catch (Exception ex)
            {
                LastStorageError = ex.Message;
                System.Diagnostics.Debug.WriteLine($"Legacy end-time migration failed: {ex}");
            }
            ProcessDueReviewsSafely();
            _initialized = true;
        }
    }

    /// <summary>Reloads data changed by a notification action into the live UI planner.</summary>
    public static void ReloadFromStorage()
    {
        if (!_initialized)
        {
            return;
        }

        lock (Gate)
        {
            try
            {
                Repository.Load();
                LastStorageError = null;
            }
            catch (Exception ex)
            {
                LastStorageError = ex.Message;
                System.Diagnostics.Debug.WriteLine($"Planner reload failed: {ex}");
            }
        }
    }

    public static void NotifyExternalDataChanged()
    {
        try
        {
            ExternalDataChanged?.Invoke();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"External data refresh handler failed: {ex}");
        }
    }

    /// <summary>Runs a repository-writing planner call and converts storage failures into UI errors.</summary>
    public static OperationResult Run(Func<OperationResult> action)
    {
        try
        {
            LastStorageError = null;
            var result = action();
            if (result.Success)
            {
                SyncReminderSchedule();
            }

            return result;
        }
        catch (Exception ex)
        {
            LastStorageError = ex.Message;
            System.Diagnostics.Debug.WriteLine($"Planner operation failed: {ex}");
            return OperationResult.Fail(StorageErrorMessage);
        }
    }

    public static OperationResult<T> Run<T>(Func<OperationResult<T>> action)
    {
        try
        {
            LastStorageError = null;
            var result = action();
            if (result.Success)
            {
                SyncReminderSchedule();
            }

            return result;
        }
        catch (Exception ex)
        {
            LastStorageError = ex.Message;
            System.Diagnostics.Debug.WriteLine($"Planner operation failed: {ex}");
            return OperationResult<T>.Fail(StorageErrorMessage);
        }
    }

    public static IReadOnlyList<DayReview> ProcessDueReviewsSafely()
    {
        try
        {
            var reviews = Planner.ProcessDueReviews();
            if (reviews.Count > 0 && _initialized)
            {
                SyncReminderSchedule();
            }

            return reviews;
        }
        catch (Exception ex)
        {
            LastStorageError = ex.Message;
            System.Diagnostics.Debug.WriteLine($"Planner settlement failed: {ex}");
            return Array.Empty<DayReview>();
        }
    }

    public static bool ConsumeFirstRunNotificationPrompt()
    {
        const string key = "notification_prompted";
        if (Preferences.Default.Get(key, false))
        {
            return false;
        }

        Preferences.Default.Set(key, true);
        return true;
    }

    public static void SyncReminderSchedule()
    {
#if ANDROID
        try
        {
            ReminderScheduler.ApplyFromSettings(Android.App.Application.Context);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Reminder scheduling failed: {ex}");
        }
#endif
    }

    /// <summary>Pushes the latest in-app setting/data to every placed desktop widget immediately.</summary>
    public static void RefreshWidgets()
    {
#if ANDROID
        try
        {
            TodayTaskWidget.RefreshAll(Android.App.Application.Context);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Refreshing desktop widgets failed: {ex}");
        }
#endif
    }

    /// <summary>Removes an item's actionable time notification after the user answers in the app.</summary>
    public static void CancelTaskAlert(DateOnly date, string itemId)
    {
#if ANDROID
        try
        {
            PlanAlertScheduler.CancelItemNotification(Android.App.Application.Context, date, itemId);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Cancelling task alert failed: {ex}");
        }
#endif
    }

    public static async Task<string?> PickBackupFolderAsync()
    {
#if ANDROID
        try
        {
            return await BackupStorage.PickFolderAsync();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Backup folder picker failed: {ex}");
            return null;
        }
#else
        await Task.CompletedTask;
        return null;
#endif
    }

    public static string DescribeBackupFolder(string? folderUri, bool automatic = false)
    {
#if ANDROID
        return BackupStorage.DescribeFolder(folderUri, automatic);
#else
        return string.IsNullOrWhiteSpace(folderUri) ? "默认备份目录" : "已选择的文件夹";
#endif
    }

    public static OperationResult<string> SaveMonthlyBackup(string fileName, string content, string? folderUri)
    {
#if ANDROID
        return BackupStorage.SaveMonthlyBackup(Android.App.Application.Context, folderUri, fileName, content);
#else
        return OperationResult<string>.Fail("当前平台不支持月度备份。");
#endif
    }

    public static bool HasNotificationPermission()
    {
#if ANDROID
        try
        {
            return ReminderScheduler.HasNotificationPermission(Android.App.Application.Context);
        }
        catch
        {
            return false;
        }
#else
        return true;
#endif
    }

    public static async Task<bool> RequestNotificationPermissionAsync()
    {
#if ANDROID
        try
        {
            if (ReminderScheduler.HasNotificationPermission(Android.App.Application.Context))
            {
                return true;
            }

            var granted = await ReminderScheduler.RequestNotificationPermissionAsync();
            if (granted)
            {
                SyncReminderSchedule();
            }

            return granted;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Notification permission request failed: {ex}");
            return false;
        }
#else
        await Task.CompletedTask;
        return true;
#endif
    }

    /// <summary>
    /// Whether the system will let this app schedule exact alarms. On Android 12+ this is a
    /// user-granted "Alarms &amp; reminders" special access; if false the scheduler falls back
    /// to inexact alarms so reminders still arrive (possibly delayed).
    /// </summary>
    public static bool CanScheduleExactAlarms()
    {
#if ANDROID
        try
        {
            return ReminderScheduler.CanScheduleExactAlarms(Android.App.Application.Context);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Exact-alarm permission check failed: {ex}");
            return false;
        }
#else
        return true;
#endif
    }

    /// <summary>Opens the Android 12+ "Alarms &amp; reminders" special access page for DueDone.</summary>
    public static bool OpenExactAlarmSettings()
    {
#if ANDROID
        try
        {
            if (!OperatingSystem.IsAndroidVersionAtLeast(31))
            {
                return false;
            }

            var context = Android.App.Application.Context;
            var intent = new Android.Content.Intent("android.settings.REQUEST_SCHEDULE_EXACT_ALARM");
            intent.SetData(Android.Net.Uri.Parse("package:" + context.PackageName));
            intent.AddFlags(Android.Content.ActivityFlags.NewTask);
            context.StartActivity(intent);
            return true;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Opening exact-alarm settings failed: {ex}");
            return false;
        }
#else
        return false;
#endif
    }

    public static void SendTestNotification()
    {
#if ANDROID
        try
        {
            ReminderScheduler.SendTestNotification(Android.App.Application.Context);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Test notification failed: {ex}");
        }
#endif
    }
}
