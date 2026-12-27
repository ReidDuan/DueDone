// ============================================================================
// DueDone / Rixu · 文件职责与维护注释
// 运行维护说明（与 `运行维护说明.md` 配套）：
// Android 主 Activity 生命周期：OnCreate 初始化 AppServices/通知/主题系统栏；OnResume 重载外部数据、通知 UI 刷新、
// 尝试自动月度备份并同步提醒调度；OnActivityResult 处理备份文件夹 SAF 选择结果。维护要点：所有调用保持幂等。
// ============================================================================
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Rixu.Services;

namespace Rixu;

[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, LaunchMode = LaunchMode.SingleTop, ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
public class MainActivity : MauiAppCompatActivity
{
	protected override void OnCreate(Bundle? savedInstanceState)
	{
		base.OnCreate(savedInstanceState);

		// 先恢复应用数据/服务，再按本地存储的设置对齐每日提醒（两步都是幂等的）。
		AppServices.Initialize();
		ReminderScheduler.ApplyFromSettings(this);
		ThemeService.ApplySystemBars();
	}

	protected override void OnResume()
	{
		base.OnResume();

		// 从系统通知设置页返回、或点击通知回到应用时刷新应用状态；Initialize 是幂等的。
		AppServices.Initialize();
		AppServices.ReloadFromStorage();
		AppServices.NotifyExternalDataChanged();
		AutoBackupService.TryRunIfDue(AppServices.Planner, DateTime.Now, this);
		AppServices.SyncReminderSchedule();

		// Light themes use dark status/navigation icons; 夜幕 uses light icons on the dark page.
		ThemeService.ApplySystemBars();
	}

	protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
	{
		if (requestCode == BackupStorage.FolderPickerRequestCode)
		{
			BackupStorage.HandleFolderPickerResult(resultCode, data);
			return;
		}

		base.OnActivityResult(requestCode, resultCode, data);
	}
}
