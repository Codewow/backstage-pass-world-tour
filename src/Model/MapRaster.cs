using System;
using System.Collections.Generic;

namespace BackstagePass.WorldTour.Model;

/// <summary>
/// Scanline-fills the country polygons into an index buffer (0 = sea, country.Index + 1 otherwise).
/// Pure code: the UI turns the buffer into a texture and re-colours it for hover/selection.
/// </summary>
public sealed class MapRaster
{
    public readonly int Width, Height;
    public readonly int[] Cells;          // row 0 = top (north)
    public readonly MapProjection Projection;

    public MapRaster(WorldData world, int width, int height)
    {
        Width = width; Height = height;
        Cells = new int[width * height];
        Projection = new MapProjection(width, height);
        var xs = new List<double>();
        foreach (var c in world.Countries)
        {
            if (c.Rings.Count == 0) continue;
            var (_, yTop) = Projection.ToMap(0, c.MaxY);
            var (_, yBot) = Projection.ToMap(0, c.MinY);
            int r0 = Math.Max(0, (int)Math.Floor(yTop)), r1 = Math.Min(height - 1, (int)Math.Ceiling(yBot));
            for (int row = r0; row <= r1; row++)
            {
                var (_, lat) = Projection.ToGeo(0, row + 0.5);
                xs.Clear();
                foreach (var ring in c.Rings)
                {
                    if (lat < ring.MinY || lat > ring.MaxY) continue;
                    int n = ring.X.Length;
                    for (int i = 0, j = n - 1; i < n; j = i++)
                    {
                        double yi = ring.Y[i], yj = ring.Y[j];
                        if ((yi > lat) != (yj > lat))
                            xs.Add(ring.X[i] + (lat - yi) * (ring.X[j] - ring.X[i]) / (yj - yi));
                    }
                }
                if (xs.Count < 2) continue;
                xs.Sort();
                for (int k = 0; k + 1 < xs.Count; k += 2)
                {
                    var (xa, _) = Projection.ToMap(xs[k], lat);
                    var (xb, _) = Projection.ToMap(xs[k + 1], lat);
                    int a = Math.Max(0, (int)Math.Round(xa)), b = Math.Min(width - 1, (int)Math.Round(xb) - 1);
                    for (int x = a; x <= b; x++) Cells[row * width + x] = c.Index + 1;
                }
            }
        }
    }

    /// <summary>Country index at a raster cell (row 0 = top), or -1 for sea / outside.</summary>
    public int At(int x, int y) => x < 0 || y < 0 || x >= Width || y >= Height ? -1 : Cells[y * Width + x] - 1;

    /// <summary>True when a land cell borders a different country or the sea.</summary>
    public bool IsBorder(int x, int y)
    {
        int v = At(x, y);
        if (v < 0) return false;
        return At(x - 1, y) != v || At(x + 1, y) != v || At(x, y - 1) != v || At(x, y + 1) != v;
    }
}
