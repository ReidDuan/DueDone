// ============================================================================
// DueDone / Rixu · 文件职责与维护注释
// 运行维护说明（与 `运行维护说明.md` 配套）：
// Shell 导航壳：初始化 XAML 中注册的「今日 / 计划 / 记录 / 设置」四个底部标签。
// 维护要点：页面路由见 AppShell.xaml（today / plan / history / settings）。
// ============================================================================
namespace Rixu;

public partial class AppShell : Shell
{
    public AppShell()
    {
        InitializeComponent();
    }
}
