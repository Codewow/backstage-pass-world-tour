using System;
using System.Collections.Generic;
using System.Linq;

namespace BackstagePass.WorldTour.Model;

public enum NavDir { Left, Right, Up, Down }

/// <summary>
/// Controller navigation on the world map: from one point (a country's label point or a tour stop) to the best
/// neighbour in a direction. Points are map coordinates (x grows east, y grows south).
/// </summary>
public static class MapNav
{
    /// <summary>
    /// The point to move to from <paramref name="from"/> in direction <paramref name="dir"/>, or -1 if there is none.
    /// Candidates must lie within about 63 degrees of the direction; straighter and nearer wins. With
    /// <paramref name="wrapWidth"/> &gt; 0, left/right also look across the date line.
    /// </summary>
    public static int Step(IReadOnlyList<(double x, double y)> pts, int from, NavDir dir, double wrapWidth = 0)
    {
        if (pts == null || pts.Count == 0) return -1;
        if (from < 0 || from >= pts.Count) return 0;
        double ux = dir == NavDir.Left ? -1 : dir == NavDir.Right ? 1 : 0;
        double uy = dir == NavDir.Up ? -1 : dir == NavDir.Down ? 1 : 0;
        bool horizontal = uy == 0;
        var p = pts[from];
        int best = -1;
        double bestScore = double.MaxValue;
        for (int i = 0; i < pts.Count; i++)
        {
            if (i == from) continue;
            for (int k = -1; k <= 1; k++)
            {
                if (k != 0 && !(horizontal && wrapWidth > 0)) continue;
                double dx = pts[i].x + k * wrapWidth - p.x, dy = pts[i].y - p.y;
                double along = dx * ux + dy * uy;
                if (along <= 1e-9) continue;
                double perp = Math.Abs(dx * uy - dy * ux);
                if (perp > along * 2.0) continue;
                double score = along + perp * 2.0;
                if (score < bestScore - 1e-9 || (Math.Abs(score - bestScore) <= 1e-9 && i < best)) { bestScore = score; best = i; }
            }
        }
        return best;
    }

    /// <summary>Map points of every country (its label point), indexed like <see cref="WorldData.Countries"/>.</summary>
    public static List<(double x, double y)> CountryPoints(WorldData world, MapProjection proj) =>
        world.Countries.Select(c => proj.ToMap(c.LabelLon, c.LabelLat)).ToList();

    /// <summary>The world's regions ordered west to east by their countries' mean label longitude.</summary>
    public static List<string> RegionsWestToEast(WorldData world) =>
        world.Countries.Where(c => !string.IsNullOrEmpty(c.Region)).GroupBy(c => c.Region)
            .OrderBy(g => g.Average(c => c.LabelLon)).ThenBy(g => g.Key, StringComparer.Ordinal).Select(g => g.Key).ToList();

    /// <summary>The country a region jump lands on: the one with the most cities on file (ties: first in the data).</summary>
    public static int RegionAnchor(WorldData world, string region)
    {
        var counts = world.Cities.GroupBy(c => c.CountryCode).ToDictionary(g => g.Key, g => g.Count());
        var best = world.Countries.Where(c => c.Region == region)
            .OrderByDescending(c => counts.TryGetValue(c.Code, out var n) ? n : 0).ThenBy(c => c.Index).FirstOrDefault();
        return best?.Index ?? -1;
    }
}

/// <summary>Which rows of a long menu list are shown, so the selected row always has a row of context around it.</summary>
public static class ListWindow
{
    /// <summary>The first visible row after the selection moved to <paramref name="selected"/>.</summary>
    public static int Top(int count, int visible, int top, int selected, int margin = 1)
    {
        if (visible <= 0 || count <= visible) return 0;
        margin = Math.Max(0, Math.Min(margin, (visible - 1) / 2));
        top = Math.Clamp(top, 0, count - visible);
        if (selected < 0 || selected >= count) return top;
        if (selected < top + margin) top = selected - margin;
        else if (selected > top + visible - 1 - margin) top = selected - (visible - 1 - margin);
        return Math.Clamp(top, 0, count - visible);
    }

    /// <summary>Index <paramref name="i"/> wrapped into 0..n-1.</summary>
    public static int Wrap(int i, int n) => n <= 0 ? 0 : ((i % n) + n) % n;

    /// <summary>The step (-1, 0 or +1) a carousel made from <paramref name="old"/> to <paramref name="now"/> with wrapping.</summary>
    public static int StepOf(int old, int now, int n)
    {
        if (n <= 1 || old == now) return 0;
        if (Wrap(old + 1, n) == now) return 1;
        if (Wrap(old - 1, n) == now) return -1;
        return now > old ? 1 : -1;
    }
}
