using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace BackstagePass.WorldTour.Model;

/// <summary>One polygon ring in degrees (lon = x, lat = y).</summary>
public sealed class Ring
{
    public float[] X, Y;
    public float MinX, MinY, MaxX, MaxY;

    public Ring(List<(float x, float y)> pts)
    {
        X = new float[pts.Count]; Y = new float[pts.Count];
        MinX = MinY = float.MaxValue; MaxX = MaxY = float.MinValue;
        for (int i = 0; i < pts.Count; i++)
        {
            X[i] = pts[i].x; Y[i] = pts[i].y;
            MinX = Math.Min(MinX, X[i]); MaxX = Math.Max(MaxX, X[i]);
            MinY = Math.Min(MinY, Y[i]); MaxY = Math.Max(MaxY, Y[i]);
        }
    }

    /// <summary>Even-odd crossing test (a point inside a hole crosses an even number of edges overall).</summary>
    public bool Crosses(double px, double py)
    {
        bool inside = false;
        int n = X.Length;
        for (int i = 0, j = n - 1; i < n; j = i++)
        {
            double xi = X[i], yi = Y[i], xj = X[j], yj = Y[j];
            if ((yi > py) != (yj > py) && px < (xj - xi) * (py - yi) / (yj - yi) + xi)
                inside = !inside;
        }
        return inside;
    }
}

public sealed class Country
{
    public int Index;
    public string Code, Name, Region, Continent;
    public double LabelLon, LabelLat;
    public readonly List<Ring> Rings = new();
    public float MinX = float.MaxValue, MinY = float.MaxValue, MaxX = float.MinValue, MaxY = float.MinValue;

    public bool Contains(double lon, double lat)
    {
        if (lon < MinX || lon > MaxX || lat < MinY || lat > MaxY) return false;
        bool inside = false;
        foreach (var r in Rings)
            if (lon >= r.MinX && lon <= r.MaxX && lat >= r.MinY && lat <= r.MaxY && r.Crosses(lon, lat))
                inside = !inside;
        return inside;
    }

    public override string ToString() => $"{Name} ({Code})";
}

public sealed class City
{
    public string Name, CountryCode;
    public double Lon, Lat;
    public long Population;
    public override string ToString() => $"{Name}, {CountryCode}";
}

/// <summary>Country outlines and cities (Natural Earth, public domain), parsed from the baked world.txt.</summary>
public sealed class WorldData
{
    public readonly List<Country> Countries = new();
    public readonly List<City> Cities = new();
    readonly Dictionary<string, Country> _byCode = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, List<City>> _citiesByCode = new(StringComparer.OrdinalIgnoreCase);

    public Country Get(string code) => code != null && _byCode.TryGetValue(code, out var c) ? c : null;

    /// <summary>Cities of a country, largest first.</summary>
    public IReadOnlyList<City> CitiesOf(string code) =>
        code != null && _citiesByCode.TryGetValue(code, out var l) ? l : (IReadOnlyList<City>)Array.Empty<City>();

    /// <summary>The country containing a point, or null (ocean). Pure point-in-polygon test.</summary>
    public Country CountryAt(double lon, double lat)
    {
        foreach (var c in Countries)
            if (c.Contains(lon, lat)) return c;
        return null;
    }

    public static WorldData Parse(TextReader reader)
    {
        var w = new WorldData();
        Country cur = null;
        string line;
        var inv = CultureInfo.InvariantCulture;
        while ((line = reader.ReadLine()) != null)
        {
            if (line.Length < 2 || line[0] == '#') continue;
            var f = line.Split('|');
            switch (f[0])
            {
                case "C":
                    cur = new Country
                    {
                        Index = w.Countries.Count, Code = f[1], Name = f[2], Region = f[3], Continent = f[4],
                        LabelLon = double.Parse(f[5], inv), LabelLat = double.Parse(f[6], inv),
                    };
                    w.Countries.Add(cur);
                    w._byCode[cur.Code] = cur;
                    break;
                case "R":
                    if (cur == null) break;
                    var pts = new List<(float, float)>();
                    foreach (var p in f[1].Split(' ', StringSplitOptions.RemoveEmptyEntries))
                    {
                        int k = p.IndexOf(',');
                        pts.Add((float.Parse(p.AsSpan(0, k), NumberStyles.Float, inv), float.Parse(p.AsSpan(k + 1), NumberStyles.Float, inv)));
                    }
                    if (pts.Count < 3) break;
                    var ring = new Ring(pts);
                    cur.Rings.Add(ring);
                    cur.MinX = Math.Min(cur.MinX, ring.MinX); cur.MaxX = Math.Max(cur.MaxX, ring.MaxX);
                    cur.MinY = Math.Min(cur.MinY, ring.MinY); cur.MaxY = Math.Max(cur.MaxY, ring.MaxY);
                    break;
                case "T":
                    var city = new City
                    {
                        Name = f[1], CountryCode = f[2], Lon = double.Parse(f[3], inv), Lat = double.Parse(f[4], inv),
                        Population = long.Parse(f[5], inv),
                    };
                    w.Cities.Add(city);
                    if (!w._citiesByCode.TryGetValue(city.CountryCode, out var list)) w._citiesByCode[city.CountryCode] = list = new List<City>();
                    list.Add(city);
                    break;
            }
        }
        foreach (var l in w._citiesByCode.Values)
            l.Sort((a, b) => b.Population != a.Population ? b.Population.CompareTo(a.Population) : string.CompareOrdinal(a.Name, b.Name));
        return w;
    }

    public static WorldData Load(string path)
    {
        using var r = new StreamReader(path);
        return Parse(r);
    }

    public static WorldData LoadEmbedded()
    {
        var asm = typeof(WorldData).Assembly;
        foreach (var n in asm.GetManifestResourceNames())
            if (n.EndsWith("world.txt", StringComparison.OrdinalIgnoreCase))
            {
                using var s = asm.GetManifestResourceStream(n);
                using var r = new StreamReader(s);
                return Parse(r);
            }
        throw new InvalidOperationException("embedded world.txt missing");
    }
}

public static class Geo
{
    public const double EarthRadiusKm = 6371.0;

    public static double DistanceKm(double lon1, double lat1, double lon2, double lat2)
    {
        double r = Math.PI / 180;
        double dLat = (lat2 - lat1) * r, dLon = (lon2 - lon1) * r;
        double a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) + Math.Cos(lat1 * r) * Math.Cos(lat2 * r) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return 2 * EarthRadiusKm * Math.Asin(Math.Min(1, Math.Sqrt(a)));
    }

    /// <summary>Spherical mean of points (handles the date line).</summary>
    public static (double lon, double lat) Centroid(IEnumerable<(double lon, double lat)> pts)
    {
        double x = 0, y = 0, z = 0; int n = 0;
        double r = Math.PI / 180;
        foreach (var (lon, lat) in pts)
        {
            x += Math.Cos(lat * r) * Math.Cos(lon * r);
            y += Math.Cos(lat * r) * Math.Sin(lon * r);
            z += Math.Sin(lat * r);
            n++;
        }
        if (n == 0) return (0, 0);
        return (Math.Atan2(y, x) / r, Math.Atan2(z, Math.Sqrt(x * x + y * y)) / r);
    }
}

/// <summary>Equirectangular projection of the map area (lon -180..180, lat MaxLat..MinLat) onto a W x H rectangle.</summary>
public readonly struct MapProjection
{
    public const double MaxLat = 84, MinLat = -58;
    public readonly double Width, Height;
    public MapProjection(double width, double height) { Width = width; Height = height; }

    public (double x, double y) ToMap(double lon, double lat) =>
        ((lon + 180) / 360 * Width, (MaxLat - lat) / (MaxLat - MinLat) * Height);

    public (double lon, double lat) ToGeo(double x, double y) =>
        (x / Width * 360 - 180, MaxLat - y / Height * (MaxLat - MinLat));
}
