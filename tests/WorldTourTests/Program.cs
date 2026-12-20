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
Check(mig.Version == TourSave.CurrentVersion && mig.Current.Stops["x"].Results != null && mig.Current.Instruments.Count == 1 && mig.History != null, "v0 save migrates");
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

// ================================================================ story mode
// ---------------------------------------------------------------- content
var content = StoryContent.LoadEmbedded();
var contentProblems = content.Validate();
Check(contentProblems.Count == 0, "embedded story content is valid: " + string.Join("; ", contentProblems));
int CountKind(params string[] kinds) => content.Cards.Count(c => kinds.Contains(c.Kind));
Check(CountKind(CardKinds.Event, CardKinds.Stranded) >= 38, $"about 40 event cards ({CountKind(CardKinds.Event, CardKinds.Stranded)})");
Check(CountKind(CardKinds.Intro, CardKinds.Decision) == 12, $"12 chapter cards ({CountKind(CardKinds.Intro, CardKinds.Decision)})");
Check(CountKind(CardKinds.Rival, CardKinds.Battle) == 10, $"10 rival encounters ({CountKind(CardKinds.Rival, CardKinds.Battle)})");
Check(content.Reviews.Count >= 60, $"about 60 review lines ({content.Reviews.Count})");
Check(content.Outlets.Count >= 10 && content.RivalNames.First.Count >= 10 && content.RivalNames.Second.Count >= 10 && content.Tips.Count >= 10, "outlets, rival names and tips");
for (int chn = 1; chn <= 6; chn++)
{
    int n = chn;
    Check(content.Cards.Any(c => c.Kind == CardKinds.Intro && c.When?.Chapters?[0] <= n && c.When.Chapters[1] >= n), $"intro card for chapter {n}");
    Check(content.Cards.Any(c => c.Kind == CardKinds.Decision && c.When?.Chapters?[0] <= n && c.When.Chapters[1] >= n), $"decision card for chapter {n}");
}
var placeholderOk = new HashSet<string> { "band", "city", "country", "rival", "song", "money", "fans", "accuracy" };
IEnumerable<string> Texts()
{
    foreach (var c in content.Cards) { yield return c.Title; yield return c.Text; foreach (var ch in c.Choices) { yield return ch.Text; yield return ch.Result; } }
    foreach (var r in content.Reviews) yield return r.Text;
    foreach (var t in content.Tips) yield return t.Text;
}
var badPlaceholders = Texts().Where(t => t != null).SelectMany(t => System.Text.RegularExpressions.Regex.Matches(t, @"\{(\w+)\}").Select(m => m.Groups[1].Value)).Where(k => !placeholderOk.Contains(k)).Distinct().ToList();
Check(badPlaceholders.Count == 0, "only known placeholders: " + string.Join(",", badPlaceholders));
Check(content.Cards.All(c => c.Choices.Any(StoryContent.IsFallback)), "every card has a free, unconditional way out");
Check(StoryVars.Fill("{band} in {city} with {rival}: {money}/{fans} {unknown} {", new StoryVars { Band = "B", City = "C", Rival = "R", Money = 1200, Fans = 5 }) == "B in C with R: 1,200/5 {unknown} {", "placeholders filled, unknown kept");

// Overrides: same id replaces, new cards are added, bad cards are dropped.
var extra = StoryContent.Parse("{ \"cards\": [ { \"id\": \"goat\", \"kind\": \"event\", \"text\": \"New goat\", \"choices\": [ {\"text\":\"a\"}, {\"text\":\"b\"} ] }," +
                               " { \"id\": \"broken\", \"kind\": \"event\", \"text\": \"x\", \"choices\": [ {\"text\":\"pay\", \"cost\": 5}, {\"text\":\"add\", \"effects\": {\"addEvent\":\"chart\"}} ] }," +
                               " { \"id\": \"weird-event\", \"kind\": \"event\", \"text\": \"x\", \"choices\": [ {\"text\":\"a\"}, {\"text\":\"b\", \"effects\": {\"addEvent\":\"nope\"}} ] } ], \"outlets\": [\"Test Weekly\"] }");
var merged = StoryContent.LoadEmbedded();
int before = merged.Cards.Count;
merged.Merge(extra);
Check(merged.Cards.First(c => c.Id == "goat").Text == "New goat" && merged.Cards.Count == before + 2, "override replaces by id and appends new cards");
Check(merged.DropInvalid() == 2 && !merged.Cards.Any(c => c.Id == "broken" || c.Id == "weird-event"), "invalid override cards dropped (no free way out / unknown event)");
Check(merged.Outlets.Contains("Test Weekly"), "override adds outlets");

// ---------------------------------------------------------------- chapters and roles
Check(Enumerable.Range(0, 6).Select(l => StoryEngine.Chapter(l, 6)).SequenceEqual(new[] { 1, 2, 3, 4, 5, 6 }), "six regions = six chapters");
Check(StoryEngine.Chapter(0, 1) == 1 && StoryEngine.Chapter(0, 3) == 1 && StoryEngine.Chapter(2, 3) == 6 && StoryEngine.Chapter(19, 20) == 6, "other tour lengths spread over the chapters");
var battleIds = StoryEngine.BattleStops(a);
Check(battleIds.Count == 2 && battleIds.All(id => a.Find(id) is { Number: > 0, Finale: false }), "two battle gigs, never the first stop or finale");
Check(a.Legs.All(l => StoryEngine.IsHeadline(a, l.Stops[^1]) && l.Stops.Take(l.Stops.Count - 1).All(x => !StoryEngine.IsHeadline(a, x))), "last stop of each region is the headline show");

// ---------------------------------------------------------------- venue gating
var gate = new TourState();
var arenaStop = new TourStop { Id = "g", Region = "R1", Size = VenueSize.Arena, Tier = 0.6 };
Check(StoryEngine.BookedSize(gate, arenaStop) == VenueSize.Club, "no fans: an arena stop becomes a club");
gate.Fans["R1"] = 200;
Check(StoryEngine.BookedSize(gate, arenaStop) == VenueSize.Theater, "some fans: theater");
gate.Fans["R1"] = 5000;
Check(StoryEngine.BookedSize(gate, arenaStop) == VenueSize.Arena, "planned size is the cap");
Check(StoryEngine.BookedSize(gate, arenaStop, StoryEngine.Safe) == VenueSize.Theater, "safe offer is one size smaller");
Check(StoryEngine.BookedSize(new TourState(), arenaStop, StoryEngine.Risky) == VenueSize.Arena, "risky festival slot ignores the fan cap");
Check(StoryEngine.BookedSize(new TourState(), new TourStop { Size = VenueSize.Stadium, Finale = true }) == VenueSize.Stadium, "finale is always a stadium");
gate.Fans["R2"] = 3000; gate.Fans["R1"] = 0;
Check(StoryEngine.BookedSize(gate, arenaStop) == VenueSize.Arena, "fans elsewhere count a third (3000/3 = 1000 -> arena)");

// ---------------------------------------------------------------- money never negative
var wallet = new TourState { Money = 100 };
Check(!StoryEngine.TrySpend(wallet, 150) && wallet.Money == 100, "can't spend more than you have");
Check(!StoryEngine.TrySpend(wallet, -50) && wallet.Money == 100, "negative spend refused");
Check(StoryEngine.TrySpend(wallet, 100) && wallet.Money == 0, "spend to zero");
Check(StoryEngine.Hire(wallet, Crew.Sound) != null && wallet.Crew.Count == 0 && wallet.Money == 0, "unaffordable crew not hired");
Check(StoryEngine.Upgrade(wallet) != null && wallet.Travel == TravelMode.Van, "unaffordable travel not bought");
wallet.Money = 10000;
Check(StoryEngine.Hire(wallet, Crew.Sound) == null && StoryEngine.Hire(wallet, Crew.Sound) != null && wallet.Money == 9200, "crew hired once");
Check(StoryEngine.Upgrade(wallet) == null && wallet.Travel == TravelMode.Bus && wallet.Money == 7700, "bus bought");
Check(StoryEngine.Upgrade(wallet) == null && wallet.Travel == TravelMode.Plane && wallet.Money == 2700 && StoryEngine.Upgrade(wallet) != null, "then the plane, then nothing more");
StoryEngine.AddFans(wallet, "X", -50);
Check(StoryEngine.RegionFans(wallet, "X") == 0, "fans never below zero");

// ---------------------------------------------------------------- full simulated tours
var pool = library.Take(120).ToList();
StoryContext NewCtx(GigEventMode mode, ulong seed = 12345, StoryContent cont = null) => new()
{
    Plan = a, Content = cont ?? content, Catalog = ModifierCatalog.All, MinStars = 3, SongName = id => "Song " + id,
    State = new TourState { Id = "sim", BandName = "The Testers", Origin = "GBR", Seed = seed, Instruments = new() { BandInstrument.Guitar }, Events = mode },
};
var minMoney = int.MaxValue;
string Simulate(StoryContext ctx, Func<List<ChoiceView>, ChoiceView> chooser, int stars = 4, double acc = 0.9, bool shop = true, Action<TourStop, StopState> after = null)
{
    var s = ctx.State;
    StoryEngine.EnsureStarted(ctx);
    foreach (var stop in a.AllStops)
    {
        string offer = StoryEngine.HasOffer(ctx, stop) ? (stop.Number % 2 == 0 ? StoryEngine.Risky : StoryEngine.Safe) : null;
        var err = StoryEngine.Book(ctx, stop, pool, offer);
        Check(err == null, $"story booking {stop.Id}: {err}");
        var st = s.Stop(stop.Id);
        for (int i = 0; i < st.Cards.Count; i++)
        {
            var views = StoryEngine.Choices(ctx, stop, st.Cards[i]);
            Check(views.Any(v => v.Enabled), $"card {st.Cards[i].CardId} has an enabled choice");
            var pick = chooser(views.Where(v => v.Enabled).ToList()) ?? views.First(v => v.Enabled);
            var rerr = StoryEngine.Resolve(ctx, stop, i, pick.Index);
            Check(rerr == null, $"resolve {st.Cards[i].CardId}: {rerr}");
            minMoney = Math.Min(minMoney, s.Money);
        }
        Check(StoryEngine.CardsResolved(st), "all cards resolved before the show");
        if (shop)
        {
            foreach (var c in Crew.All) if (s.Money >= c.Cost + 500) StoryEngine.Hire(s, c.Key);
            if (s.Travel < TravelMode.Plane && s.Money >= Travel.Cost(s.Travel + 1) + 500) StoryEngine.Upgrade(s);
            if (s.Money >= StoryEngine.RehearsalCost(stop)) StoryEngine.Rehearse(ctx, stop, st.Setlist[0]);
        }
        var enc = StoryEngine.EncoreOptions(ctx, stop);
        if (enc.Count > 0) Check(StoryEngine.ChooseEncore(ctx, stop, enc[0]) == null, "encore chosen");
        foreach (var id in st.Setlist.ToList())
        {
            var r = new SongResult { SongId = id, SongName = "Song " + id, Stars = stars, Accuracy = acc, Score = 100000 + stars * 1000 };
            TourProgress.Record(s, stop.Id, r);
            StoryEngine.OnResult(ctx, stop, r);
            minMoney = Math.Min(minMoney, s.Money);
        }
        after?.Invoke(stop, st);
    }
    return new TourSave { Current = s }.ToJson();
}
ChoiceView First(List<ChoiceView> v) => v[0];
ChoiceView PreferEvents(List<ChoiceView> v) => v.FirstOrDefault(x => x.ChangesEvents) ?? v[0];
ChoiceView Last(List<ChoiceView> v) => v[^1];

var simA = NewCtx(GigEventMode.All);
var sizes = new List<string>();
var jsonA = Simulate(simA, First, after: (stop, st) => sizes.Add($"{stop.Size}->{st.Size}"));
var jsonB = Simulate(NewCtx(GigEventMode.All), First);
if (Environment.GetEnvironmentVariable("BPWT_STORY_DEBUG") == "1")
    Console.WriteLine($"sim: {simA.State.TotalFans} fans, {simA.State.Money} money, crew {string.Join(",", simA.State.Crew)}, {simA.State.Travel}, rival {simA.State.RivalScore}\n  sizes {string.Join(" ", sizes)}\n  cards {string.Join(" ", a.AllStops.Select(x => string.Join("+", simA.State.Stop(x.Id).Cards.Select(c => c.CardId))))}");
Check(jsonA == jsonB, "story is deterministic for the same tour and choices");
Check(jsonA != Simulate(NewCtx(GigEventMode.All), Last), "different choices change the story");
Check(jsonA != Simulate(NewCtx(GigEventMode.All, 777), First), "different seed changes the story");
Check(minMoney >= 0, $"money never negative (min {minMoney})");
var sa = simA.State;
Check(a.AllStops.All(x => sa.Stop(x.Id).IsCleared(3) && sa.Stop(x.Id).Paid), "every stop cleared and paid");
Check(sa.TotalFans > 2000 && sa.Money > 0, $"a solid tour earns fans and money ({sa.TotalFans} fans, {sa.Money} money)");
Check(sa.Reviews.Count == a.StopCount && sa.Reviews.All(r => !string.IsNullOrEmpty(r.Text) && !r.Text.Contains("{")), "one review per show, placeholders filled");
Check(!string.IsNullOrEmpty(sa.RivalName) && sa.RivalName.StartsWith("The "), $"rival generated ({sa.RivalName})");
Check(battleIds.All(id => sa.Stop(id).Battle == "won"), "4-star shows win the battles");
Check(sa.Crew.Count > 0, $"the band could afford crew ({string.Join(",", sa.Crew)}, {sa.Travel})");
Check(a.Legs.All(l => sa.Stop(l.Stops[^1].Id).Encore != null || l.Index == 0 && sa.Stop(l.Stops[^1].Id).Setlist.Count > 0), "headline shows get an encore");
Check(a.Legs.Where(l => l.Stops.Count > 0).All(l => sa.Stop(l.Stops[^1].Id).Required.Count() == Math.Min(6, l.Stops[^1].SongCount + 1)), "headline shows have a longer setlist");
Check(a.AllStops.Count(x => sa.Stop(x.Id).Size < x.Size) <= a.StopCount / 2, "a good tour mostly plays its planned venues: " + string.Join(" ", sizes));
Check(sa.Stop(a.AllStops.Last().Id).Size == VenueSize.Stadium, "finale played in a stadium");
var seenIntro = a.AllStops.SelectMany(x => sa.Stop(x.Id).Cards).Where(c => c.Kind == CardKinds.Intro).Select(c => c.CardId).ToList();
Check(seenIntro.SequenceEqual(new[] { "intro-1", "intro-2", "intro-3", "intro-4", "intro-5", "intro-6" }), "one intro per chapter, in order: " + string.Join(",", seenIntro));
Check(a.AllStops.SelectMany(x => sa.Stop(x.Id).Cards).Count(c => c.Kind == CardKinds.Decision) == 6, "one decision per chapter");
var events = a.AllStops.Select(x => sa.Stop(x.Id).Cards.Count(c => c.Kind is CardKinds.Event or CardKinds.Rival or CardKinds.Stranded or CardKinds.Battle)).ToList();
Check(events.All(n => n <= 1), "0-1 event card per stop");
Check(a.AllStops.SelectMany(x => sa.Stop(x.Id).Cards).Select(c => c.CardId).Where(id => !id.StartsWith("intro") && !id.StartsWith("stranded") && !id.StartsWith("battle")).GroupBy(x => x).All(g => g.Count() == 1), "event cards don't repeat");

// Gig events from choices obey the tour's option.
foreach (var mode in new[] { GigEventMode.Off, GigEventMode.ChartOnly, GigEventMode.MishapsOnly, GigEventMode.All })
{
    var ctx = NewCtx(mode);
    bool sawEventChoice = false;
    Simulate(ctx, v => { var p = PreferEvents(v); sawEventChoice |= p.ChangesEvents; return p; });
    var added = ctx.State.Stops.Values.SelectMany(x => x.Added).Select(ModifierCatalog.Get).ToList();
    Check(added.All(m => mode.Allows(m)), $"{mode}: every story-added event is allowed by the option");
    Check(ctx.State.Stops.Values.All(x => StoryEngine.ActiveEvents(ctx, x).All(m => mode.Allows(m))), $"{mode}: active events all allowed");
    if (mode == GigEventMode.Off)
    {
        Check(!sawEventChoice && added.Count == 0, "events Off: no event-changing choices offered, nothing added");
        Check(ctx.State.Stops.Values.All(x => StoryEngine.ActiveEvents(ctx, x).Count == 0), "events Off: no active events at all");
    }
    else Check(sawEventChoice && added.Count > 0, $"{mode}: event-changing choices appear and add events ({added.Count})");
}

// Pending event effects are re-checked against the option when they apply.
{
    var ctx = NewCtx(GigEventMode.Off);
    StoryEngine.EnsureStarted(ctx);
    ctx.State.PendingEffects.Add(new PendingEffect { Kind = "add", What = "any", Source = "test" });
    ctx.State.PendingEffects.Add(new PendingEffect { Kind = "extra", Source = "test" });
    var s0 = a.AllStops.First();
    StoryEngine.Book(ctx, s0, pool);
    Check(ctx.State.Stop(s0.Id).Added.Count == 0 && ctx.State.PendingEffects.Count == 0, "pending add-event dropped when events are Off");
    Check(ctx.State.Stop(s0.Id).Bonus.Count == 1 && ctx.State.Stop(s0.Id).Setlist.Count == s0.SongCount + 1, "pending extra song adds a bonus song");
    // Bonus songs aren't needed to clear the stop.
    var st0 = ctx.State.Stop(s0.Id);
    foreach (var id in st0.Required) TourProgress.Record(ctx.State, s0.Id, new SongResult { SongId = id, Stars = 3 });
    Check(st0.IsCleared(3), "bonus song not required to clear");
}

// Unaffordable choices are disabled and can't be forced.
{
    var ctx = NewCtx(GigEventMode.All);
    var stop = a.AllStops.ElementAt(1);   // hometown decision stop
    StoryEngine.Book(ctx, stop, pool);
    var st = ctx.State.Stop(stop.Id);
    int di = st.Cards.FindIndex(c => c.Kind == CardKinds.Decision);
    Check(di >= 0, "hometown decision drawn at the middle stop");
    ctx.State.Money = 0;
    var views = StoryEngine.Choices(ctx, stop, st.Cards[di]);
    var paid = views.FirstOrDefault(v => v.Cost > 0);
    Check(paid != null && !paid.Enabled && paid.Reason != null, "costly choice disabled when broke");
    Check(StoryEngine.Resolve(ctx, stop, di, paid.Index) != null && ctx.State.Money == 0 && !st.Cards[di].Resolved, "disabled choice can't be resolved");
    Check(StoryEngine.Resolve(ctx, stop, di, views.First(v => v.Enabled).Index) == null && st.Cards[di].Resolved && st.Cards[di].Outcome.Length > 0, "free choice resolves with an outcome");
    Check(StoryEngine.Resolve(ctx, stop, di, 0) != null, "a card can't be decided twice");
}

// Fails cost a few fans (never below zero), replays only pay for improvements.
{
    var ctx = NewCtx(GigEventMode.All);
    var stop = a.AllStops.First();
    StoryEngine.Book(ctx, stop, pool);
    var st = ctx.State.Stop(stop.Id);
    var song = st.Setlist[0];
    var bad = new SongResult { SongId = song, Stars = 1, Accuracy = 0.4 };
    TourProgress.Record(ctx.State, stop.Id, bad);
    var rep = StoryEngine.OnResult(ctx, stop, bad);
    Check(rep.Failed && rep.FansDelta == 0 && StoryEngine.RegionFans(ctx.State, stop.Region) == 0 && rep.Review.Grade == "fail", "fail with no fans: stays at zero, harsh review");
    var good = new SongResult { SongId = song, Stars = 4, Accuracy = 0.95 };
    TourProgress.Record(ctx.State, stop.Id, good);
    var rep2 = StoryEngine.OnResult(ctx, stop, good);
    Check(rep2.FansDelta > 0 && !rep2.Failed, "a good result earns fans");
    var rep3 = StoryEngine.OnResult(ctx, stop, good);
    Check(rep3.FansDelta == 0, "the same result again earns nothing (no farming)");
    int fansNow = StoryEngine.RegionFans(ctx.State, stop.Region);
    var rep4 = StoryEngine.OnResult(ctx, stop, bad);
    Check(rep4.FansDelta < 0 && StoryEngine.RegionFans(ctx.State, stop.Region) == fansNow + rep4.FansDelta && StoryEngine.RegionFans(ctx.State, stop.Region) >= 0, "a bad replay costs a few fans");
    var great = new SongResult { SongId = song, Stars = 5, Accuracy = 1, FullCombo = true };
    TourProgress.Record(ctx.State, stop.Id, great);
    var rep5 = StoryEngine.OnResult(ctx, stop, great);
    Check(rep5.FansDelta > 0 && rep5.Review.Grade == "fc", "improvement pays the difference; full-combo review");
    int money0 = ctx.State.Money;
    foreach (var id in st.Required.Skip(1)) { var r = new SongResult { SongId = id, Stars = 3, Accuracy = 0.8 }; TourProgress.Record(ctx.State, stop.Id, r); StoryEngine.OnResult(ctx, stop, r); }
    Check(st.Paid && ctx.State.Money > money0 && ctx.State.Reviews.Count == 1, "first clear pays the fee and keeps a review");
    int money1 = ctx.State.Money;
    StoryEngine.OnResult(ctx, stop, great);
    Check(ctx.State.Money == money1, "the fee is paid once");
}

// Rehearsal.
{
    var ctx = NewCtx(GigEventMode.All);
    var stop = a.AllStops.First();
    StoryEngine.Book(ctx, stop, pool);
    var st = ctx.State.Stop(stop.Id);
    ctx.State.Money = 10;
    Check(StoryEngine.Rehearse(ctx, stop, st.Setlist[0]) != null && st.Rehearsed == null && ctx.State.Money == 10, "rehearsal needs the money");
    ctx.State.Money = 1000;
    Check(StoryEngine.Rehearse(ctx, stop, st.Setlist[0]) == null && ctx.State.Money == 1000 - StoryEngine.RehearsalCost(stop), "rehearsal paid");
    Check(StoryEngine.Rehearse(ctx, stop, st.Setlist[1]) != null, "one rehearsal per show");
    var r = new SongResult { SongId = st.Setlist[0], Stars = 4, Accuracy = 0.9 };
    int plain = StoryEngine.SongFans(ctx, stop, new StopState(), r);
    Check(StoryEngine.SongFans(ctx, stop, st, r) > plain, "a rehearsed 4-star song earns more fans");
    var rv = StoryEngine.OnResult(ctx, stop, r).Review;
    Check(rv.Stars == 5, "rehearsed hit bumps the review");
}

// Battles: losing can be turned around by replaying.
{
    var ctx = NewCtx(GigEventMode.All);
    Simulate(ctx, First, stars: 3, acc: 0.5, shop: false);
    var bs = battleIds.Select(id => ctx.State.Stop(id)).ToList();
    Check(bs.All(x => x.Battle == "lost"), "weak shows lose the battles");
    var bstop = a.Find(battleIds[0]);
    int rival0 = ctx.State.RivalScore, fans0 = ctx.State.TotalFans;
    foreach (var id in bs[0].Required.ToList())
    {
        var r = new SongResult { SongId = id, Stars = 5, Accuracy = 0.99 };
        TourProgress.Record(ctx.State, bstop.Id, r);
        StoryEngine.OnResult(ctx, bstop, r);
    }
    Check(bs[0].Battle == "won" && ctx.State.RivalScore < rival0 && ctx.State.TotalFans > fans0, "replaying wins the battle and swings fans");
    Check(ctx.State.Money >= 0 && minMoney >= 0, "money still never negative");
}

// Crew lowers event chances.
{
    int keptWith = 0, keptWithout = 0;
    var mishaps = ModifierCatalog.All.Where(m => m.Kind == ModifierKind.Reimplemented && m.Key != ModifierCatalog.Fog).ToList();
    foreach (var hired in new[] { false, true })
        for (ulong sd = 1; sd <= 30; sd++)
        {
            var ctx = NewCtx(GigEventMode.All, sd);
            ctx.Catalog = mishaps;
            if (hired) ctx.State.Crew.Add(Crew.Sound);
            StoryEngine.EnsureStarted(ctx);
            foreach (var stop in a.AllStops.Where(x => x.ModifierCount > 0 && !StoryEngine.HasOffer(ctx, x)))
            {
                ctx.State.PendingEffects.Clear();
                StoryEngine.Book(ctx, stop, pool);
                int n = ctx.State.Stop(stop.Id).Modifiers.Count;
                if (hired) keptWith += n; else keptWithout += n;
            }
        }
    Check(keptWith < keptWithout * 0.75 && keptWith > keptWithout * 0.25, $"sound tech roughly halves mishaps ({keptWith} vs {keptWithout})");
}

// Offers: risky pays more than safe.
{
    var stop = a.AllStops.First(x => x.Leg > 0 && !x.Finale && !StoryEngine.IsHeadline(a, x) && !battleIds.Contains(x.Id));
    int Fee(string offer)
    {
        var ctx = NewCtx(GigEventMode.All);
        for (ulong k = 0; k < 500 && !StoryEngine.HasOffer(ctx, stop); k++) ctx.State.Crew = k % 2 == 0 ? new() { Crew.Manager } : new();
        if (!StoryEngine.HasOffer(ctx, stop)) return -1;
        Check(StoryEngine.Book(ctx, stop, pool, null) != null, "an offer must be picked");
        StoryEngine.Book(ctx, stop, pool, offer);
        var st = ctx.State.Stop(stop.Id);
        foreach (var c in st.Cards.ToList()) StoryEngine.Resolve(ctx, stop, st.Cards.IndexOf(c), StoryEngine.Choices(ctx, stop, c).First(v => v.Enabled).Index);
        ShowReport last = null;
        foreach (var id in st.Setlist.ToList()) { var r = new SongResult { SongId = id, Stars = 4, Accuracy = 0.9 }; TourProgress.Record(ctx.State, stop.Id, r); last = StoryEngine.OnResult(ctx, stop, r) ?? last; }
        return ctx.State.Stop(stop.Id).Offer == offer ? ctx.State.Stop(stop.Id).AwardedFans.Values.Sum() : -2;
    }
    int safeFans = Fee(StoryEngine.Safe), riskyFans = Fee(StoryEngine.Risky);
    Check(safeFans == -1 || riskyFans > safeFans, $"risky festival slot brings more fans ({riskyFans} vs {safeFans})");
}

// ---------------------------------------------------------------- save v2 and migration from v1
{
    var save2 = new TourSave { Current = sa };
    var j2 = save2.ToJson();
    var back2 = TourSave.FromJson(j2);
    Check(back2.ToJson() == j2, "v2 save round trip is lossless");
    Check(back2.Version == 2 && back2.Current.Money == sa.Money && back2.Current.TotalFans == sa.TotalFans && back2.Current.RivalName == sa.RivalName &&
          back2.Current.Crew.SequenceEqual(sa.Crew) && back2.Current.Travel == sa.Travel && back2.Current.Reviews.Count == sa.Reviews.Count, "story state saved");

    // A v1 tour with the hometown show cleared.
    var v1s = new TourState { Id = "v1", Origin = "GBR", Seed = 12345, Instruments = new() { BandInstrument.Guitar } };
    TourProgress.EnsureBooked(v1s, stops[0], library, catalog);
    foreach (var id in v1s.Stop(stops[0].Id).Setlist) TourProgress.Record(v1s, stops[0].Id, new SongResult { SongId = id, Stars = 4, Accuracy = 0.9 });
    var v1json = new TourSave { Current = v1s }.ToJson();
    using (var docv = System.Text.Json.JsonDocument.Parse(v1json)) { }
    // Strip every v2 field to get a real v1 file.
    var node = System.Text.Json.Nodes.JsonNode.Parse(v1json);
    node["Version"] = 1;
    foreach (var f in new[] { "StoryVersion", "Money", "Fans", "Crew", "Travel", "Flags", "Reviews", "RivalName", "RivalScore", "PendingEffects", "SeenCards" }) node["Current"].AsObject().Remove(f);
    foreach (var stn in node["Current"]["Stops"].AsObject())
        foreach (var f in new[] { "Bonus", "Encore", "Added", "Removed", "Offer", "Size", "Cards", "Rehearsed", "AwardedFans", "Paid", "Attempts", "Battle", "LastReview" }) stn.Value.AsObject().Remove(f);
    node.AsObject().Remove("Achievements");
    var v1text = node.ToJsonString();
    Check(!v1text.Contains("Money") && !v1text.Contains("AwardedFans"), "test v1 file has no story fields");
    var mig1 = TourSave.FromJson(v1text);
    var mc = mig1.Current;
    Check(mig1.Version == 2 && mc.StoryVersion == 0 && mc.Fans != null && mc.Crew != null && mc.Flags != null && mc.Reviews != null && mc.PendingEffects != null &&
          mc.SeenCards != null && mig1.Achievements != null && mc.Stops.Values.All(x => x.Cards != null && x.Bonus != null && x.Added != null && x.AwardedFans != null), "v1 save migrates with empty story fields");
    Check(TourProgress.IsCleared(mc, stops[0], 3), "migrated progress kept");
    var mctx = new StoryContext { Plan = a, State = mc, Content = content, MinStars = 3 };
    Check(StoryEngine.EnsureStarted(mctx) && mc.StoryVersion == 1, "story starts on a migrated tour");
    Check(mc.Money > StoryEngine.StartMoney && mc.TotalFans > 0 && mc.Stop(stops[0].Id).Paid && mc.RivalName != null, $"cleared stops are back-paid ({mc.Money} money, {mc.TotalFans} fans)");
    Check(!StoryEngine.EnsureStarted(mctx), "story starts only once");
    var mm = TourSave.FromJson("{\"Version\":1,\"Current\":{\"Id\":\"x\",\"Money\":-50,\"Fans\":{\"A\":-3}}}");
    Check(mm.Current.Money == 0 && mm.Current.Fans["A"] == 0, "negative money/fans in a file are clamped");
    // Old history entries load with empty poster fields.
    var oldHist = TourSave.FromJson("{\"Version\":1,\"History\":[{\"Id\":\"h\",\"BandName\":\"B\"}]}");
    Check(oldHist.History[0].Quotes != null && oldHist.History[0].Route != null && oldHist.History[0].Achievements != null, "v1 history entries get empty poster fields");
}

// ---------------------------------------------------------------- poster and achievements
{
    var poster = TourPoster.Build(a, sa, 3, true, new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc));
    Check(poster.Route.Count == a.StopCount && poster.Route.All(r => r.Cleared), "poster route has every city");
    Check(poster.BestPerRegion.Count == a.Legs.Count, "best performance per region");
    Check(poster.Quotes.Count >= 3 && poster.Quotes.All(q => q.Outlet != null), "press quotes");
    Check(poster.Fans == sa.TotalFans && poster.Money == sa.Money && poster.RivalName == sa.RivalName && poster.BattlesWon == 2, "poster totals and rival");
    Check(TourPoster.RivalLine(poster).Contains(sa.RivalName), "rival line");
    Check(poster.Achievements.Contains("World Conquered"), "completion achievement");
    var asave = new TourSave();
    var first = TourPoster.Award(asave, a, sa, 3, true, DateTime.UtcNow);
    Check(first.Count >= 2 && asave.Achievements.Count == first.Count, $"achievements stored in World Tour's save ({string.Join(", ", first.Select(x => x.Name))})");
    Check(TourPoster.Award(asave, a, sa, 3, true, DateTime.UtcNow).Count == 0, "achievements awarded once");
    var hs = new TourSave { History = { poster } };
    Check(TourSave.FromJson(hs.ToJson()).History[0].Quotes.Count == poster.Quotes.Count, "poster saved in history");
}

// ---------------------------------------------------------------- controller navigation (map and long lists)
{
    // A plus-shaped set of points: centre, east, west, north, south, and a far north one (too steep to be "right" of anything).
    var pts = new List<(double x, double y)> { (0, 0), (10, 1), (-10, -1), (1, -10), (-1, 10), (12, -40) };
    Check(MapNav.Step(pts, 0, NavDir.Right) == 1, "map nav: right goes east");
    Check(MapNav.Step(pts, 0, NavDir.Left) == 2, "map nav: left goes west");
    Check(MapNav.Step(pts, 0, NavDir.Up) == 3, "map nav: up goes north (y grows south)");
    Check(MapNav.Step(pts, 0, NavDir.Down) == 4, "map nav: down goes south");
    Check(MapNav.Step(pts, 2, NavDir.Left) == -1, "map nav: nothing further west");
    Check(MapNav.Step(pts, 1, NavDir.Right) == -1, "map nav: points behind or too far sideways are ignored");
    Check(MapNav.Step(pts, -1, NavDir.Right) == 0 && MapNav.Step(new List<(double, double)>(), 0, NavDir.Up) == -1, "map nav: no selection starts at the first point; empty list");
    // Date line: with wrapping, east of the far-east point is the far-west one.
    var wrap = new List<(double x, double y)> { (5, 50), (95, 50), (50, 50) };
    Check(MapNav.Step(wrap, 1, NavDir.Right) == -1 && MapNav.Step(wrap, 1, NavDir.Right, 100) == 0, "map nav: wraps across the date line only when asked");
    Check(MapNav.Step(wrap, 0, NavDir.Left, 100) == 1, "map nav: west across the date line");
    // Real countries: from France, right/left/up/down land on plausible neighbours, never on itself.
    var proj = new MapProjection(1280, 505);
    var cp = MapNav.CountryPoints(world, proj);
    int fra = world.Get("FRA").Index;
    string Go(NavDir d) { int i = MapNav.Step(cp, fra, d, 1280); return i < 0 ? null : world.Countries[i].Code; }
    Check(new[] { "DEU", "CHE", "ITA", "AUT", "LUX", "BEL", "CZE", "SVN" }.Contains(Go(NavDir.Right)), $"map nav: east of France is a neighbour ({Go(NavDir.Right)})");
    Check(Go(NavDir.Left) != null && world.Get(Go(NavDir.Left)).LabelLon < world.Get("FRA").LabelLon, $"map nav: west of France ({Go(NavDir.Left)})");
    Check(Go(NavDir.Up) != null && world.Get(Go(NavDir.Up)).LabelLat > world.Get("FRA").LabelLat, $"map nav: north of France ({Go(NavDir.Up)})");
    Check(Go(NavDir.Down) != null && world.Get(Go(NavDir.Down)).LabelLat < world.Get("FRA").LabelLat, $"map nav: south of France ({Go(NavDir.Down)})");
    // Every country can be reached from every other by repeated steps (no dead ends that trap the cursor).
    var seen = new HashSet<int> { fra };
    var queue = new Queue<int>(seen);
    while (queue.Count > 0)
    {
        int at = queue.Dequeue();
        foreach (NavDir d in Enum.GetValues(typeof(NavDir)))
        {
            int n = MapNav.Step(cp, at, d, 1280);
            if (n >= 0 && seen.Add(n)) queue.Enqueue(n);
        }
    }
    Check(seen.Count >= world.Countries.Count * 0.95, $"map nav: d-pad reaches almost every country from France ({seen.Count}/{world.Countries.Count})");
    var regions = MapNav.RegionsWestToEast(world);
    Check(regions.Count == world.Countries.Select(c => c.Region).Where(r => !string.IsNullOrEmpty(r)).Distinct().Count(), "map nav: every region listed once");
    Check(regions.All(r => { int i = MapNav.RegionAnchor(world, r); return i >= 0 && world.Countries[i].Region == r; }), "map nav: each region jump lands in that region");
    Check(world.Countries[MapNav.RegionAnchor(world, world.Get("USA").Region)].Code == "USA" || world.CitiesOf(world.Countries[MapNav.RegionAnchor(world, world.Get("USA").Region)].Code).Count >= world.CitiesOf("USA").Count,
        "map nav: region anchor is the country with the most cities");

    // List windowing: the selected row keeps one row of context, the window never runs past the ends.
    Check(ListWindow.Top(5, 8, 0, 4) == 0, "list window: short lists never scroll");
    Check(ListWindow.Top(20, 6, 0, 4) == 0 && ListWindow.Top(20, 6, 0, 5) == 1, "list window: scrolls when the selection reaches the last row");
    Check(ListWindow.Top(20, 6, 10, 10) == 9, "list window: scrolls up when the selection reaches the first row");
    Check(ListWindow.Top(20, 6, 3, 19) == 14 && ListWindow.Top(20, 6, 3, 0) == 0, "list window: clamps at both ends");
    Check(ListWindow.Top(20, 6, 99, -1) == 14, "list window: no selection keeps a valid window");
    bool always = true;
    for (int sel = 0; sel < 20; sel++)
    {
        int top = ListWindow.Top(20, 6, 0, sel);
        if (sel < top || sel >= top + 6) always = false;
        if (sel > 0 && sel < 19 && (sel == top || sel == top + 5)) always = false;
    }
    Check(always, "list window: the selection is always visible with a neighbour on each side");
    Check(ListWindow.Wrap(-1, 5) == 4 && ListWindow.Wrap(7, 5) == 2 && ListWindow.Wrap(3, 0) == 0, "wrap index");
    Check(ListWindow.StepOf(4, 0, 5) == 1 && ListWindow.StepOf(0, 4, 5) == -1 && ListWindow.StepOf(2, 3, 5) == 1 && ListWindow.StepOf(2, 2, 5) == 0, "carousel step direction with wrapping");
}

Console.WriteLine($"{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;
