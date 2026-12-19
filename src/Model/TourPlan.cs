using System;
using System.Collections.Generic;
using System.Linq;

namespace BackstagePass.WorldTour.Model;

public enum BandInstrument { Guitar = 0, Bass = 1, Drums = 2, Vocals = 3, Gamepad = 4 }

/// <summary>Venue size class; mapped onto the game's venues at gig time.</summary>
public enum VenueSize { Club = 0, Theater = 1, Arena = 2, Stadium = 3 }

public sealed class TourStop
{
    public string Id;                 // stable: "L{leg}S{stop}-{city}"
    public int Leg, IndexInLeg, Number;   // Number = position in the whole tour (0-based)
    public string City, CountryCode, CountryName, Region, Continent;
    public double Lon, Lat;
    public double DistanceKm;         // from the origin's hometown
    public double Tier;               // 0 (easy) .. 1 (hard)
    public int SongCount;             // 2..5
    public int ModifierCount;         // 0..2
    public VenueSize Size;
    public bool Finale;               // last stop of the tour
    public ulong Seed;                // per-stop seed (setlist, modifiers, venue pick)
    public TourStop Clone() => (TourStop)MemberwiseClone();
}

public sealed class TourLeg
{
    public int Index;
    public string Region;
    public readonly List<TourStop> Stops = new();
}

public sealed class TourPlan
{
    public string OriginCode;
    public ulong Seed;
    public readonly List<TourLeg> Legs = new();
    public IEnumerable<TourStop> AllStops => Legs.SelectMany(l => l.Stops);
    public TourStop Find(string id) => AllStops.FirstOrDefault(s => s.Id == id);
    public int StopCount => Legs.Sum(l => l.Stops.Count);
}

public sealed class TourOptions
{
    public int MaxLegs = 6;           // home region + 5 more
    public int StopsPerLeg = 3;
    public int HomeStops = 3;
    public const int GeneratorVersion = 1;
}

/// <summary>
/// Builds a tour from an origin country outward: the home region first, then the other regions by distance
/// from home, each with a few real cities routed nearest-neighbour. Same (world, origin, seed, options) =>
/// same plan, so the save only stores the inputs and the per-stop outcomes.
/// </summary>
public static class TourGenerator
{
    public static TourPlan Generate(WorldData world, string originCode, ulong seed, TourOptions opt = null)
    {
        opt ??= new TourOptions();
        var origin = world.Get(originCode) ?? throw new ArgumentException("unknown country " + originCode);
        var rng = new Rng(seed ^ Rng.Hash("plan:" + origin.Code));
        var plan = new TourPlan { OriginCode = origin.Code, Seed = seed };

        var home = world.CitiesOf(origin.Code).FirstOrDefault();
        double homeLon = home?.Lon ?? origin.LabelLon, homeLat = home?.Lat ?? origin.LabelLat;

        // Regions that have at least one city, ordered by distance of their centre from home.
        var regions = world.Countries
            .Where(c => !string.IsNullOrEmpty(c.Region) && world.CitiesOf(c.Code).Count > 0)
            .GroupBy(c => c.Region)
            .Select(g =>
            {
                var (lon, lat) = Geo.Centroid(g.Select(c => (c.LabelLon, c.LabelLat)));
                return (Name: g.Key, Countries: g.OrderBy(c => c.Code, StringComparer.Ordinal).ToList(),
                        Dist: g.Key == origin.Region ? -1 : Geo.DistanceKm(homeLon, homeLat, lon, lat));
            })
            .OrderBy(r => r.Dist).ThenBy(r => r.Name, StringComparer.Ordinal)
            .Take(Math.Max(1, opt.MaxLegs))
            .ToList();
        // The origin's own region always comes first, even if it has no other cities.
        if (regions.Count == 0 || regions[0].Name != origin.Region)
            regions.Insert(0, (origin.Region, new List<Country> { origin }, -1));

        double prevLon = homeLon, prevLat = homeLat;
        var usedCities = new HashSet<City>();
        int number = 0;
        for (int li = 0; li < regions.Count; li++)
        {
            var region = regions[li];
            int want = li == 0 ? opt.HomeStops : opt.StopsPerLeg;
            var chosen = new List<City>();
            if (li == 0 && home != null) { chosen.Add(home); usedCities.Add(home); }

            // Candidate cities: a few of the biggest per country, so the tour visits different countries.
            var perCountry = region.Countries
                .Select(c => world.CitiesOf(c.Code).Where(x => !usedCities.Contains(x)).Take(li == 0 && c == origin ? 4 : 2).ToList())
                .Where(l => l.Count > 0).ToList();
            // Home leg: stay in the home country for the first shows when it has enough cities.
            if (li == 0)
            {
                var domestic = world.CitiesOf(origin.Code).Where(x => !usedCities.Contains(x)).Take(want).ToList();
                foreach (var c in domestic)
                {
                    if (chosen.Count >= Math.Max(1, want - 1)) break;
                    chosen.Add(c); usedCities.Add(c);
                }
            }
            var countriesUsed = new HashSet<string>(chosen.Select(c => c.CountryCode));
            int guard = 0;
            while (chosen.Count < want && perCountry.Count > 0 && guard++ < 200)
            {
                // Prefer countries not yet visited in this leg, weighted by population (bigger = likelier).
                var pool = perCountry.Where(l => l.Count > 0 && !countriesUsed.Contains(l[0].CountryCode)).ToList();
                if (pool.Count == 0) pool = perCountry.Where(l => l.Count > 0).ToList();
                if (pool.Count == 0) break;
                double weightSum = pool.Sum(l => Math.Sqrt(Math.Max(1, l[0].Population)));
                double pick = rng.NextDouble() * weightSum;
                var list = pool[^1];
                foreach (var l in pool) { pick -= Math.Sqrt(Math.Max(1, l[0].Population)); if (pick <= 0) { list = l; break; } }
                var city = list[0];
                list.RemoveAt(0);
                if (usedCities.Add(city)) { chosen.Add(city); countriesUsed.Add(city.CountryCode); }
            }
            if (chosen.Count == 0) continue;

            // Route: nearest neighbour from the previous stop (the hometown opens the tour).
            var route = new List<City>();
            var left = chosen.ToList();
            if (li == 0 && home != null && left.Remove(home)) { route.Add(home); prevLon = home.Lon; prevLat = home.Lat; }
            while (left.Count > 0)
            {
                var next = left.OrderBy(c => Geo.DistanceKm(prevLon, prevLat, c.Lon, c.Lat)).ThenBy(c => c.Name, StringComparer.Ordinal).First();
                left.Remove(next);
                route.Add(next);
                prevLon = next.Lon; prevLat = next.Lat;
            }

            var leg = new TourLeg { Index = plan.Legs.Count, Region = region.Name };
            for (int si = 0; si < route.Count; si++)
            {
                var c = route[si];
                var country = world.Get(c.CountryCode);
                leg.Stops.Add(new TourStop
                {
                    Id = $"L{leg.Index}S{si}-{Slug(c.Name)}",
                    Leg = leg.Index, IndexInLeg = si, Number = number++,
                    City = c.Name, CountryCode = c.CountryCode, CountryName = country?.Name ?? c.CountryCode, Region = region.Name, Continent = country?.Continent,
                    Lon = c.Lon, Lat = c.Lat,
                    DistanceKm = Geo.DistanceKm(homeLon, homeLat, c.Lon, c.Lat),
                    Seed = Rng.Mix(seed, "stop:" + leg.Index + ":" + si + ":" + c.Name),
                });
            }
            plan.Legs.Add(leg);
        }

        // Difficulty ramps with progress through the tour, nudged by distance from home.
        int total = Math.Max(1, plan.StopCount - 1);
        var all = plan.AllStops.ToList();
        foreach (var s in all)
        {
            double progress = (double)s.Number / total;
            double far = Math.Min(1, s.DistanceKm / 15000);
            s.Tier = Math.Clamp(0.8 * progress + 0.2 * far, 0, 1);
            s.SongCount = Math.Clamp(2 + (int)Math.Floor(s.Tier * 3.999), 2, 5);
            s.ModifierCount = s.Leg == 0 ? 0 : s.Tier < 0.35 ? 0 : s.Tier < 0.7 ? 1 : 2;
            s.Size = s.Tier < 0.25 ? VenueSize.Club : s.Tier < 0.5 ? VenueSize.Theater : s.Tier < 0.8 ? VenueSize.Arena : VenueSize.Stadium;
        }
        if (all.Count > 0)
        {
            var last = all[^1];
            last.Finale = true;
            last.SongCount = Math.Max(last.SongCount, 4);
            last.Size = VenueSize.Stadium;
        }
        return plan;
    }

    static string Slug(string s)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var ch in s.ToLowerInvariant()) if (ch is >= 'a' and <= 'z' or >= '0' and <= '9') sb.Append(ch);
        return sb.Length == 0 ? "city" : sb.ToString();
    }
}
