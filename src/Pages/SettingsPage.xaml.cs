// ============================================================================
// DueDone / Rixu · 文件职责与维护注释
// 运行维护说明（与 `运行维护说明.md` 配套）：
// 「设置」页面控制器：LoadSettings 按签名缓存加载（命中缓存必须恢复 _loading=false，否则吞掉交互）；
// 负责三套 UI 样式即时切换、每日结算/次日提醒时间与开关、通知权限与测试通知；
// 「备份与恢复」默认折叠，控制手动/自动备份路径选择/重置、立即手动备份、可安排窗口预览、导入确认与结果提示。
// 维护要点：新增会影响显示的设置字段要加入 LoadSettings 缓存签名；备份路径与手动/自动命名不能混用。
// ============================================================================
using System.Globalization;
using System.Text;
using Rixu.Core;
using Rixu.Services;

namespace Rixu.Pages;

public partial class SettingsPage : ContentPage
{
    private bool _loading = true;
    private TimeOnly _settlementTime = new(0, 0);
    private TimeOnly _reminderTime = new(20, 0);
    private string _uiStyle = UiStyleIds.Warm;
    private string? _lastLoadSignature;
    private bool _backupDetailsExpanded;

    public SettingsPage()
    {
        InitializeComponent();
        VersionLabel.Text = $"版本 {AppInfo.Current.VersionString}";
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        AppServices.Initialize();
        AppServices.ProcessDueReviewsSafely();
        LoadSettings();
    }

    private void LoadSettings()
    {
        _loading = true;
        var planner = AppServices.Planner;
        var settings = planner.Data.Settings;
        var today = planner.Today;
        var signature = $"{settings.SettlementTime}|{settings.ReminderTime}|{settings.ReminderEnabled}|{settings.UiStyle}|{settings.ShowWidgetTimes}|{settings.BackupFolder}|{settings.AutoBackupFolder}|{settings.PlanningHorizonDays}|{today.Year}|{today.Month}|{AppServices.HasNotificationPermission()}|{AppServices.CanScheduleExactAlarms()}";
        if (string.Equals(signature, _lastLoadSignature, StringComparison.Ordinal))
        {
            // A cached reload must not leave the page in the initializing state, otherwise
            // all user interactions (UI style, reminder switch, time pickers) are ignored.
            _loading = false;
            return;
        }
        _lastLoadSignature = signature;

        _settlementTime = UiKit.ParseClockOr(settings.SettlementTime, new TimeOnly(0, 0));
        SettlementTimeButton.Text = $"{_settlementTime:HH:mm}";
        SettlementHintLabel.Text = $"当前：{UiKit.SettlementDisplay(settings.SettlementTime)}";

        var horizonDays = planner.Data.Settings.PlanningHorizonDays;
        HorizonValueLabel.Text = $"{horizonDays} 天";
        var end = planner.HorizonEnd;
        // 可安排范围由 PlanService.HorizonEnd 统一决定：今天起至下个月最后一天。
        HorizonHintLabel.Text = $"可安排 {horizonDays} 天（含今天）：今天起至 {end.Year}年{end.Month}月{end.Day}日，包含本月剩余和全部下月日期。";

        _uiStyle = UiStyleIds.Normalize(settings.UiStyle);
        UpdateUiStyleButtons();

        BackupMonthLabel.Text = $"{today:M月d日} – {planner.HorizonEnd:M月d日}";
        BackupPathLabel.Text = "当前：" + AppServices.DescribeBackupFolder(settings.BackupFolder);
        ResetBackupPathButton.IsVisible = !string.IsNullOrWhiteSpace(settings.BackupFolder);
        AutoBackupPathLabel.Text = "当前：" + AppServices.DescribeBackupFolder(settings.AutoBackupFolder, automatic: true);
        ResetAutoBackupPathButton.IsVisible = !string.IsNullOrWhiteSpace(settings.AutoBackupFolder);
        var lastAuto = AutoBackupService.LastAutoBackupMonth;
        AutoBackupStatusLabel.Text = "自动备份时间：每月最后一天 00:00（含今天所在月的最后一天） · 上次自动备份：" +
                                     (string.IsNullOrWhiteSpace(lastAuto) ? "暂无" : lastAuto);

        _reminderTime = UiKit.ParseClockOr(settings.ReminderTime, new TimeOnly(20, 0));
        ReminderTimeButton.Text = $"{_reminderTime:HH:mm}";
        ReminderSwitch.IsToggled = settings.ReminderEnabled;
        ReminderTimeRow.IsVisible = settings.ReminderEnabled;

        WidgetTimesSwitch.IsToggled = settings.ShowWidgetTimes;
        WidgetTimesHintLabel.Text = settings.ShowWidgetTimes
            ? "当前：开启（开始时间在上，最晚结束时间在下）"
            : "当前：关闭（任务行只显示标题）";

        UpdatePermissionState();
        _loading = false;
    }

    private void UpdateUiStyleButtons()
    {
        var style = UiStyleIds.Normalize(_uiStyle);
        var resources = Application.Current!.Resources;
        UiStyleWarmButton.Style = (Style)resources[style == UiStyleIds.Warm ? "PrimaryButton" : "OutlineButton"];
        UiStyleCoolButton.Style = (Style)resources[style == UiStyleIds.Cool ? "PrimaryButton" : "OutlineButton"];
        UiStyleNightButton.Style = (Style)resources[style == UiStyleIds.Night ? "PrimaryButton" : "OutlineButton"];
        var styleName = UiStyleIds.DisplayName(_uiStyle);
        UiStyleHintLabel.Text = style == UiStyleIds.Warm ? $"当前样式：{styleName}（默认）" : $"当前样式：{styleName}";
    }

    private void UpdatePermissionState()
    {
        var hasPermission = AppServices.HasNotificationPermission();
        PermissionStatusLabel.Text = hasPermission
            ? "系统通知权限已开启。开始时间、最多 10 个结束时间、未来事件提醒、每日结算和“明天未安排”会在通知栏提醒并带提示音；事项时间提醒上可直接选择完成或未完成。"
            : "系统通知权限尚未开启。应用内的时间标记与明天未安排提醒仍会显示，但通知栏不会弹出声音提醒。";
        PermissionButton.Text = hasPermission ? "通知已允许" : "允许系统通知";
        PermissionButton.IsEnabled = !hasPermission;
        PermissionButton.Opacity = hasPermission ? 0.6 : 1;


        var exactAllowed = AppServices.CanScheduleExactAlarms();
        ExactAlarmStatusLabel.Text = exactAllowed
            ? "精确提醒已开启：开始时间、结束时间、未来事件提醒、每日结算和自动备份会按点由系统唤醒；深度省电下仍可能被系统稍有延迟。"
            : "精确提醒未开启：系统可能把提醒推迟数分钟。点“允许精确提醒”，在“闹钟和提醒”中允许 DueDone。";
        ExactAlarmButton.Text = exactAllowed ? "精确提醒已开启" : "允许精确提醒";
        ExactAlarmButton.IsEnabled = !exactAllowed;
        ExactAlarmButton.Opacity = exactAllowed ? 0.6 : 1;
    }

    private async void OnWarmStyleClicked(object? sender, EventArgs e)
    {
        await ChangeUiStyleAsync(UiStyleIds.Warm);
    }

    private async void OnCoolStyleClicked(object? sender, EventArgs e)
    {
        await ChangeUiStyleAsync(UiStyleIds.Cool);
    }

    private async void OnNightStyleClicked(object? sender, EventArgs e)
    {
        await ChangeUiStyleAsync(UiStyleIds.Night);
    }

    private async void OnAddTodayWidgetClicked(object? sender, EventArgs e)
    {
#if ANDROID
        try
        {
            var context = Android.App.Application.Context;
            var manager = Android.Appwidget.AppWidgetManager.GetInstance(context);
            var component = new Android.Content.ComponentName(context, Java.Lang.Class.FromType(typeof(TodayTaskWidget)));
            TodayTaskWidget.RefreshAll(context);
            if (OperatingSystem.IsAndroidVersionAtLeast(26)
                && manager is not null
                && manager.IsRequestPinAppWidgetSupported
                && manager.RequestPinAppWidget(component, null, null))
            {
                return;
            }

            await DisplayAlertAsync(
                "添加今日任务小部件",
                "请长按桌面空白处 → 添加小部件 → 搜索 DueDone → 把“今日任务”拖到桌面。\n\n如果澎湃OS/小米桌面的左侧小卡片或小部件列表暂时没有显示：安装新版后先重启一次手机；仍没有时，请在系统设置里清除“桌面”的缓存（不会清除应用日程），或直接用本页的添加按钮。\n\n添加后：点任务或右侧 ✓ 打开确认卡片，再按住圆环 1 秒完成；松手太早不会改变任务。",
                "好");
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("添加小部件失败", ex.Message, "好");
        }
#else
        await DisplayAlertAsync("仅 Android", "今日任务桌面小部件当前仅支持 Android。", "好");
#endif
    }

    private async Task ChangeUiStyleAsync(string style)
    {
        if (_loading)
        {
            return;
        }

        var normalized = UiStyleIds.Normalize(style);
        if (normalized == UiStyleIds.Normalize(_uiStyle))
        {
            return;
        }

        var result = AppServices.Run(() => AppServices.Planner.UpdateUiStyle(normalized));
        if (!result.Success)
        {
            await DisplayAlertAsync("界面样式没有保存", result.Error ?? "请再试一次。", "好");
            LoadSettings();
            return;
        }

        _uiStyle = normalized;
        var styleName = UiStyleIds.DisplayName(normalized);
        ThemeService.ApplyLive(normalized);
        await Task.CompletedTask;
        System.Diagnostics.Debug.WriteLine($"UI style changed to {styleName}");
    }

    private async void OnReminderToggled(object? sender, ToggledEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        ReminderTimeRow.IsVisible = e.Value;
        await ApplyReminderSettingsAsync();
    }

    private async void OnWidgetTimesToggled(object? sender, ToggledEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        var enabled = e.Value;
        var result = AppServices.Run(() => AppServices.Planner.UpdateWidgetTimes(enabled));
        if (!result.Success)
        {
            await DisplayAlertAsync("小卡片时间显示没有保存", result.Error ?? "请再试一次。", "好");
            LoadSettings();
            return;
        }

        WidgetTimesHintLabel.Text = enabled
            ? "当前：开启（开始时间在上，最晚结束时间在下）"
            : "当前：关闭（任务行只显示标题）";
        AppServices.RefreshWidgets();
    }

    private async void OnReminderTimeClicked(object? sender, EventArgs e)
    {
        var picked = await TimeWheelPage.PickAsync("次日提醒时间", _reminderTime);
        if (picked is TimeOnly selected)
        {
            _reminderTime = selected;
            ReminderTimeButton.Text = $"{selected:HH:mm}";
            await ApplyReminderSettingsAsync();
        }
    }

    private async void OnSettlementTimeClicked(object? sender, EventArgs e)
    {
        var picked = await TimeWheelPage.PickAsync("每日结算时间", _settlementTime);
        if (picked is TimeOnly selected)
        {
            _settlementTime = selected;
            SettlementTimeButton.Text = $"{selected:HH:mm}";
            await ApplySettlementTimeAsync();
        }
    }

    private async Task ApplySettlementTimeAsync()
    {
        var result = AppServices.Run(() => AppServices.Planner.UpdateSettlementTime(_settlementTime));
        if (!result.Success)
        {
            await DisplayAlertAsync("结算时间没有保存", result.Error ?? "请再试一次。", "好");
            LoadSettings();
            return;
        }

        SettlementHintLabel.Text = $"当前：{UiKit.SettlementDisplay(AppServices.Planner.Data.Settings.SettlementTime)}";
        await EnsureNotificationsAvailableAsync("结算时间已保存");
    }

    private async Task ApplyReminderSettingsAsync()
    {
        var enabled = ReminderSwitch.IsToggled;
        var result = AppServices.Run(() => AppServices.Planner.UpdateReminder(enabled, _reminderTime));
        if (!result.Success)
        {
            await DisplayAlertAsync("提醒设置没有保存", result.Error ?? "请再试一次。", "好");
            LoadSettings();
            return;
        }

        AppServices.SyncReminderSchedule();
        if (enabled)
        {
            await EnsureNotificationsAvailableAsync("提醒已开启");
        }
    }

    private async Task EnsureNotificationsAvailableAsync(string context)
    {
        if (AppServices.HasNotificationPermission())
        {
            return;
        }

        var enable = await DisplayAlertAsync(
            $"{context}，要开启通知吗？",
            "开启后，开始时间、结束时间、未来事件提醒，以及每日结算、明天还未安排时，会在通知栏提醒并带提示音；事项时间提醒可直接选择完成或未完成。",
            "开启通知",
            "暂不");
        if (enable)
        {
            var granted = await AppServices.RequestNotificationPermissionAsync();
            UpdatePermissionState();
            AppServices.SyncReminderSchedule();
            if (!granted)
            {
                await DisplayAlertAsync("通知权限还未开启", "可以在应用信息 → 通知中允许DueDone发送通知。", "好");
            }
        }
    }

    private async void OnPermissionClicked(object? sender, EventArgs e)
    {
        var granted = await AppServices.RequestNotificationPermissionAsync();
        UpdatePermissionState();
        if (granted)
        {
            AppServices.SyncReminderSchedule();
            await DisplayAlertAsync("系统通知已开启", "之后到达开始时间、结束时间、未来事件提醒、每日结算时间或触发次日提醒时，会在通知栏提醒并带提示音。", "好");
            return;
        }

        var openSettings = await DisplayAlertAsync(
            "需要通知权限",
            "如果系统没有弹出授权提示，请在“应用信息 → 通知”中允许DueDone发送通知。",
            "打开设置",
            "暂不");
        if (openSettings)
        {
            AppInfo.ShowSettingsUI();
        }
    }

    private async void OnTestNotificationClicked(object? sender, EventArgs e)
    {
        if (!AppServices.HasNotificationPermission())
        {
            var granted = await AppServices.RequestNotificationPermissionAsync();
            UpdatePermissionState();
            if (!granted)
            {
                await DisplayAlertAsync("还不能发送通知", "请先允许DueDone发送系统通知。", "好");
                return;
            }
        }

        AppServices.SendTestNotification();
        await DisplayAlertAsync("测试提醒已发送", "请下拉通知栏查看，并确认媒体音量/通知音量没有静音。", "好");
    }

    private async void OnExactAlarmClicked(object? sender, EventArgs e)
    {
        if (AppServices.CanScheduleExactAlarms())
        {
            await DisplayAlertAsync("精确提醒已开启", "DueDone 已可使用精确闹钟，系统会在到点后唤醒提醒。", "好");
            return;
        }

        var go = await DisplayAlertAsync(
            "开启精确提醒",
            "在接下来的系统页面允许 DueDone 使用“闹钟和提醒”。返回 DueDone 后会自动改用精确闹钟；不开启也能收到提醒，但时间可能被系统推迟。",
            "去开启",
            "暂不");
        if (!go)
        {
            return;
        }

        if (!AppServices.OpenExactAlarmSettings())
        {
            await DisplayAlertAsync(
                "无法打开精确提醒设置",
                "请到系统设置 → 应用 → DueDone → 特殊权限（或“闹钟和提醒”）中手动允许。",
                "好");
            AppInfo.ShowSettingsUI();
        }
    }

    private void OnOpenAppSettingsClicked(object? sender, EventArgs e)
    {
        AppInfo.ShowSettingsUI();
    }

    private void OnBackupDetailsToggleClicked(object? sender, EventArgs e)
    {
        _backupDetailsExpanded = !_backupDetailsExpanded;
        BackupDetailsStack.IsVisible = _backupDetailsExpanded;
        BackupDetailsToggleButton.Text = _backupDetailsExpanded
            ? "收起备份与恢复设置 ▴"
            : "展开备份与恢复设置 ▾";
    }

    private async void OnBackupMonthClicked(object? sender, EventArgs e)
    {
        BackupNowButton.IsEnabled = false;
        try
        {
            AppServices.ProcessDueReviewsSafely();
            var backup = AppServices.Planner.CreateMonthlyBackup();
            if (!backup.Success || backup.Value is null)
            {
                BackupStatusLabel.Text = "备份失败：" + (backup.Error ?? "无法生成备份内容。");
                await DisplayAlertAsync("备份失败", backup.Error ?? "无法生成备份内容。", "好");
                return;
            }

            var document = backup.Value;
            var json = MonthlyBackupCodec.Serialize(document);
            var rangeStartKey = document.RangeStart ?? $"{document.Month}-01";
            var rangeEndKey = document.RangeEnd ?? $"{document.Month}-01";
            var fileName = $"DueDone-manual-{rangeStartKey}-{rangeEndKey}-{DateTime.Now:yyyyMMdd-HHmmss}.json";
            var folderUri = AppServices.Planner.Data.Settings.BackupFolder;
            var saved = AppServices.SaveMonthlyBackup(fileName, json, folderUri);
            if (!saved.Success)
            {
                BackupStatusLabel.Text = "备份失败：" + (saved.Error ?? "无法保存备份文件。");
                await DisplayAlertAsync("备份失败", saved.Error ?? "无法保存备份文件。", "好");
                return;
            }

            var dayCount = document.Days.Count;
            var itemCount = document.Days.Values.Sum(day => day.Items.Count);
            var reminderCount = document.FutureReminders?.Count ?? 0;
            var reviewCount = document.Reviews?.Count ?? 0;
            var historyCount = document.HistoryReviews?.Count ?? reviewCount;
            var futureHistoryCount = document.FutureEventHistory?.Count ?? 0;
            BackupStatusLabel.Text = $"上次备份：{DateTime.Now:HH:mm} · {dayCount} 天 / {itemCount} 项安排 / {reminderCount} 个未来提醒 / {historyCount} 天历史";
            var location = AppServices.DescribeBackupFolder(folderUri);
            await DisplayAlertAsync(
                "手动备份已完成",
                $"已备份 {FormatRangeLabel(rangeStartKey, rangeEndKey)} 的可安排窗口，共 {dayCount} 天、{itemCount} 项安排、{reminderCount} 个当前未来事件提醒、{historyCount} 天永久历史记录、{futureHistoryCount} 条未来事件历史（不含全局设置）。\n\n保存位置：{location}\n文件名：{fileName}",
                "好");
        }
        catch (Exception ex)
        {
            BackupStatusLabel.Text = "备份失败：" + ex.Message;
            await DisplayAlertAsync("备份失败", ex.Message, "好");
        }
        finally
        {
            BackupNowButton.IsEnabled = true;
        }
    }

    private async void OnChooseBackupFolderClicked(object? sender, EventArgs e)
    {
        try
        {
            await DisplayAlertAsync(
                "选择备份文件夹",
                "接下来打开系统文件夹选择器。选中的文件夹将用于保存以后的手动备份；DueDone只会在这个文件夹里创建自己的备份文件。",
                "继续",
                "取消");
            var folderUri = await AppServices.PickBackupFolderAsync();
            if (string.IsNullOrWhiteSpace(folderUri))
            {
                return;
            }

            var result = AppServices.Run(() => AppServices.Planner.UpdateBackupFolder(folderUri));
            if (!result.Success)
            {
                await DisplayAlertAsync("备份路径没有保存", result.Error ?? "请再试一次。", "好");
                return;
            }

            LoadSettings();
            await DisplayAlertAsync("手动备份路径已保存", "以后点“立即手动备份”会保存到：\n" + AppServices.DescribeBackupFolder(folderUri), "好");
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("无法选择备份文件夹", ex.Message, "好");
        }
    }

    private async void OnResetBackupPathClicked(object? sender, EventArgs e)
    {
        var result = AppServices.Run(() => AppServices.Planner.UpdateBackupFolder(string.Empty));
        if (!result.Success)
        {
            await DisplayAlertAsync("没有恢复默认路径", result.Error ?? "请再试一次。", "好");
            return;
        }

        LoadSettings();
        await DisplayAlertAsync("已恢复手动默认路径", "手动备份将保存到应用专属文档目录下的“DueDone手动备份”文件夹。", "好");
    }

    private async void OnChooseAutoBackupFolderClicked(object? sender, EventArgs e)
    {
        try
        {
            await DisplayAlertAsync(
                "选择自动备份文件夹",
                "接下来打开系统文件夹选择器。选中的文件夹将用于保存以后每月最后一天 00:00 的自动备份；手动备份仍使用自己的路径，两者互不影响。",
                "继续",
                "取消");
            var folderUri = await AppServices.PickBackupFolderAsync();
            if (string.IsNullOrWhiteSpace(folderUri))
            {
                return;
            }

            var result = AppServices.Run(() => AppServices.Planner.UpdateAutoBackupFolder(folderUri));
            if (!result.Success)
            {
                await DisplayAlertAsync("自动备份路径没有保存", result.Error ?? "请再试一次。", "好");
                return;
            }

            LoadSettings();
            await DisplayAlertAsync("自动备份路径已保存", "以后自动备份会保存到：\n" + AppServices.DescribeBackupFolder(folderUri, automatic: true), "好");
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("无法选择自动备份文件夹", ex.Message, "好");
        }
    }

    private async void OnResetAutoBackupPathClicked(object? sender, EventArgs e)
    {
        var result = AppServices.Run(() => AppServices.Planner.UpdateAutoBackupFolder(string.Empty));
        if (!result.Success)
        {
            await DisplayAlertAsync("没有恢复默认路径", result.Error ?? "请再试一次。", "好");
            return;
        }

        LoadSettings();
        await DisplayAlertAsync("已恢复自动默认路径", "自动备份将保存到应用专属文档目录下的“DueDone自动备份”文件夹。", "好");
    }

    private async void OnImportBackupClicked(object? sender, EventArgs e)
    {
        ImportBackupButton.IsEnabled = false;
        try
        {
            var picked = await FilePicker.Default.PickAsync(new PickOptions
            {
                PickerTitle = "选择DueDone可安排窗口备份文件"
            });
            if (picked is null)
            {
                return;
            }

            string text;
            await using (var stream = await picked.OpenReadAsync())
            {
                if (stream.Length > 128 * 1024 * 1024)
                {
                    await DisplayAlertAsync("无法导入", "备份文件过大（超过 128 MB），请确认选择的是DueDone备份。", "好");
                    return;
                }

                using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                text = await reader.ReadToEndAsync();
            }

            var parsed = MonthlyBackupCodec.Parse(text);
            if (!parsed.Success || parsed.Value is null)
            {
                await DisplayAlertAsync("无法导入这份文件", parsed.Error ?? "它不是有效的DueDone备份。", "好");
                return;
            }

            AppServices.ProcessDueReviewsSafely();
            var previewResult = AppServices.Run(() => AppServices.Planner.InspectMonthlyBackup(parsed.Value));
            if (!previewResult.Success || previewResult.Value is null)
            {
                await DisplayAlertAsync("无法导入这份备份", previewResult.Error ?? "备份内容未通过校验。", "好");
                return;
            }

            var preview = previewResult.Value;
            var rangeLabel = FormatRangeLabel(preview.RangeStart, preview.RangeEnd);
            var lockedNote = preview.LockedOrPastDayCount > 0
                ? $"\n另有 {preview.LockedOrPastDayCount} 天已结算或已过去，这些日期不会被修改。"
                : string.Empty;
            var reviewNote = preview.HasHistoryArchive
                ? $"永久历史档案：{preview.HistoryReviewCount} 天（按日期合并，较新的本地记录会保留，不会覆盖较新记录）" +
                  (preview.HasFutureEventHistory ? $"；未来事件历史：{preview.FutureEventHistoryCount} 条（合并保留）" : "") + "。"
                : preview.ReplacesReviews
                    ? $"旧版备份只含最近记录热数据：{preview.ReviewCount} 天（会更新最近记录，但不会删除永久历史档案）。"
                    : "这份旧备份不含记录快照，当前永久历史与最近记录保持不变。";
            var confirmed = await DisplayAlertAsync(
                "是否导入这份备份？",
                $"备份日期范围：{rangeLabel}\n共 {preview.BackupDayCount} 天、{preview.BackupItemCount} 项安排（已完成 {preview.CompletedItemCount} 项）。\n\n将按绝对日期恢复 {preview.ImportableDayCount} 个可编辑日期、{preview.ImportableItemCount} 项安排；备份日期范围内、备份中没有的其他可编辑日期会被清空。\n备份范围外日期、已结算/过去日期的日程和全局设置保持不变。{lockedNote}\n{(preview.ReplacesFutureReminders ? $"未来事件提醒：{preview.FutureReminderCount} 个（按备份恢复并替换当前未来提醒）。" : "这份旧备份不含未来事件提醒，现有未来提醒保持不变。")}\n{reviewNote}\n\n只有点“确认导入”才会修改数据。",
                "确认导入",
                "取消");
            if (!confirmed)
            {
                BackupStatusLabel.Text = "已取消导入，现有安排没有变化。";
                return;
            }

            var imported = AppServices.Run(() => AppServices.Planner.ImportMonthlyBackup(parsed.Value));
            if (!imported.Success || imported.Value is null)
            {
                BackupStatusLabel.Text = "导入失败：" + (imported.Error ?? "无法写入导入内容。");
                await DisplayAlertAsync("导入失败", imported.Error ?? "无法写入导入内容。", "好");
                return;
            }

            AppServices.NotifyExternalDataChanged();
            LoadSettings();
            var result = imported.Value;
            BackupStatusLabel.Text = $"最近导入：{DateTime.Now:HH:mm} · {result.ImportedDayCount} 天 / {result.ImportedItemCount} 项安排";
            var skippedNote = result.SkippedLockedDayCount > 0
                ? $"\n{result.SkippedLockedDayCount} 天已结算或已过去，没有修改。"
                : string.Empty;
            var historyNote = preview.HasHistoryArchive
                ? $"\n永久历史已按日期合并；当前共保留 {AppServices.Planner.GetHistoryReviews().Count} 天历史记录。"
                : preview.ReplacesReviews
                    ? $"\n旧版备份的最近记录热数据已载入，永久历史档案不会被删除。"
                    : "\n这份旧备份不含记录快照，永久历史保持不变。";
            await DisplayAlertAsync("导入完成", $"已按日期恢复 {rangeLabel} 的 {result.ImportedDayCount} 天、{result.ImportedItemCount} 项安排。{skippedNote}{historyNote}", "好");
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("导入失败", ex.Message, "好");
        }
        finally
        {
            ImportBackupButton.IsEnabled = true;
        }
    }

    private static string FormatRangeLabel(string start, string end)
    {
        static string FormatDate(string value) =>
            DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                ? $"{date:yyyy年M月d日}"
                : value;
        return $"{FormatDate(start)} – {FormatDate(end)}";
    }
}
