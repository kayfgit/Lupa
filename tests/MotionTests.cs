using Xunit;

public class MotionTests
{
    const double Frame = 1 / 60.0;

    [Fact]
    public void ReachesItsTargetQuicklyWithoutOvershooting()
    {
        var motion = new Motion { TargetLevel = 2, TargetOpacity = 1 };
        double previous = motion.Level;
        int frames = 0;
        while (motion.Moving)
        {
            motion.Step(Frame);
            Assert.InRange(motion.Level, previous, 2);
            previous = motion.Level;
            Assert.True(++frames < 30, "should settle within half a second");
        }
        Assert.Equal(2, motion.Level);
        Assert.Equal(1, motion.Opacity);
    }

    [Fact]
    public void LooksTheSameAtAnyRefreshRate()
    {
        var slow = new Motion { TargetLevel = 8 };
        var fast = new Motion { TargetLevel = 8 };
        slow.Step(Frame);
        for (int i = 0; i < 4; i++) fast.Step(Frame / 4);
        Assert.Equal(slow.Level, fast.Level, 6);
    }

    [Fact]
    public void ChangingTargetMidwayContinuesFromWhereItIs()
    {
        var motion = new Motion { TargetLevel = 4 };
        motion.Step(Frame);
        double midway = motion.Level;
        motion.TargetLevel = 1;
        Assert.Equal(midway, motion.Level);
        motion.Step(Frame);
        Assert.InRange(motion.Level, 1, midway);
    }

    [Fact]
    public void FinishJumpsToTheEnd()
    {
        var motion = new Motion { TargetLevel = 5, TargetOpacity = 1 };
        motion.Finish();
        Assert.False(motion.Moving);
    }
}
