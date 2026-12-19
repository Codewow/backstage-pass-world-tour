using System;
using System.Collections.Generic;
using System.Linq;

namespace BackstagePass.WorldTour.Model;

/// <summary>A song the tour can book (a custom song from the loader's library).</summary>
public sealed class TourSong
{
    public string Id, Name, Artist, Genre;
    public int Year;
    public long LengthMs;
    /// <summary>Difficulty 0..6 per <see cref="BandInstrument"/>, -1 = part missing, -2 = part present, difficulty unknown.</summary>
    public int[] Diff = { -1, -1, -1, -1, -1 };

    public bool Has(BandInstrument i) => Diff[(int)i] != -1;

    /// <summary>Average known difficulty of the parts this band plays (3 when unknown).</summary>
    public double DifficultyFor(IReadOnlyCollection<BandInstrument> band)
    {
        double sum = 0; int n = 0;
        foreach (var i in band)
        {
            int d = Diff[(int)i];
            if (d >= 0) { sum += d; n++; }
        }
        return n == 0 ? 3 : sum / n;
    }

    public override string ToString() => $"{Artist} - {Name}";
}

/// <summary>Chooses a stop's setlist: a subset of the library fitted to the stop's difficulty and region.</summary>
public static class SetlistPicker
{
    /// <summary>Genre keywords a region's crowd likes (a small bonus, never a requirement).</summary>
    static readonly Dictionary<string, string[]> RegionTaste = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Northern America"] = new[] { "rock", "country", "alternative", "grunge", "punk", "hip" },
        ["Central America"] = new[] { "latin", "rock", "pop", "ska" },
        ["Caribbean"] = new[] { "reggae", "ska", "latin", "pop" },
        ["South America"] = new[] { "latin", "rock", "metal", "pop" },
        ["Northern Europe"] = new[] { "metal", "indie", "britpop", "punk", "rock" },
        ["Western Europe"] = new[] { "rock", "electronic", "indie", "metal", "pop" },
        ["Southern Europe"] = new[] { "rock", "pop", "metal", "progressive" },
        ["Eastern Europe"] = new[] { "metal", "rock", "punk" },
        ["Eastern Asia"] = new[] { "j-rock", "jrock", "anime", "pop", "visual", "rock" },
        ["South-Eastern Asia"] = new[] { "pop", "rock", "alternative" },
        ["Southern Asia"] = new[] { "rock", "fusion", "pop" },
        ["Western Asia"] = new[] { "rock", "metal", "folk" },
        ["Central Asia"] = new[] { "rock", "folk", "metal" },
        ["Northern Africa"] = new[] { "rock", "world", "pop" },
        ["Western Africa"] = new[] { "afro", "funk", "pop", "rock" },
        ["Eastern Africa"] = new[] { "afro", "rock", "pop" },
        ["Middle Africa"] = new[] { "afro", "funk", "rock" },
        ["Southern Africa"] = new[] { "rock", "pop", "punk" },
        ["Australia and New Zealand"] = new[] { "rock", "hard rock", "punk", "indie" },
        ["Melanesia"] = new[] { "reggae", "rock", "pop" },
    };

    public static bool RegionLikes(string region, string genre)
    {
        if (region == null || string.IsNullOrEmpty(genre) || !RegionTaste.TryGetValue(region, out var likes)) return false;
        var g = genre.ToLowerInvariant();
        return likes.Any(g.Contains);
    }

    /// <summary>
    /// Picks <c>stop.SongCount</c> songs (or fewer if the library is small) for the band.
    /// Rules: songs must have at least one part the band plays; songs already used in this tour are avoided
    /// (only reused, least-recent first, when nothing else fits); difficulty is close to the stop's tier
    /// (tier 0 => 0..2, tier 1 => 5..6); the setlist is ordered easiest first.
    /// Deterministic for the same (songs, stop.Seed, band, used).
    /// </summary>
    public static List<TourSong> Pick(IEnumerable<TourSong> library, TourStop stop, IReadOnlyCollection<BandInstrument> band,
                                      IReadOnlyList<string> usedInTour)
    {
        var used = new HashSet<string>(usedInTour ?? Array.Empty<string>());
        var eligible = library
            .Where(s => s != null && s.Id != null && band.Any(s.Has))
            .GroupBy(s => s.Id).Select(g => g.First())
            .OrderBy(s => s.Id, StringComparer.Ordinal)
            .ToList();
        var rng = new Rng(stop.Seed ^ Rng.Hash("setlist"));
        double target = stop.Tier * 6;
        int want = Math.Min(stop.SongCount, eligible.Count);

        double Score(TourSong s)
        {
            double d = Math.Abs(s.DifficultyFor(band) - target);
            double fit = 1.0 / (1 + d * d);                        // 1 at exact difficulty
            double parts = band.Count(s.Has) / (double)Math.Max(1, band.Count);
            double taste = RegionLikes(stop.Region, s.Genre) ? 0.25 : 0;
            return fit * (0.6 + 0.4 * parts) + taste + rng.NextDouble() * 0.35;   // jitter for variety
        }

        var fresh = eligible.Where(s => !used.Contains(s.Id)).Select(s => (s, w: Score(s))).OrderByDescending(x => x.w).ThenBy(x => x.s.Id, StringComparer.Ordinal).ToList();
        var picked = fresh.Take(want).Select(x => x.s).ToList();
        if (picked.Count < want)
        {
            // Library exhausted: reuse songs, least recently played first.
            var order = new Dictionary<string, int>();
            for (int i = 0; i < usedInTour.Count; i++) order[usedInTour[i]] = i;
            foreach (var s in eligible.Where(s => used.Contains(s.Id)).OrderBy(s => order.TryGetValue(s.Id, out var i) ? i : -1))
            {
                if (picked.Count >= want) break;
                if (!picked.Contains(s)) picked.Add(s);
            }
        }
        return picked.OrderBy(s => s.DifficultyFor(band)).ThenBy(s => s.Id, StringComparer.Ordinal).ToList();
    }
}
