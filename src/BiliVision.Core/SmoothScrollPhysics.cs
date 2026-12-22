namespace BiliVision.Core;

/// <summary>
/// Frame-rate-independent exponential smoothing and rapid-flick momentum physics
/// for discrete mouse-wheel scrolling driven on display vsync (60/120/144+ Hz).
/// </summary>
public sealed class SmoothScrollPhysics
{
    public const double Stiffness = 13.5;
    public const double SettleThreshold = 0.35;
    public const double StreakWindowSec = 0.18;
    public const double StreakResetSec = 0.22;
    public const int MaxStreak = 5;
    public const double StreakBoostPerStep = 0.14;

    private int _streak;
    private int _lastDir;
    private double _lastWheelSec = double.NegativeInfinity;

    public double CurrentOffset { get; private set; }
    public double TargetOffset { get; private set; }
    public bool IsAnimating { get; private set; }

    public void SyncFromExternal(double actualOffset)
    {
        CurrentOffset = actualOffset;
        TargetOffset = actualOffset;
        IsAnimating = false;
        _streak = 0;
    }

    public bool AddWheelDelta(
        int wheelDelta,
        double currentActualOffset,
        double viewportHeight,
        double scrollableHeight,
        double nowSec)
    {
        if (wheelDelta == 0 || scrollableHeight <= 0.5)
            return false;

        double notches = -wheelDelta / 120.0;
        double baseStep = Math.Clamp(viewportHeight * 0.17, 115.0, 185.0);
        int dir = notches > 0 ? 1 : -1;

        if (!IsAnimating)
        {
            CurrentOffset = currentActualOffset;
            TargetOffset = currentActualOffset;
        }

        if (_lastDir != 0 && dir != _lastDir)
        {
            _streak = 0;
            TargetOffset = CurrentOffset;
        }
        else if (nowSec - _lastWheelSec <= StreakWindowSec)
        {
            _streak = Math.Min(_streak + 1, MaxStreak);
        }
        else if (nowSec - _lastWheelSec >= StreakResetSec)
        {
            _streak = 0;
        }

        _lastDir = dir;
        _lastWheelSec = nowSec;

        double boost = 1.0 + _streak * StreakBoostPerStep;
        double nextTarget = Math.Clamp(TargetOffset + notches * baseStep * boost, 0.0, scrollableHeight);

        if (!IsAnimating && Math.Abs(nextTarget - CurrentOffset) < SettleThreshold)
            return false;

        TargetOffset = nextTarget;
        IsAnimating = true;
        return true;
    }

    public bool Step(double dtSec, double scrollableHeight)
    {
        if (!IsAnimating)
            return false;

        TargetOffset = Math.Clamp(TargetOffset, 0.0, Math.Max(0.0, scrollableHeight));
        double dt = Math.Clamp(dtSec, 0.001, 0.05);
        double alpha = 1.0 - Math.Exp(-Stiffness * dt);
        CurrentOffset += (TargetOffset - CurrentOffset) * alpha;

        if (Math.Abs(TargetOffset - CurrentOffset) < SettleThreshold)
        {
            CurrentOffset = TargetOffset;
            IsAnimating = false;
            return false;
        }

        return true;
    }
}
