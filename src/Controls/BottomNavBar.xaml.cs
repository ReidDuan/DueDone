// ============================================================================
// DueDone / Rixu · 文件职责与维护注释
// 应用内底部页面切换栏：围绕 Shell 路由 today / plan / history / settings 提供四个居中、
// 等宽的切换按钮；当前页按钮加粗并使用强调色，其余使用次要色。只负责导航与选中样式。
// 维护要点：WidthRequest=320 是四个按钮整体的窄栏宽度；按钮文字本身居中。
// ============================================================================
namespace Rixu.Controls;

public partial class BottomNavBar : ContentView
{
    public static readonly BindableProperty ActiveRouteProperty = BindableProperty.Create(
        nameof(ActiveRoute),
        typeof(string),
        typeof(BottomNavBar),
        string.Empty,
        propertyChanged: (bindable, _, _) => ((BottomNavBar)bindable).UpdateSelection());

    public BottomNavBar()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        UpdateSelection();
    }

    private void OnLoaded(object? sender, EventArgs e)
    {
        UpdateSelection();
#if ANDROID
        try
        {
            if (Handler?.PlatformView is Android.Views.View view)
            {
                var insets = AndroidX.Core.View.ViewCompat.GetRootWindowInsets(view);
                var bottomInsets = insets?.GetInsets(AndroidX.Core.View.WindowInsetsCompat.Type.NavigationBars());
                var bottomPixels = bottomInsets?.Bottom ?? 0;
                var density = view.Context?.Resources?.DisplayMetrics?.Density ?? 1f;
                if (density <= 0)
                {
                    density = 1f;
                }

                // The root page grid is edge-to-edge at the bottom. Keep the bar background
                // extending under the system gesture bar while padding the buttons above it.
                RootGrid.Padding = new Thickness(0, 0, 0, bottomPixels / density);
            }
        }
        catch
        {
            // Safe-area calculation is best-effort; the bar still works with default padding.
        }
#endif
    }

    /// <summary>today / plan / history / settings，决定哪个按钮显示为当前选中。</summary>
    public string ActiveRoute
    {
        get => (string)GetValue(ActiveRouteProperty);
        set => SetValue(ActiveRouteProperty, value);
    }

    private void UpdateSelection()
    {
        var active = ActiveRoute ?? string.Empty;
        Apply(TodayButton, string.Equals(active, "today", StringComparison.OrdinalIgnoreCase));
        Apply(PlanButton, string.Equals(active, "plan", StringComparison.OrdinalIgnoreCase));
        Apply(HistoryButton, string.Equals(active, "history", StringComparison.OrdinalIgnoreCase));
        Apply(SettingsButton, string.Equals(active, "settings", StringComparison.OrdinalIgnoreCase));
    }

    private static void Apply(Button button, bool selected)
    {
        button.FontAttributes = selected ? FontAttributes.Bold : FontAttributes.None;
        button.SetDynamicResource(Button.TextColorProperty, selected ? "Accent" : "Muted");
    }

    private async void OnTodayClicked(object? sender, EventArgs e) => await NavigateAsync("today");
    private async void OnPlanClicked(object? sender, EventArgs e) => await NavigateAsync("plan");
    private async void OnHistoryClicked(object? sender, EventArgs e) => await NavigateAsync("history");
    private async void OnSettingsClicked(object? sender, EventArgs e) => await NavigateAsync("settings");

    private async Task NavigateAsync(string route)
    {
        if (string.Equals(route, ActiveRoute, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        await Shell.Current.GoToAsync("//" + route);
    }
}
