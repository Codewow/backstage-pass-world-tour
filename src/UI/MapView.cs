using System;
using System.Collections.Generic;
using System.Linq;
using BackstagePass.WorldTour.Model;
using UnityEngine;

namespace BackstagePass.WorldTour.UI;

/// <summary>World map texture rasterised from the Natural Earth country polygons, re-coloured for hover/selection.</summary>
internal sealed class MapView
{
    public const int TexW = 1280, TexH = 505;
    readonly WorldData _world;
    readonly MapRaster _raster;
    Texture2D _tex;
    Color32[] _pixels;
    Color32[] _baseColors;          // per country index
    readonly bool[] _border;
    int _hover = -2, _selected = -2, _origin = -2;
    HashSet<int> _visited = new(), _shownVisited;

    public MapView(WorldData world)
    {
        _world = world;
        _raster = new MapRaster(world, TexW, TexH);
        _border = new bool[TexW * TexH];
        for (int y = 0; y < TexH; y++) for (int x = 0; x < TexW; x++) _border[y * TexW + x] = _raster.IsBorder(x, y);
        _baseColors = new Color32[world.Countries.Count];
        foreach (var c in world.Countries)
        {
            // Muted land tones, slightly varied per region so regions read as groups.
            ulong h = Rng.Hash(c.Region ?? "");
            byte r = (byte)(70 + (int)(h % 30)), g = (byte)(84 + (int)((h >> 8) % 34)), b = (byte)(92 + (int)((h >> 16) % 30));
            _baseColors[c.Index] = new Color32(r, g, b, 255);
        }
    }

    public MapProjection Projection => _raster.Projection;

    /// <summary>Country index under a point of the drawn map rect (or -1).</summary>
    public int HitTest(Rect r, Vector2 mouse)
    {
        if (!r.Contains(mouse)) return -1;
        int x = (int)((mouse.x - r.x) / r.width * TexW), y = (int)((mouse.y - r.y) / r.height * TexH);
        return _raster.At(x, y);
    }

    public Vector2 ToScreen(Rect r, double lon, double lat)
    {
        var (x, y) = _raster.Projection.ToMap(lon, lat);
        return new Vector2(r.x + (float)(x / TexW) * r.width, r.y + (float)(y / TexH) * r.height);
    }

    public Texture2D Texture(int hover, int selected, int origin, HashSet<int> visited)
    {
        visited ??= _visited;
        if (_tex != null && hover == _hover && selected == _selected && origin == _origin && ReferenceEquals(visited, _shownVisited)) return _tex;
        _hover = hover; _selected = selected; _origin = origin; _shownVisited = visited;
        _pixels ??= new Color32[TexW * TexH];
        FillBase(_pixels, hover, selected, origin, visited);
        _tex = Upload(_tex, _pixels);
        return _tex;
    }

    void FillBase(Color32[] pixels, int hover, int selected, int origin, HashSet<int> visited)
    {
        var sea = new Color32(16, 26, 40, 255);
        var border = new Color32(22, 30, 38, 255);
        for (int y = 0; y < TexH; y++)
        {
            int row = (TexH - 1 - y) * TexW;   // texture rows go bottom-up
            for (int x = 0; x < TexW; x++)
            {
                int idx = _raster.Cells[y * TexW + x] - 1;
                Color32 c;
                if (idx < 0) c = sea;
                else if (_border[y * TexW + x]) c = border;
                else if (idx == selected) c = new Color32(255, 196, 64, 255);
                else if (idx == origin) c = new Color32(230, 120, 60, 255);
                else if (idx == hover) c = new Color32(120, 200, 255, 255);
                else if (visited.Contains(idx)) { var b = _baseColors[idx]; c = new Color32((byte)Math.Min(255, b.r + 40), (byte)Math.Min(255, b.g + 70), (byte)Math.Min(255, b.b + 20), 255); }
                else c = _baseColors[idx];
                pixels[row + x] = c;
            }
        }
    }

    static Texture2D Upload(Texture2D tex, Color32[] pixels)
    {
        if (tex == null)
        {
            tex = new Texture2D(TexW, TexH, TextureFormat.RGBA32, false);
            tex.filterMode = FilterMode.Bilinear;
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.hideFlags = HideFlags.HideAndDontSave;
        }
        tex.SetPixels32(pixels);
        tex.Apply(false);
        return tex;
    }

    // ------------------------------------------------------------------ composed map (native UI)

    /// <summary>A route point: 0 = locked, 1 = open, 2 = cleared.</summary>
    public readonly struct Pin
    {
        public readonly double Lon, Lat;
        public readonly int State;
        public Pin(double lon, double lat, int state) { Lon = lon; Lat = lat; State = state; }
    }

    Texture2D _composed;
    Color32[] _composedPixels, _basePixels;
    string _composedKey, _baseKey;

    /// <summary>
    /// The map with the route and its stops drawn in (a second texture, for the native UI where nothing can be drawn
    /// on top). <paramref name="highlight"/> is the index in <paramref name="pins"/> drawn larger, or -1.
    /// </summary>
    public Texture2D Composed(int hover, int selected, int origin, HashSet<int> visited, IList<Pin> pins, int highlight, bool connect = true)
    {
        visited ??= _visited;
        string key = $"{hover}|{selected}|{origin}|{string.Join(",", visited.OrderBy(i => i))}|{highlight}|{connect}|" +
                     (pins == null ? "" : string.Join(";", pins.Select(p => $"{p.Lon:F2},{p.Lat:F2},{p.State}")));
        if (_composed != null && key == _composedKey) return _composed;
        _composedKey = key;
        _composedPixels ??= new Color32[TexW * TexH];
        // The country colouring only changes with the selection/origin/visited set; the pins change more often.
        string baseKey = key.Substring(0, key.IndexOf('|', key.IndexOf('|', key.IndexOf('|', key.IndexOf('|') + 1) + 1) + 1));
        if (_basePixels == null || baseKey != _baseKey)
        {
            _basePixels ??= new Color32[TexW * TexH];
            FillBase(_basePixels, hover, selected, origin, visited);
            _baseKey = baseKey;
        }
        Array.Copy(_basePixels, _composedPixels, _basePixels.Length);
        if (pins != null && pins.Count > 0)
        {
            var gold = new Color32(255, 204, 77, 255);
            var dim = new Color32(255, 255, 255, 110);
            var grey = new Color32(140, 140, 150, 255);
            var green = new Color32(102, 255, 128, 255);
            if (connect)
                for (int i = 1; i < pins.Count; i++)
                {
                    var (ax, ay) = _raster.Projection.ToMap(pins[i - 1].Lon, pins[i - 1].Lat);
                    var (bx, by) = _raster.Projection.ToMap(pins[i].Lon, pins[i].Lat);
                    if (Math.Abs(ax - bx) > TexW / 2) continue;   // don't draw across the date line
                    Dotted(_composedPixels, ax, ay, bx, by, pins[i].State > 0 ? gold : dim);
                }
            for (int i = 0; i < pins.Count; i++)
            {
                if (i == highlight) continue;
                var (x, y) = _raster.Projection.ToMap(pins[i].Lon, pins[i].Lat);
                Dot(_composedPixels, x, y, 4, new Color32(10, 10, 14, 255));
                Dot(_composedPixels, x, y, 3, pins[i].State == 2 ? green : pins[i].State == 1 ? gold : grey);
            }
            if (highlight >= 0 && highlight < pins.Count)
            {
                var (x, y) = _raster.Projection.ToMap(pins[highlight].Lon, pins[highlight].Lat);
                Dot(_composedPixels, x, y, 9, new Color32(10, 10, 14, 255));
                Dot(_composedPixels, x, y, 8, new Color32(255, 255, 255, 255));
                Dot(_composedPixels, x, y, 5, pins[highlight].State == 2 ? green : pins[highlight].State == 1 ? gold : grey);
            }
        }
        _composed = Upload(_composed, _composedPixels);
        return _composed;
    }

    static void Dot(Color32[] px, double cx, double cy, int r, Color32 c)
    {
        int x0 = (int)Math.Round(cx), y0 = (int)Math.Round(cy);
        for (int dy = -r; dy <= r; dy++)
            for (int dx = -r; dx <= r; dx++)
            {
                if (dx * dx + dy * dy > r * r) continue;
                int x = x0 + dx, y = y0 + dy;
                if (x < 0 || y < 0 || x >= TexW || y >= TexH) continue;
                px[(TexH - 1 - y) * TexW + x] = c;
            }
    }

    static void Dotted(Color32[] px, double ax, double ay, double bx, double by, Color32 c)
    {
        double len = Math.Sqrt((bx - ax) * (bx - ax) + (by - ay) * (by - ay));
        int n = (int)Math.Max(2, len / 6);
        for (int k = 1; k < n; k++)
        {
            double t = k / (double)n;
            double x = ax + (bx - ax) * t, y = ay + (by - ay) * t;
            for (int dy = 0; dy < 2; dy++)
                for (int dx = 0; dx < 2; dx++)
                {
                    int xi = (int)x + dx, yi = (int)y + dy;
                    if (xi < 0 || yi < 0 || xi >= TexW || yi >= TexH) continue;
                    int i = (TexH - 1 - yi) * TexW + xi;
                    var b = px[i];
                    px[i] = new Color32((byte)((b.r * (255 - c.a) + c.r * c.a) / 255), (byte)((b.g * (255 - c.a) + c.g * c.a) / 255), (byte)((b.b * (255 - c.a) + c.b * c.a) / 255), 255);
                }
        }
    }

    /// <summary>Country index at a point given as 0..1 of the map's width/height from the top-left (or -1).</summary>
    public int CountryAtUv(double u, double v) => _raster.At((int)(u * TexW), (int)(v * TexH));

    /// <summary>The pin nearest to a 0..1 map point within <paramref name="maxPx"/> map pixels (or -1).</summary>
    public int PinAtUv(IList<Pin> pins, double u, double v, double maxPx = 14)
    {
        int best = -1; double bestD = maxPx * maxPx;
        for (int i = 0; i < (pins?.Count ?? 0); i++)
        {
            var (x, y) = _raster.Projection.ToMap(pins[i].Lon, pins[i].Lat);
            double dx = x - u * TexW, dy = y - v * TexH, d = dx * dx + dy * dy;
            if (d <= bestD) { bestD = d; best = i; }
        }
        return best;
    }
}
