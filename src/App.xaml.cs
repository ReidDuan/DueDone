// ============================================================================
// DueDone / Rixu · 文件职责与维护注释
// 运行维护说明（与 `运行维护说明.md` 配套）：
// 应用入口（Application）：初始化 XAML 资源、固定浅色系统主题、调用 AppServices.Initialize，
// 按 PlannerSettings.UiStyle 应用启动调色板，并创建承载 AppShell 的主窗口。
// 维护要点：这里只做启动装配，不放日程/备份业务；新增全局服务时优先放在 Services。
// ============================================================================
using Rixu.Services;

namespace Rixu;

public partial class App : Application
{
    public App()
    {
        InitializeComponent();
        UserAppTheme = AppTheme.Light;
        AppServices.Initialize();
        ThemeService.ApplyStartup(this, AppServices.Planner.Data.Settings.UiStyle);
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        return new Window(new AppShell());
    }
}
