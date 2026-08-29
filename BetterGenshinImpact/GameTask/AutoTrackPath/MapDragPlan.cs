using System;
using System.Collections.Generic;

namespace BetterGenshinImpact.GameTask.AutoTrackPath;

internal readonly record struct MapDragPoint(double X, double Y);

internal sealed record MapDragPlan(
    int SentDeltaX,
    int SentDeltaY,
    int Steps,
    double StartX,
    double StartY,
    double EndX,
    double EndY,
    IReadOnlyList<MapDragPoint> Points);

internal static class MapDragPlanner
{
    private const double PixelsPerStep = 48d;
    private const double FastStepRatio = 0.42d;
    private const double FastDistanceRatio = 0.85d;

    public static MapDragPlan Create(int pixelDeltaX, int pixelDeltaY, int width, int height, double scale, Random random)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(scale);
        ArgumentNullException.ThrowIfNull(random);

        double expectedDeltaX = pixelDeltaX * scale;
        double expectedDeltaY = pixelDeltaY * scale;
        double edgePadding = Math.Max(8d * scale, 115d * scale);
        double minX = Math.Min(edgePadding, width / 2d);
        double maxX = Math.Max(minX, width - edgePadding);
        double minY = Math.Min(edgePadding, height / 2d);
        double maxY = Math.Max(minY, height - edgePadding);
        double availableX = Math.Max(0, maxX - minX);
        double availableY = Math.Max(0, maxY - minY);
        double dragRatioByX = expectedDeltaX == 0 ? 1 : availableX / Math.Abs(expectedDeltaX);
        double dragRatioByY = expectedDeltaY == 0 ? 1 : availableY / Math.Abs(expectedDeltaY);
        double dragRatio = Math.Min(1, Math.Min(dragRatioByX, dragRatioByY));
        double forbiddenWidth = 360d * scale;
        double forbiddenHeight = 400d * scale;
        double avoidPadding = Math.Max(4d, 6d * scale);

        int sentDeltaX = 0;
        int sentDeltaY = 0;
        double startX = Math.Clamp(width / 2d, minX, maxX);
        double startY = Math.Clamp(height / 2d, minY, maxY);
        double endX = startX;
        double endY = startY;
        var foundSafePlan = false;

        for (var attempt = 0; attempt < 12; attempt++)
        {
            sentDeltaX = (int)(pixelDeltaX * dragRatio);
            sentDeltaY = (int)(pixelDeltaY * dragRatio);
            double actualDeltaX = sentDeltaX * scale;
            double actualDeltaY = sentDeltaY * scale;
            double startMinX = Math.Max(minX, minX - actualDeltaX);
            double startMaxX = Math.Min(maxX, maxX - actualDeltaX);
            double startMinY = Math.Max(minY, minY - actualDeltaY);
            double startMaxY = Math.Min(maxY, maxY - actualDeltaY);
            if (startMinX > startMaxX || startMinY > startMaxY)
            {
                dragRatio *= 0.85d;
                continue;
            }

            double jitterX = (random.NextDouble() - 0.5d) * width / 12d;
            double jitterY = (random.NextDouble() - 0.5d) * height / 12d;
            double preferredX = width / 2d - actualDeltaX / 2d + jitterX;
            double preferredY = height / 2d - actualDeltaY / 2d + jitterY;
            if (TryPickSafeStart(
                    preferredX, preferredY,
                    startMinX, startMaxX, startMinY, startMaxY,
                    actualDeltaX, actualDeltaY,
                    minX, maxX, minY, maxY,
                    forbiddenWidth, forbiddenHeight, avoidPadding,
                    out startX, out startY))
            {
                endX = startX + actualDeltaX;
                endY = startY + actualDeltaY;
                foundSafePlan = true;
                break;
            }

            dragRatio *= 0.85d;
            sentDeltaX = 0;
            sentDeltaY = 0;
        }

        if (!foundSafePlan)
        {
            sentDeltaX = 0;
            sentDeltaY = 0;
            endX = startX;
            endY = startY;
        }

        double moveLength = Math.Sqrt(sentDeltaX * sentDeltaX + sentDeltaY * sentDeltaY);
        int steps = GetStepCount(moveLength);
        int[] stepX = GenerateSteps(sentDeltaX, steps);
        int[] stepY = GenerateSteps(sentDeltaY, steps);
        var points = new List<MapDragPoint>(steps);
        int movedX = 0;
        int movedY = 0;
        for (var i = 0; i < steps; i++)
        {
            movedX += stepX[i];
            movedY += stepY[i];
            points.Add(new MapDragPoint(startX + movedX * scale, startY + movedY * scale));
        }

        return new MapDragPlan(sentDeltaX, sentDeltaY, steps, startX, startY, endX, endY, points);
    }

    private static bool TryPickSafeStart(
        double preferredX, double preferredY,
        double startMinX, double startMaxX, double startMinY, double startMaxY,
        double deltaX, double deltaY,
        double safeMinX, double safeMaxX, double safeMinY, double safeMaxY,
        double forbiddenWidth, double forbiddenHeight, double avoidPadding,
        out double startX, out double startY)
    {
        startX = 0;
        startY = 0;
        double bestX = 0;
        double bestY = 0;
        double bestDistance = double.MaxValue;

        bool IsSafePoint(double x, double y) =>
            x >= safeMinX && x <= safeMaxX &&
            y >= safeMinY && y <= safeMaxY &&
            !(x < forbiddenWidth && y < forbiddenHeight);

        void TryCandidate(double x, double y)
        {
            x = Math.Clamp(x, startMinX, startMaxX);
            y = Math.Clamp(y, startMinY, startMaxY);
            if (!IsSafePoint(x, y) || !IsSafePoint(x + deltaX, y + deltaY))
            {
                return;
            }

            double distance = Math.Pow(x - preferredX, 2) + Math.Pow(y - preferredY, 2);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                bestX = x;
                bestY = y;
            }
        }

        double safeForbiddenX = forbiddenWidth + avoidPadding;
        double safeForbiddenY = forbiddenHeight + avoidPadding;
        double[] candidateXs = [preferredX, startMinX, startMaxX, safeForbiddenX, safeForbiddenX - deltaX];
        double[] candidateYs = [preferredY, startMinY, startMaxY, safeForbiddenY, safeForbiddenY - deltaY];
        foreach (double x in candidateXs)
        {
            foreach (double y in candidateYs)
            {
                TryCandidate(x, y);
            }
        }

        if (bestDistance == double.MaxValue)
        {
            return false;
        }

        startX = bestX;
        startY = bestY;
        return true;
    }

    private static int GetStepCount(double moveLength) =>
        moveLength <= 0 ? 3 : Math.Clamp((int)Math.Ceiling(moveLength / PixelsPerStep), 5, 60);

    private static int[] GenerateSteps(int delta, int steps)
    {
        if (steps <= 1)
        {
            return [delta];
        }

        var fastSteps = Math.Clamp((int)Math.Ceiling(steps * FastStepRatio), 1, steps);
        var slowSteps = steps - fastSteps;
        if (slowSteps == 0)
        {
            return DistributeSteps(delta, steps, _ => 1d);
        }

        var fastDelta = (int)Math.Round(delta * FastDistanceRatio);
        var fastPart = DistributeSteps(fastDelta, fastSteps, _ => 1d);
        var slowPart = DistributeSteps(delta - fastDelta, slowSteps, i =>
        {
            var t = slowSteps <= 1 ? 1d : i / (double)(slowSteps - 1);
            return 0.2d + 0.8d * Math.Cos(t * Math.PI / 2d);
        });

        var result = new int[steps];
        Array.Copy(fastPart, result, fastPart.Length);
        Array.Copy(slowPart, 0, result, fastPart.Length, slowPart.Length);
        return result;
    }

    private static int[] DistributeSteps(int delta, int steps, Func<int, double> weightFactory)
    {
        var result = new int[steps];
        var weights = new double[steps];
        var sum = 0d;
        for (var i = 0; i < steps; i++)
        {
            weights[i] = Math.Max(0.001d, weightFactory(i));
            sum += weights[i];
        }

        var remaining = delta;
        for (var i = 0; i < steps; i++)
        {
            result[i] = (int)(delta * weights[i] / sum);
            remaining -= result[i];
        }

        for (var i = 0; i < Math.Abs(remaining); i++)
        {
            result[i % steps] += remaining > 0 ? 1 : -1;
        }

        return result;
    }
}
