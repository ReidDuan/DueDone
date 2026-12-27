// ============================================================================
// DueDone / Rixu · 文件职责与维护注释
// 运行维护说明（与 `运行维护说明.md` 配套）：
// .NET MAUI 应用构建入口：注册 App 为根应用，仅在 DEBUG 下启用调试日志。
// 维护要点：项目不使用依赖注入容器；Core/Services 由 AppServices 静态装配。
// ============================================================================
using Microsoft.Extensions.Logging;

namespace Rixu;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<App>();

#if DEBUG
        builder.Logging.AddDebug();
#endif

        return builder.Build();
    }
}
