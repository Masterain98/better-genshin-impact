using BetterGenshinImpact.GameTask.AutoTrackPath;

namespace BetterGenshinImpact.UnitTest.GameTaskTests;

public class MapDragPlannerTests
{
    [Theory]
    [InlineData(900, -300, 1920, 1080, 1d)]
    [InlineData(-1600, 900, 2560, 1440, 4d / 3d)]
    [InlineData(4000, 0, 1920, 1080, 1d)]
    public void Create_ProducesBoundedExactPath(int dx, int dy, int width, int height, double scale)
    {
        var plan = MapDragPlanner.Create(dx, dy, width, height, scale, new Random(42));

        Assert.InRange(plan.Steps, 3, 60);
        Assert.Equal(plan.Steps, plan.Points.Count);
        Assert.Equal(plan.EndX, plan.Points[^1].X, 6);
        Assert.Equal(plan.EndY, plan.Points[^1].Y, 6);
        Assert.Equal(plan.SentDeltaX * scale, plan.EndX - plan.StartX, 6);
        Assert.Equal(plan.SentDeltaY * scale, plan.EndY - plan.StartY, 6);
        Assert.All(plan.Points, point =>
        {
            Assert.InRange(point.X, 0, width);
            Assert.InRange(point.Y, 0, height);
        });
    }

    [Fact]
    public void Create_ZeroDeltaStillProducesStablePlan()
    {
        var plan = MapDragPlanner.Create(0, 0, 1920, 1080, 1, new Random(7));

        Assert.Equal(3, plan.Steps);
        Assert.Equal(plan.StartX, plan.EndX);
        Assert.Equal(plan.StartY, plan.EndY);
        Assert.All(plan.Points, point => Assert.Equal(new MapDragPoint(plan.StartX, plan.StartY), point));
    }
}
