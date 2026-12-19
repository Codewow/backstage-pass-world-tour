using System;
using System.Collections.Generic;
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
                _pixels[row + x] = c;
            }
        }
        if (_tex == null)
        {
            _tex = new Texture2D(TexW, TexH, TextureFormat.RGBA32, false);
            _tex.filterMode = FilterMode.Bilinear;
            _tex.wrapMode = TextureWrapMode.Clamp;
            _tex.hideFlags = HideFlags.HideAndDontSave;
        }
        _tex.SetPixels32(_pixels);
        _tex.Apply(false);
        return _tex;
    }
}
