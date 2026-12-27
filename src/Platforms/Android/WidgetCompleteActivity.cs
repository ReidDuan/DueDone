// ============================================================================
// DueDone / Rixu · 文件职责与维护注释
// 小部件任务的 1 秒长按确认 Activity（透明弹窗主题）：点小部件任意任务行打开，
// 显示任务标题与圆形完成键；必须按住满 1000ms 才会调用 AppServices 切换完成状态，
// 松手过早/滑出/返回均不写数据。成功后播放勾选弹跳+星芒+震动并短暂停留，给出明确“爽感”反馈。
// ============================================================================
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.OS;
using Android.Views;
using Android.Widget;
using Rixu.Core;
using Rixu.Services;
using Color = Android.Graphics.Color;

// Vibrator/VibratorService has API-26/platform-deprecation analyzer warnings even though
// the code branches on Build.VERSION.SdkInt and keeps a pre-26 fallback. Haptics are optional.
#pragma warning disable CA1416, CA1422

namespace Rixu;

[Activity(
    Theme = "@style/WidgetLongPressTheme",
    ExcludeFromRecents = true,
    LaunchMode = LaunchMode.SingleTop,
    NoHistory = true,
    TaskAffinity = "rixu.widget.overlay",
    Exported = false)]
public sealed class WidgetCompleteActivity : Activity
{
    public const string ActionOpen = "Rixu.action.WIDGET_LONG_PRESS_COMPLETE";
    public const string ExtraDate = "rixu.widget.date";
    public const string ExtraItemId = "rixu.widget.item_id";

    private readonly Handler _handler = new(Looper.MainLooper!);
    private WidgetHoldCheckView? _checkView;
    private TextView? _hintView;
    private TextView? _secondaryView;
    private DateOnly _date;
    private string _itemId = string.Empty;
    private bool _wasCompleted;
    private bool _finishPosted;
    private Color _accentColor;
    private Color _titleColor;
    private Color _mutedColor;
    private Color _checkOnAccent;
    private Color _cardColor;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        Window?.SetBackgroundDrawable(new ColorDrawable(Color.Transparent));
        if (Window is not null)
        {
            Window.AddFlags(WindowManagerFlags.DimBehind);
            Window.SetDimAmount(0.54f);
        }

        var dateKey = Intent?.GetStringExtra(ExtraDate);
        var itemId = Intent?.GetStringExtra(ExtraItemId);
        if (string.IsNullOrWhiteSpace(dateKey) || string.IsNullOrWhiteSpace(itemId)
            || !DateOnly.TryParseExact(dateKey, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var date))
        {
            Finish();
            return;
        }

        try
        {
            AppServices.Initialize();
            AppServices.ReloadFromStorage();
            var planner = AppServices.Planner;
            if (date != planner.Today)
            {
                Toast.MakeText(this, "今天的清单已更新，请回到小部件重新查看", ToastLength.Short)?.Show();
                TodayTaskWidget.RefreshAll(Android.App.Application.Context);
                Finish();
                return;
            }

            var item = planner.GetItemsForDisplay(date).FirstOrDefault(candidate => candidate.Id == itemId);
            if (item is null)
            {
                Toast.MakeText(this, "这项任务已被修改或不存在，请重新查看小部件", ToastLength.Short)?.Show();
                TodayTaskWidget.RefreshAll(Android.App.Application.Context);
                Finish();
                return;
            }

            _date = date;
            _itemId = item.Id;
            _wasCompleted = item.IsCompleted;
            BuildUi(item.Title, planner.Data.Settings.UiStyle);
        }
        catch (Exception)
        {
            Toast.MakeText(this, "暂时无法读取今天的任务，请打开 DueDone 后再试", ToastLength.Short)?.Show();
            Finish();
        }
    }

    private int Dp(float value) => (int)Math.Round(value * (Resources?.DisplayMetrics?.Density ?? 1f));

    private void BuildUi(string title, string? style)
    {
        var normalized = UiStyleIds.Normalize(style);
        var night = normalized == UiStyleIds.Night;
        var cool = normalized == UiStyleIds.Cool;
        var palette = TodayTaskWidget.PaletteFor(normalized);
        _accentColor = palette.AccentColor;
        _titleColor = palette.TitleColor;
        _mutedColor = palette.MutedColor;
        _checkOnAccent = night ? Color.ParseColor("#173F37") : Color.White;
        _cardColor = Color.ParseColor(night ? "#182126" : cool ? "#F2F7FB" : "#FAF7F2");
        var borderColor = Color.ParseColor(night ? "#2C433D" : cool ? "#D9E3EC" : "#E8DED1");
        var accent = _accentColor;
        var titleColor = _titleColor;
        var muted = _mutedColor;
        var sparkColor = night ? Color.ParseColor("#F3D29C") : Color.ParseColor("#E7A43B");

        var root = new FrameLayout(this)
        {
            Clickable = true
        };
        root.Click += (_, _) => Finish();
        SetContentView(root);

        var card = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical,
            Clickable = true
        };
        card.SetGravity(GravityFlags.CenterHorizontal);
        card.SetPadding(Dp(22), Dp(22), Dp(22), Dp(18));
        var bg = new GradientDrawable();
        bg.SetShape(ShapeType.Rectangle);
        bg.SetColor(_cardColor);
        bg.SetCornerRadius(Dp(30));
        bg.SetStroke(Dp(1), borderColor);
        card.Background = bg;
        card.Elevation = Dp(18);
        var cardParams = new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            Gravity = GravityFlags.Center,
            LeftMargin = Dp(24),
            RightMargin = Dp(24)
        };
        root.AddView(card, cardParams);

        var brand = new TextView(this)
        {
            Text = "DueDone · 今日任务",
            TextSize = 13,
            Gravity = GravityFlags.CenterHorizontal
        };
        brand.SetTextColor(accent);
        brand.SetTypeface(Typeface.Create("sans-serif-medium", TypefaceStyle.Bold), TypefaceStyle.Bold);
        brand.LetterSpacing = 0.06f;
        card.AddView(brand, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));

        var titleView = new TextView(this)
        {
            Text = title,
            TextSize = 23,
            Gravity = GravityFlags.CenterHorizontal,
            Ellipsize = Android.Text.TextUtils.TruncateAt.End
        };
        titleView.SetMaxLines(2);
        titleView.SetTextColor(titleColor);
        titleView.SetTypeface(Typeface.Create("sans-serif-medium", TypefaceStyle.Bold), TypefaceStyle.Bold);
        card.AddView(titleView, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Dp(10)
        });

        var instruction = new TextView(this)
        {
            Text = _wasCompleted
                ? "这项已经完成。按住 1 秒，可恢复为未完成"
                : "松手太早不会改变任务，按住 1 秒才有效",
            TextSize = 13,
            Gravity = GravityFlags.CenterHorizontal
        };
        instruction.SetTextColor(muted);
        card.AddView(instruction, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Dp(8)
        });
        _secondaryView = instruction;

        _checkView = new WidgetHoldCheckView(this, _accentColor, _checkOnAccent, sparkColor);
        card.AddView(_checkView, new LinearLayout.LayoutParams(Dp(186), Dp(186))
        {
            Gravity = GravityFlags.CenterHorizontal,
            TopMargin = Dp(5)
        });

        _hintView = new TextView(this)
        {
            Text = _wasCompleted ? "按住 1 秒，恢复未完成" : "按住 1 秒完成",
            TextSize = 18,
            Gravity = GravityFlags.CenterHorizontal
        };
        _hintView.SetTextColor(accent);
        _hintView.SetTypeface(Typeface.Create("sans-serif-medium", TypefaceStyle.Bold), TypefaceStyle.Bold);
        card.AddView(_hintView, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Dp(2)
        });

        var cancel = new TextView(this)
        {
            Text = "取消",
            TextSize = 14,
            Gravity = GravityFlags.CenterHorizontal,
            Clickable = true
        };
        cancel.SetTextColor(muted);
        cancel.SetPadding(Dp(18), Dp(12), Dp(18), Dp(12));
        cancel.Click += (_, _) => Finish();
        card.AddView(cancel, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
        {
            Gravity = GravityFlags.CenterHorizontal,
            TopMargin = Dp(4)
        });

        _checkView.HoldStarted += OnHoldStarted;
        _checkView.HoldCancelled += OnHoldCancelled;
        _checkView.HoldCompleted += OnHoldCompleted;
        _checkView.MilestoneReached += _ => VibrateShort(16);
    }

    private void OnHoldStarted()
    {
        if (_finishPosted || _hintView is null || _secondaryView is null)
        {
            return;
        }

        _hintView.Text = "继续按住，不要松手…";
        _secondaryView.Text = "按满 1 秒，圆环填满才会生效";
    }

    private void OnHoldCancelled()
    {
        if (_finishPosted || _hintView is null || _secondaryView is null)
        {
            return;
        }

        _hintView.Text = "松手太早啦，再按满 1 秒";
        _secondaryView.Text = _wasCompleted
            ? "任务没有变化，还是已完成"
            : "任务没有变化，还是未完成";
    }

    private void OnHoldCompleted()
    {
        if (_finishPosted || _hintView is null || _secondaryView is null || _checkView is null)
        {
            return;
        }

        var planner = AppServices.Planner;
        OperationResult result;
        try
        {
            result = AppServices.Run(() => planner.ToggleItem(_date, _itemId));
        }
        catch (Exception)
        {
            result = OperationResult.Fail("暂时无法保存，请再试一次。");
        }

        if (!result.Success)
        {
            _checkView.ResetAfterFailure();
            _hintView.Text = "没能保存，请再试一次";
            _secondaryView.Text = result.Error ?? "任务没有改变。";
            VibrateShort(24);
            return;
        }

        AppServices.NotifyExternalDataChanged();
        // Always use the Application context for AppWidgetManager: an Activity-bound
        // connection is leaked/invalidated as soon as this transparent overlay finishes.
        TodayTaskWidget.RefreshAll(Android.App.Application.Context);
        var items = planner.GetItemsForDisplay(_date);
        var updated = items.FirstOrDefault(candidate => candidate.Id == _itemId);
        var nowCompleted = updated?.IsCompleted ?? !_wasCompleted;
        var done = items.Count(item => item.IsCompleted);
        var total = items.Count;

        _finishPosted = true;
        _checkView.PlaySuccess();
        _hintView.SetTextColor(_accentColor);
        if (nowCompleted)
        {
            _hintView.Text = "太棒了，又完成一件！";
            _secondaryView.Text = total > 0 && done >= total
                ? $"今天的 {total} 项全部完成，满分！"
                : $"今天已完成 {done} / {total}，继续从容向前。";
            VibrateSuccess();
            _handler.PostDelayed(FinishAfterSuccess, 1150);
        }
        else
        {
            _hintView.Text = "已恢复为未完成";
            _secondaryView.Text = "没关系，按自己的节奏来。";
            VibrateShort(36);
            _handler.PostDelayed(FinishAfterSuccess, 900);
        }
    }

    private void FinishAfterSuccess()
    {
        if (!IsFinishing && !IsDestroyed)
        {
            Finish();
        }
    }

    private void VibrateShort(int milliseconds)
    {
        try
        {
            var vibrator = GetSystemService(VibratorService) as Vibrator;
            if (vibrator is null)
            {
                return;
            }

            if (Build.VERSION.SdkInt >= BuildVersionCodes.O)
            {
                vibrator.Vibrate(VibrationEffect.CreateOneShot(milliseconds, VibrationEffect.DefaultAmplitude));
            }
            else
            {
                vibrator.Vibrate(milliseconds);
            }
        }
        catch (Exception)
        {
            // Haptic feedback is optional; completion must still work when vibration is restricted.
        }
    }

    private void VibrateSuccess()
    {
        try
        {
            var vibrator = GetSystemService(VibratorService) as Vibrator;
            if (vibrator is null)
            {
                return;
            }

            var timings = new long[] { 0, 35, 40, 90 };
            if (Build.VERSION.SdkInt >= BuildVersionCodes.O)
            {
                vibrator.Vibrate(VibrationEffect.CreateWaveform(timings, new[] { 0, 170, 110, 255 }, -1));
            }
            else
            {
                vibrator.Vibrate(timings, -1);
            }
        }
        catch (Exception)
        {
            // Vibration is a delight layer, never a prerequisite for saving completion.
        }
    }

    protected override void OnPause()
    {
        if (_checkView is not null && !_checkView.IsSuccess)
        {
            _checkView.CancelHold();
        }

        base.OnPause();
    }

    protected override void OnDestroy()
    {
        _handler.RemoveCallbacksAndMessages(null);
        base.OnDestroy();
    }
}
