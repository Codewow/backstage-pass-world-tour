using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BackstagePass.WorldTour.Model;

// Offline tests for the pure model (no game needed): dotnet run --project tests/WorldTourTests
int failed = 0, passed = 0;
void Check(bool ok, string what)
{
    if (ok) passed++;
    else { failed++; Console.WriteLine("FAIL: " + what); }
}

var world = WorldData.LoadEmbedded();
if (args.Length == 2 && args[0] == "--print")
{
    // Prints a sample tour: dotnet run --project tests/WorldTourTests -- --print USA
    foreach (var leg in TourGenerator.Generate(world, args[1], 1).Legs)
        Console.WriteLine($"Leg {leg.Index + 1} {leg.Region}: " + string.Join(" -> ", leg.Stops.Select(s => $"{s.City} ({s.CountryCode}, {s.SongCount} songs, {s.ModifierCount} mods, {s.Size})")));
    return 0;
}
Check(world.Countries.Count > 150, $"countries parsed ({world.Countries.Count})");
Check(world.Cities.Count > 1000, $"cities parsed ({world.Cities.Count})");

// ---------------------------------------------------------------- map hit-testing (point in polygon)
(string name, double lon, double lat, string code)[] points =
{
    ("Paris", 2.35, 48.85, "FRA"), ("New York", -74.0, 40.7, "USA"), ("Tokyo", 139.7, 35.7, "JPN"),
    ("Sydney", 151.2, -33.87, "AUS"), ("Sao Paulo", -46.6, -23.5, "BRA"), ("Nairobi", 36.8, -1.3, "KEN"),
    ("Berlin", 13.4, 52.5, "DEU"), ("Mexico City", -99.1, 19.4, "MEX"), ("Toronto", -79.4, 43.7, "CAN"),
    ("Mid-Atlantic", -30, 30, null), ("Pacific", -150, 0, null), ("Indian Ocean", 80, -30, null),
    ("Lesotho (hole inside South Africa)", 28.2, -29.6, "LSO"), ("Johannesburg", 28.0, -26.2, "ZAF"),
};
foreach (var p in points)
{
    var c = world.CountryAt(p.lon, p.lat);
    Check(c?.Code == p.code, $"CountryAt {p.name} = {c?.Code ?? "sea"}, expected {p.code ?? "sea"}");
}
var raster = new MapRaster(world, 1440, 568);
int agree = 0, total = 0;
foreach (var p in points)
{
    var (x, y) = raster.Projection.ToMap(p.lon, p.lat);
    int idx = raster.At((int)x, (int)y);
    total++;
    if ((idx < 0 ? null : world.Countries[idx].Code) == p.code) agree++;
}
Check(agree >= total - 1, $"raster agrees with polygon test ({agree}/{total})");
var (gx, gy) = raster.Projection.ToGeo(raster.Projection.ToMap(12.5, 41.9).x, raster.Projection.ToMap(12.5, 41.9).y);
Check(Math.Abs(gx - 12.5) < 1e-9 && Math.Abs(gy - 41.9) < 1e-9, "projection round trip");

// ---------------------------------------------------------------- tour generation determinism
string Describe(TourPlan p) => string.Join("\n", p.Legs.SelectMany(l => l.Stops.Select(s =>
    $"{l.Region}|{s.Id}|{s.City}|{s.CountryCode}|{s.Tier:F4}|{s.SongCount}|{s.ModifierCount}|{s.Size}|{s.Seed}")));
var a = TourGenerator.Generate(world, "GBR", 12345);
var b = TourGenerator.Generate(world, "GBR", 12345);
var c2 = TourGenerator.Generate(world, "GBR", 999);
Check(Describe(a) == Describe(b), "same seed + origin => identical tour");
Check(Describe(a) != Describe(c2), "different seed => different tour");
Check(a.Legs.Count == 6, $"6 legs by default ({a.Legs.Count})");
Check(a.Legs[0].Region == world.Get("GBR").Region, "first leg is the home region");
Check(a.Legs[0].Stops[0].CountryCode == "GBR" && a.Legs[0].Stops[0].City == "London", $"tour opens in the hometown ({a.Legs[0].Stops[0].City})");
Check(a.AllStops.Select(s => s.Id).Distinct().Count() == a.StopCount, "stop ids unique");
Check(a.AllStops.Select(s => s.City + s.CountryCode).Distinct().Count() == a.StopCount, "no city visited twice");
var tiers = a.AllStops.Select(s => s.Tier).ToList();
Check(tiers.Last() > tiers.First() + 0.5, "difficulty ramps up over the tour");
Check(a.AllStops.All(s => s.SongCount is >= 2 and <= 5), "2..5 songs per stop");
Check(a.Legs[0].Stops.All(s => s.ModifierCount == 0), "no modifiers in the home leg");
Check(a.AllStops.All(s => s.ModifierCount is >= 0 and <= 2), "0..2 modifiers per stop");
Check(a.AllStops.Last().Finale, "last stop is the finale");
// Regions move outward: leg centres get farther from home (allow one inversion from routing quirks).
var home = a.Legs[0].Stops[0];
var legDist = a.Legs.Skip(1).Select(l => l.Stops.Average(s => Geo.DistanceKm(home.Lon, home.Lat, s.Lon, s.Lat))).ToList();
int inversions = 0;
for (int i = 1; i < legDist.Count; i++) if (legDist[i] + 500 < legDist[i - 1]) inversions++;
Check(inversions <= 1, $"regions expand outward ({string.Join(", ", legDist.Select(d => (int)d))})");
foreach (var origin in new[] { "USA", "JPN", "BRA", "AUS", "ZAF", "ISL", "NZL", "LUX", "FJI" })
{
    if (world.Get(origin) == null) continue;
    var t = TourGenerator.Generate(world, origin, 7);
    Check(t.StopCount >= 10 && t.Legs[0].Stops.Count > 0, $"tour from {origin} has stops ({t.StopCount})");
    Check(Describe(t) == Describe(TourGenerator.Generate(world, origin, 7)), $"tour from {origin} deterministic");
}

// ---------------------------------------------------------------- setlist selection
var rnd = new Rng(42);
var library = new List<TourSong>();
string[] genres = { "Rock", "Metal", "Pop", "Punk", "Country", "J-Rock", "Latin", "Indie" };
for (int i = 0; i < 120; i++)
{
    var s = new TourSong { Id = $"cs_{i:x16}", Name = "Song " + i, Artist = "Artist " + (i % 17), Genre = genres[i % genres.Length], LengthMs = 200_000 };
    int d = i % 7;
    s.Diff[(int)BandInstrument.Guitar] = d;
    s.Diff[(int)BandInstrument.Bass] = i % 5 == 0 ? -1 : Math.Max(0, d - 1);
    s.Diff[(int)BandInstrument.Drums] = i % 3 == 0 ? -1 : Math.Min(6, d + rnd.Next(2));
    library.Add(s);
}
// Drums-only songs: never picked for a guitar-only band.
for (int i = 0; i < 10; i++)
{
    var s = new TourSong { Id = $"cs_drumsonly{i:x8}", Name = "Drums " + i, Artist = "D", Genre = "Rock" };
    s.Diff[(int)BandInstrument.Drums] = 3;
    library.Add(s);
}
var state = new TourState { Id = "t1", Origin = "GBR", Seed = 12345, Instruments = new() { BandInstrument.Guitar }, StartedUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc) };
var catalog = new List<GigModifier>
{
    new() { Key = "a", Name = "A", Kind = ModifierKind.Native, Flags = 1, MinTier = 0 },
    new() { Key = "b", Name = "B", Kind = ModifierKind.Native, Flags = 2, MinTier = 0.3 },
    new() { Key = "c", Name = "C", Kind = ModifierKind.Reimplemented, MinTier = 0.5, ConflictsWith = new[] { "a" } },
    new() { Key = "d", Name = "D", Kind = ModifierKind.Native, Flags = 1 | 4, MinTier = 0.6 },
};
foreach (var stop in a.AllStops)
    Check(TourProgress.EnsureBooked(state, stop, library, catalog), $"booked {stop.Id}");
var allIds = state.Stops.Values.SelectMany(s => s.Setlist).ToList();
Check(allIds.Count == allIds.Distinct().Count(), "no song repeats across the tour");
Check(allIds.All(id => library.Any(s => s.Id == id)), "setlists are a subset of the library");
Check(!allIds.Any(id => id.Contains("drumsonly")), "songs without a part for the band are never booked");
Check(a.AllStops.All(s => state.Stop(s.Id).Setlist.Count == s.SongCount), "setlist size = stop song count");
Check(a.AllStops.All(s => state.Stop(s.Id).Setlist.Count <= 5 && state.Stop(s.Id).Setlist.Count >= 2), "2..5 songs");
var band = new[] { BandInstrument.Guitar };
double AvgDiff(TourStop s) => state.Stop(s.Id).Setlist.Average(id => library.First(x => x.Id == id).DifficultyFor(band));
var stops = a.AllStops.ToList();
double early = stops.Take(4).Average(AvgDiff), late = stops.Skip(stops.Count - 4).Average(AvgDiff);
Check(late > early + 1.5, $"setlist difficulty ramps (early {early:F2}, late {late:F2})");
foreach (var s in stops)
{
    var ids = state.Stop(s.Id).Setlist;
    var diffs = ids.Select(id => library.First(x => x.Id == id).DifficultyFor(band)).ToList();
    Check(diffs.SequenceEqual(diffs.OrderBy(x => x)), $"setlist {s.Id} ordered easiest first");
    var mods = state.Stop(s.Id).Modifiers;
    Check(mods.Count <= s.ModifierCount, $"modifiers within count at {s.Id}");
    Check(!(mods.Contains("a") && mods.Contains("c")) && !(mods.Contains("a") && mods.Contains("d")), $"no conflicting modifiers at {s.Id}");
    Check(mods.All(k => catalog.First(m => m.Key == k).MinTier <= s.Tier), $"modifier tiers respected at {s.Id}");
}
// Determinism of booking.
var state2 = new TourState { Id = "t1", Origin = "GBR", Seed = 12345, Instruments = new() { BandInstrument.Guitar } };
foreach (var stop in a.AllStops) TourProgress.EnsureBooked(state2, stop, library.AsEnumerable().Reverse(), catalog);
Check(a.AllStops.All(s => state.Stop(s.Id).Setlist.SequenceEqual(state2.Stop(s.Id).Setlist)), "booking deterministic regardless of library order");
// Small library: reuse when exhausted, still no duplicates inside one setlist.
var tiny = library.Take(3).ToList();
var st3 = new TourState { Instruments = new() { BandInstrument.Guitar } };
foreach (var stop in a.AllStops.Take(4)) TourProgress.EnsureBooked(st3, stop, tiny, catalog);
Check(a.AllStops.Take(4).All(s => st3.Stop(s.Id).Setlist.Distinct().Count() == st3.Stop(s.Id).Setlist.Count), "no duplicates within a setlist");
Check(!TourProgress.EnsureBooked(new TourState { Instruments = new() { BandInstrument.Vocals } }, stops[0], library, catalog), "no playable songs => not booked");

// ---------------------------------------------------------------- unlocks and results
const int minStars = 3;
Check(TourProgress.IsUnlocked(a, state, stops[0], minStars), "first stop unlocked");
Check(!TourProgress.IsUnlocked(a, state, stops[1], minStars), "second stop locked");
foreach (var id in state.Stop(stops[0].Id).Setlist)
    TourProgress.Record(state, stops[0].Id, new SongResult { SongId = id, Score = 100000, Stars = 4, Accuracy = 0.93, PlayedUtc = new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc) });
Check(TourProgress.IsUnlocked(a, state, stops[1], minStars), "clearing a stop unlocks the next");
var firstSong = state.Stop(stops[0].Id).Setlist[0];
Check(!TourProgress.Record(state, stops[0].Id, new SongResult { SongId = firstSong, Score = 5, Stars = 2 }), "worse result not recorded");
Check(TourProgress.Record(state, stops[0].Id, new SongResult { SongId = firstSong, Score = 200000, Stars = 5 }), "better result recorded");
Check(!TourProgress.Record(state, stops[0].Id, new SongResult { SongId = "cs_notinsetlist", Stars = 5 }), "result for a song outside the setlist ignored");
Check(TourProgress.NextStop(a, state, minStars) == stops[1], "next stop");
var leg1 = a.Legs[1];
Check(!TourProgress.IsLegUnlocked(a, state, leg1, minStars), "next region locked until the home leg is cleared");

// ---------------------------------------------------------------- save round trip and versioning
state.Band[BandInstrument.Guitar] = new BandMember { CosmeticId = "char_x", DisplayName = "X" };
var save = new TourSave { Current = state };
save.History.Add(TourProgress.Summarize(a, state, minStars, false, new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc)));
var json = save.ToJson();
var back = TourSave.FromJson(json);
Check(back.ToJson() == json, "save JSON round trip is lossless");
Check(back.Current.Seed == 12345 && back.Current.Band[BandInstrument.Guitar].CosmeticId == "char_x", "save keeps seed and band");
Check(back.Current.Stop(stops[0].Id).Results[firstSong].Stars == 5, "save keeps results");
Check(back.Version == TourSave.CurrentVersion, "version written");
state.Events = GigEventMode.MishapsOnly;
Check(TourSave.FromJson(save.ToJson()).Current.Events == GigEventMode.MishapsOnly, "save keeps the gig-events option");
Check(TourSave.FromJson("{\"Version\":1,\"Current\":{\"Id\":\"x\"}}").Current?.Events == GigEventMode.All, "old saves default to all gig events");
var nat = ModifierCatalog.All.First(m => m.Kind == ModifierKind.Native);
var mis = ModifierCatalog.All.First(m => m.Kind == ModifierKind.Reimplemented);
Check(GigEventMode.All.Allows(nat) && GigEventMode.All.Allows(mis), "All allows both kinds");
Check(GigEventMode.ChartOnly.Allows(nat) && !GigEventMode.ChartOnly.Allows(mis), "chart-only filter");
Check(!GigEventMode.MishapsOnly.Allows(nat) && GigEventMode.MishapsOnly.Allows(mis), "mishaps-only filter");
Check(!GigEventMode.Off.Allows(nat) && !GigEventMode.Off.Allows(mis) && !GigEventMode.All.Allows(null), "off allows nothing");
Check(GigEventMode.Off.Next() == GigEventMode.All, "option cycles");
state.Events = GigEventMode.All;
// Regenerating from the saved inputs gives the same plan.
var regen = TourGenerator.Generate(world, back.Current.Origin, back.Current.Seed, back.Current.Options());
Check(Describe(regen) == Describe(a), "plan regenerates from saved inputs");
// v0 file (no Version, missing lists) migrates.
var v0 = "{\"Current\":{\"Id\":\"old\",\"Origin\":\"FRA\",\"Seed\":5,\"Stops\":{\"x\":{\"Setlist\":[\"cs_1\"]}}}}";
var mig = TourSave.FromJson(v0);
Check(mig.Version == 1 && mig.Current.Stops["x"].Results != null && mig.Current.Instruments.Count == 1 && mig.History != null, "v0 save migrates");
bool threw = false;
try { TourSave.FromJson("{\"Version\":99}"); } catch (NotSupportedException) { threw = true; }
Check(threw, "newer save version is rejected");
var dir = Path.Combine(Path.GetTempPath(), "bpwt-test-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(dir);
try
{
    var path = Path.Combine(dir, "worldtour.json");
    save.Save(path);
    save.Save(path);   // second write replaces and keeps a .bak
    Check(File.Exists(path + ".bak"), "previous save kept as .bak");
    var loaded = TourSave.Load(path, out var problem);
    Check(problem == null && loaded.ToJson() == json, "file round trip");
    File.WriteAllText(path, "{ not json");
    var bad = TourSave.Load(path, out problem);
    Check(problem != null && bad.Current == null && Directory.GetFiles(dir, "worldtour.json.unreadable-*").Length == 1, "corrupt save moved aside, not overwritten");
    File.WriteAllText(path, "{\"Version\":99}");
    TourSave.Load(path, out problem);
    Check(problem != null && problem.Contains("newer"), "newer save reported");
}
finally { try { Directory.Delete(dir, true); } catch { } }

// ---------------------------------------------------------------- modifier catalog
Check(ModifierCatalog.All.Select(m => m.Key).Distinct().Count() == ModifierCatalog.All.Count, "modifier keys unique");
const long allowedFiveFret = 0x100 | 0x200 | 0x400 | 0x800 | 0x1000 | 0x2 | 0x4 | 0x20 | 0x40 | 0x2000 | 0x10 | 0x80;
Check(ModifierCatalog.All.Where(m => m.Kind == ModifierKind.Native).All(m => m.Flags != 0 && (m.Flags & ~allowedFiveFret) == 0), "native modifiers use only engine-implemented flags");
Check(ModifierCatalog.All.Where(m => m.Kind == ModifierKind.Reimplemented).All(m => m.Flags == 0), "reimplemented modifiers carry no game flags");
Check(ModifierCatalog.Get(ModifierCatalog.Malfunction) != null, "equipment malfunction exists");
var drumsOnly = ModifierPicker.Pick(ModifierCatalog.All, new TourStop { Seed = 1, Tier = 1, ModifierCount = 2 }, new[] { BandInstrument.Drums });
Check(drumsOnly.All(m => m.AppliesTo(new[] { BandInstrument.Drums })), "drums-only band gets no five-fret modifiers");

Console.WriteLine($"{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;
