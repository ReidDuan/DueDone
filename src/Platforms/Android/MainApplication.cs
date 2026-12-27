// ============================================================================
// DueDone / Rixu · 文件职责与维护注释
// 运行维护说明（与 `运行维护说明.md` 配套）：
// MAUI Android Application 生成入口：通过 MauiApplication 创建 MauiProgram 定义的 App；通常无需修改。
// ============================================================================
using Android.App;
using Android.Runtime;

namespace Rixu;

[Application]
public class MainApplication : MauiApplication
{
	public MainApplication(IntPtr handle, JniHandleOwnership ownership)
		: base(handle, ownership)
	{
	}

	protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
}
