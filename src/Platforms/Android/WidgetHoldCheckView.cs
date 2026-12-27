// ============================================================================
// DueDone / Rixu · 文件职责与维护注释
// 小部件长按完成的专用绘制控件：按住圆环 1 秒，进度环从 0 填满；
// 松手过早/滑出会取消且不写数据；填满时触发 HoldCompleted，成功后播放勾选弹跳与星芒粒子。
// 维护要点：RequiredHoldMs=1000 是防误触核心；触摸取消必须重置进度并移除回调，避免自动完成。
// ============================================================================
using Android.Content;
using Android.Graphics;
using Android.OS;
using Android.Views;
using AndroidPath = Android.Graphics.Path;
using Canvas = Android.Graphics.Canvas;
using Color = Android.Graphics.Color;
using MotionEvent = Android.Views.MotionEvent;
using Paint = Android.Graphics.Paint;
using RectF = Android.Graphics.RectF;
using View = Android.Views.View;

namespace Rixu;

public sealed class WidgetHoldCheckView : View
{
    public const long RequiredHoldMs = 1000;
    private readonly Handler _handler = new(Looper.MainLooper!);
    private readonly Paint _track = new(PaintFlags.AntiAlias);
    private readonly Paint _progressPaint = new(PaintFlags.AntiAlias);
    private readonly Paint _inner = new(PaintFlags.AntiAlias);
    private readonly Paint _check = new(PaintFlags.AntiAlias);
    private readonly Paint _spark = new(PaintFlags.AntiAlias);
    private readonly Action _tickAction;
    private readonly Color _accent;
    private readonly Color _checkOnAccent;
    private readonly Color _sparkColor;
    private readonly int _accentR;
    private readonly int _accentG;
    private readonly int _accentB;
    private readonly int _sparkR;
    private readonly int _sparkG;
    private readonly int _sparkB;
    private readonly float _density;
    private long _pressStartedAt;
    private long _successStartedAt;
    private bool _pressing;
    private bool _completedFired;
    private bool _success;
    private float _progress;
    private float _burst;
    private int _lastMilestone;

    public event Action? HoldStarted;
    public event Action? HoldCancelled;
    public event Action? HoldCompleted;
    public event Action<int>? MilestoneReached;

    public WidgetHoldCheckView(Context context, Color accent, Color checkOnAccent, Color sparkColor) : base(context)
    {
        _accent = accent;
        _checkOnAccent = checkOnAccent;
        _sparkColor = sparkColor;
        var accentArgb = accent.ToArgb();
        _accentR = (accentArgb >> 16) & 0xFF;
        _accentG = (accentArgb >> 8) & 0xFF;
        _accentB = accentArgb & 0xFF;
        var sparkArgb = sparkColor.ToArgb();
        _sparkR = (sparkArgb >> 16) & 0xFF;
        _sparkG = (sparkArgb >> 8) & 0xFF;
        _sparkB = sparkArgb & 0xFF;
        _density = Resources?.DisplayMetrics?.Density ?? 1f;
        _tickAction = Tick;
        _track.SetStyle(Paint.Style.Stroke);
        _track.StrokeWidth = Dp(8);
        _track.StrokeCap = Paint.Cap.Round;
        _track.Color = new Color(Color.Argb(92, _accentR, _accentG, _accentB));
        _progressPaint.SetStyle(Paint.Style.Stroke);
        _progressPaint.StrokeWidth = Dp(8);
        _progressPaint.StrokeCap = Paint.Cap.Round;
        _progressPaint.Color = accent;
        _inner.SetStyle(Paint.Style.Fill);
        _inner.Color = new Color(Color.Argb(18, _accentR, _accentG, _accentB));
        _check.SetStyle(Paint.Style.Stroke);
        _check.StrokeWidth = Dp(8);
        _check.StrokeCap = Paint.Cap.Round;
        _check.StrokeJoin = Paint.Join.Round;
        _check.Color = accent;
        _spark.SetStyle(Paint.Style.Fill);
        _spark.Color = sparkColor;
        Focusable = true;
        Clickable = true;
        ContentDescription = "按住 1 秒完成任务";
    }

    public bool IsSuccess => _success;

    private float Dp(float value) => value * _density;

    public override bool OnTouchEvent(MotionEvent? e)
    {
        if (e is null || _success)
        {
            return true;
        }

        switch (e.ActionMasked)
        {
            case MotionEventActions.Down:
                BeginHold();
                return true;
            case MotionEventActions.Move:
                if (_pressing && e.ActionMasked == MotionEventActions.Move)
                {
                    var dx = e.GetX() - Width / 2f;
                    var dy = e.GetY() - Height / 2f;
                    var limit = Math.Min(Width, Height) * 0.48f;
                    if (dx * dx + dy * dy > limit * limit)
                    {
                        CancelHold();
                    }
                }
                return true;
            case MotionEventActions.Up:
            case MotionEventActions.Cancel:
                if (_pressing && !_completedFired)
                {
                    CancelHold();
                }
                return true;
            default:
                return true;
        }
    }

    public void BeginHold()
    {
        if (_success || _pressing)
        {
            return;
        }

        _pressing = true;
        _progress = 0;
        _lastMilestone = 0;
        _pressStartedAt = SystemClock.UptimeMillis();
        HoldStarted?.Invoke();
        PerformHapticFeedback(FeedbackConstants.VirtualKey);
        Invalidate();
        _handler.Post(_tickAction);
    }

    private void Tick()
    {
        if (_pressing)
        {
            var elapsed = SystemClock.UptimeMillis() - _pressStartedAt;
            _progress = Math.Min(1f, elapsed / (float)RequiredHoldMs);
            var milestone = (int)Math.Floor(_progress * 4f);
            if (milestone > _lastMilestone && milestone < 4)
            {
                _lastMilestone = milestone;
                MilestoneReached?.Invoke(milestone);
            }

            Invalidate();
            if (_progress >= 1f)
            {
                _pressing = false;
                _completedFired = true;
                _progress = 1f;
                // HoldCompleted may synchronously update data; do not schedule another tick.
                HoldCompleted?.Invoke();
                return;
            }

            _handler.PostDelayed(_tickAction, 16);
            return;
        }

        if (_success)
        {
            var elapsed = SystemClock.UptimeMillis() - _successStartedAt;
            _burst = Math.Min(1f, elapsed / 720f);
            Invalidate();
            if (_burst < 1f)
            {
                _handler.PostDelayed(_tickAction, 16);
            }
        }
    }

    public void CancelHold()
    {
        if (_success)
        {
            return;
        }

        _handler.RemoveCallbacks(_tickAction);
        _pressing = false;
        _completedFired = false;
        _progress = 0;
        _burst = 0;
        _lastMilestone = 0;
        HoldCancelled?.Invoke();
        Invalidate();
    }

    public void ResetAfterFailure(string? message = null)
    {
        _handler.RemoveCallbacks(_tickAction);
        _pressing = false;
        _completedFired = false;
        _success = false;
        _progress = 0;
        _burst = 0;
        _lastMilestone = 0;
        ContentDescription = message ?? "按住 1 秒完成任务";
        Invalidate();
    }

    public void PlaySuccess()
    {
        _handler.RemoveCallbacks(_tickAction);
        _pressing = false;
        _success = true;
        _completedFired = true;
        _progress = 1f;
        _burst = 0f;
        _successStartedAt = SystemClock.UptimeMillis();
        ContentDescription = "已完成";
        Invalidate();
        _handler.PostDelayed(_tickAction, 16);
    }

    protected override void OnDraw(Canvas? canvas)
    {
        base.OnDraw(canvas!);
        if (canvas is null || Width <= 0 || Height <= 0)
        {
            return;
        }

        var cx = Width / 2f;
        var cy = Height / 2f;
        var radius = Math.Min(Width, Height) * 0.34f;
        var rect = new RectF(cx - radius, cy - radius, cx + radius, cy + radius);
        canvas.DrawCircle(cx, cy, radius + Dp(3), _inner);

        if (_success)
        {
            _inner.Color = _accent;
            canvas.DrawCircle(cx, cy, radius, _inner);
        }
        else
        {
            canvas.DrawCircle(cx, cy, radius, _track);
            if (_progress > 0f)
            {
                canvas.DrawArc(rect, -90f, 360f * _progress, false, _progressPaint);
            }
        }

        var bounce = _success ? (float)(1f + 0.12f * Math.Sin(Math.Min(1f, _burst * 2.4f) * Math.PI)) : 1f;
        var s = radius * 0.43f * bounce;
        var checkColor = _success
            ? _checkOnAccent
            : new Color(Color.Argb((int)(110 + 145 * _progress), _accentR, _accentG, _accentB));
        _check.Color = checkColor;
        using var path = new AndroidPath();
        path.MoveTo(cx - s * 0.82f, cy + s * 0.02f);
        path.LineTo(cx - s * 0.18f, cy + s * 0.56f);
        path.LineTo(cx + s * 0.86f, cy - s * 0.55f);
        canvas.DrawPath(path, _check);

        if (_success && _burst < 1f)
        {
            var alpha = (int)(255 * (1f - _burst));
            _spark.Color = new Color(Color.Argb(alpha, _sparkR, _sparkG, _sparkB));
            for (var index = 0; index < 14; index++)
            {
                var angle = -Math.PI / 2 + index * (Math.PI * 2 / 14);
                var distance = radius * (1.08f + _burst * 0.42f) + (index % 2) * Dp(5) * _burst;
                var px = cx + (float)Math.Cos(angle) * distance;
                var py = cy + (float)Math.Sin(angle) * distance;
                var dot = Dp(index % 3 == 0 ? 3.2f : 2.1f) * (1f - _burst * 0.35f);
                canvas.DrawCircle(px, py, dot, _spark);
            }
        }
    }

    protected override void OnDetachedFromWindow()
    {
        _handler.RemoveCallbacks(_tickAction);
        base.OnDetachedFromWindow();
    }
}
