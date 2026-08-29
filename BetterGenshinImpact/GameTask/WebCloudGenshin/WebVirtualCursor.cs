using System;

namespace BetterGenshinImpact.GameTask.WebCloudGenshin;

internal sealed class WebVirtualCursor
{
    private readonly object _lock = new();
    private double _x = 960;
    private double _y = 540;

    public (double X, double Y) Position
    {
        get
        {
            lock (_lock)
            {
                return (_x, _y);
            }
        }
    }

    public void Set(double x, double y)
    {
        lock (_lock)
        {
            _x = x;
            _y = y;
        }
    }

    public void Reset(double width, double height) => Set(width / 2d, height / 2d);

    public void MoveBy(double dx, double dy, double width, double height)
    {
        lock (_lock)
        {
            _x = Math.Clamp(_x + dx, 0, width);
            _y = Math.Clamp(_y + dy, 0, height);
        }
    }
}
