using System;

// Moves the zoom level and the spotlight's opacity towards their targets, quickly at first and then
// settling. The target can change at any point (scrolling mid-animation) without a jump.
class Motion
{
    // Time for about two thirds of the remaining distance.
    const double SettleSeconds = 0.045;
    const double LevelTolerance = 0.002, OpacityTolerance = 0.01;

    public double Level = 1, Opacity;
    public double TargetLevel = 1, TargetOpacity;

    public bool Moving { get { return Level != TargetLevel || Opacity != TargetOpacity; } }

    public void Step(double seconds)
    {
        double part = 1 - Math.Exp(-Math.Max(0, seconds) / SettleSeconds);
        // Zoom is multiplied rather than added, so each step looks equally big at any level.
        Level *= Math.Pow(TargetLevel / Level, part);
        Opacity += (TargetOpacity - Opacity) * part;
        if (Math.Abs(Level / TargetLevel - 1) < LevelTolerance) Level = TargetLevel;
        if (Math.Abs(Opacity - TargetOpacity) < OpacityTolerance) Opacity = TargetOpacity;
    }

    public void Finish()
    {
        Level = TargetLevel;
        Opacity = TargetOpacity;
    }
}
