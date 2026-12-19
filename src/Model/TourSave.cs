using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BackstagePass.WorldTour.Model;

/// <summary>A song result read from the game's results data (read-only copy).</summary>
public sealed class SongResult
{
    public string SongId { get; set; }
    public string SongName { get; set; }
    public long Score { get; set; }
    public int Stars { get; set; }
    public double Accuracy { get; set; }     // 0..1
    public bool FullCombo { get; set; }
    public DateTime PlayedUtc { get; set; }
}

public sealed class StopState
{
    public List<string> Setlist { get; set; } = new();      // song ids, in play order
    public List<string> Modifiers { get; set; } = new();    // modifier keys
    public string Venue { get; set; }                       // game venue id chosen for this stop
    public Dictionary<string, SongResult> Results { get; set; } = new();   // best result per song id

    [JsonIgnore] public int Stars => Setlist.Sum(id => Results.TryGetValue(id, out var r) ? r.Stars : 0);
    /// <summary>Cleared when every required (non-bonus) song has the star target.</summary>
    public bool IsCleared(int minStarsPerSong) =>
        Setlist.Count > 0 && Required.Any() && Required.All(id => Results.TryGetValue(id, out var r) && r.Stars >= minStarsPerSong);
    [JsonIgnore] public IEnumerable<string> Required => Setlist.Where(id => Bonus == null || !Bonus.Contains(id));

    // ---- story (save v2)
    /// <summary>Bonus songs (busking, encore): played for fans, not needed to clear the stop.</summary>
    public List<string> Bonus { get; set; } = new();
    /// <summary>The encore song picked by the player (headline shows; also in Setlist and Bonus).</summary>
    public string Encore { get; set; }
    /// <summary>Gig events added / removed by story choices (still filtered by the tour's gig-events option).</summary>
    public List<string> Added { get; set; } = new();
    public List<string> Removed { get; set; } = new();
    /// <summary>The booking offer taken ("safe" or "risky"), or null.</summary>
    public string Offer { get; set; }
    /// <summary>Venue size actually booked (after fan gating and offers).</summary>
    public VenueSize? Size { get; set; }
    /// <summary>Story cards drawn for this stop (resolved before the show).</summary>
    public List<CardDraw> Cards { get; set; } = new();
    /// <summary>The song rehearsed for this show, or null.</summary>
    public string Rehearsed { get; set; }
    /// <summary>Fans already awarded per song (only improvements earn more).</summary>
    public Dictionary<string, int> AwardedFans { get; set; } = new();
    /// <summary>The gig fee and merch were paid (first clear).</summary>
    public bool Paid { get; set; }
    public int Attempts { get; set; }
    /// <summary>Rival battle outcome: "won", "lost" or null.</summary>
    public string Battle { get; set; }
    /// <summary>The latest press blurb about a song at this stop (shown in the stop panel).</summary>
    public Review LastReview { get; set; }
}

/// <summary>A story card drawn at a stop, and the choice made.</summary>
public sealed class CardDraw
{
    public string CardId { get; set; }
    public string Kind { get; set; }
    public int Chapter { get; set; }
    /// <summary>A setlist song for the {song} placeholder.</summary>
    public string Song { get; set; }
    public int Choice { get; set; } = -1;
    public string Outcome { get; set; }
    [JsonIgnore] public bool Resolved => Choice >= 0;
}

/// <summary>A press blurb.</summary>
public sealed class Review
{
    public string StopId { get; set; }
    public string City { get; set; }
    public string Outlet { get; set; }
    public int Stars { get; set; }
    public string Grade { get; set; }
    public string Text { get; set; }
}

/// <summary>An effect waiting for the next booked show.</summary>
public sealed class PendingEffect
{
    /// <summary>"add", "remove" or "extra".</summary>
    public string Kind { get; set; }
    /// <summary>For add/remove: "any", "chart", "mishap" or a modifier key.</summary>
    public string What { get; set; }
    public string Source { get; set; }
}

public enum TravelMode { Van = 0, Bus = 1, Plane = 2 }

/// <summary>Band member: the character the player chose for one instrument (null = the game's default).</summary>
public sealed class BandMember
{
    public string CosmeticId { get; set; }
    public string DisplayName { get; set; }
}

public sealed class TourState
{
    public string Id { get; set; }
    public string BandName { get; set; } = "The Backstage Band";
    public string Origin { get; set; }
    public ulong Seed { get; set; }
    public int GeneratorVersion { get; set; } = TourOptions.GeneratorVersion;
    public int MaxLegs { get; set; } = 6;
    public int StopsPerLeg { get; set; } = 3;
    public DateTime StartedUtc { get; set; }
    public List<BandInstrument> Instruments { get; set; } = new() { BandInstrument.Guitar };
    public Dictionary<BandInstrument, BandMember> Band { get; set; } = new();
    public Dictionary<string, StopState> Stops { get; set; } = new();
    /// <summary>Song ids in the order they were first booked (for no-repeat setlists).</summary>
    public List<string> UsedSongs { get; set; } = new();
    /// <summary>Which booked gig events are actually played (events are still booked, so switching back restores them).</summary>
    public GigEventMode Events { get; set; } = GigEventMode.All;

    // ---- story (save v2)
    /// <summary>0 = the story hasn't started for this tour (a v1 tour): it is started, and cleared stops back-paid, on load.</summary>
    public int StoryVersion { get; set; }
    public int Money { get; set; }
    /// <summary>Fans per region (the leg's region name).</summary>
    public Dictionary<string, int> Fans { get; set; } = new();
    /// <summary>Hired crew keys (see <see cref="Crew"/>).</summary>
    public List<string> Crew { get; set; } = new();
    public TravelMode Travel { get; set; } = TravelMode.Van;
    public List<string> Flags { get; set; } = new();
    /// <summary>Press reviews kept for the tour poster (one per cleared show).</summary>
    public List<Review> Reviews { get; set; } = new();
    public string RivalName { get; set; }
    /// <summary>The rival band's fans.</summary>
    public int RivalScore { get; set; }
    public List<PendingEffect> PendingEffects { get; set; } = new();
    /// <summary>Story card ids already shown this tour (cards don't repeat).</summary>
    public List<string> SeenCards { get; set; } = new();
    [JsonIgnore] public int TotalFans => Fans.Values.Sum();
    public bool HasCrew(string key) => Crew.Contains(key);
    public bool HasFlag(string key) => Flags.Contains(key);

    public TourOptions Options() => new() { MaxLegs = MaxLegs, StopsPerLeg = StopsPerLeg, HomeStops = 3 };

    public StopState Stop(string id) => Stops.TryGetValue(id, out var s) ? s : null;

    public int TotalStars => Stops.Values.Sum(s => s.Stars);
}

public sealed class TourSummary
{
    public string Id { get; set; }
    public string BandName { get; set; }
    public string Origin { get; set; }
    public DateTime StartedUtc { get; set; }
    public DateTime EndedUtc { get; set; }
    public bool Completed { get; set; }
    public int StopsCleared { get; set; }
    public int StopsTotal { get; set; }
    public int Stars { get; set; }
    public long Score { get; set; }

    // ---- tour poster (save v2; empty for older history entries)
    public int Fans { get; set; }
    public int Money { get; set; }
    public string RivalName { get; set; }
    public int RivalFans { get; set; }
    public int BattlesWon { get; set; }
    public int BattlesLost { get; set; }
    public List<PosterStop> Route { get; set; } = new();
    public List<string> BestPerRegion { get; set; } = new();
    public List<Review> Quotes { get; set; } = new();
    public List<string> Achievements { get; set; } = new();
}

public sealed class PosterStop
{
    public string City { get; set; }
    public string Country { get; set; }
    public double Lon { get; set; }
    public double Lat { get; set; }
    public bool Cleared { get; set; }
}

/// <summary>An achievement earned in World Tour (kept only in World Tour's own save).</summary>
public sealed class AchievementRecord
{
    public string Id { get; set; }
    public string Name { get; set; }
    public string Text { get; set; }
    public string Band { get; set; }
    public DateTime EarnedUtc { get; set; }
}

/// <summary>The mode's own progress file. Never touches the game's saves.</summary>
public sealed class TourSave
{
    public const int CurrentVersion = 2;
    public int Version { get; set; } = CurrentVersion;
    public TourState Current { get; set; }
    public List<TourSummary> History { get; set; } = new();
    /// <summary>World Tour's own achievements (never the game's).</summary>
    public List<AchievementRecord> Achievements { get; set; } = new();

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    /// <summary>Parses and migrates. Throws <see cref="NotSupportedException"/> for files from a newer version.</summary>
    public static TourSave FromJson(string json)
    {
        using (var doc = JsonDocument.Parse(json))
        {
            int v = doc.RootElement.TryGetProperty("Version", out var ve) && ve.ValueKind == JsonValueKind.Number ? ve.GetInt32() : 0;
            if (v > CurrentVersion) throw new NotSupportedException($"save version {v} is newer than this mod ({CurrentVersion})");
        }
        var save = JsonSerializer.Deserialize<TourSave>(json, Json) ?? new TourSave();
        Migrate(save);
        return save;
    }

    static void Migrate(TourSave s)
    {
        // v0 (pre-release, no Version field): same shape; fill defaults.
        // v1 -> v2: story fields. Missing lists are filled here; StoryVersion stays 0, so the session starts the
        // story for the tour on load and back-pays fans and money for stops already cleared (StoryEngine.EnsureStarted).
        s.History ??= new List<TourSummary>();
        s.Achievements ??= new List<AchievementRecord>();
        foreach (var h in s.History)
        {
            h.Route ??= new List<PosterStop>(); h.BestPerRegion ??= new List<string>();
            h.Quotes ??= new List<Review>(); h.Achievements ??= new List<string>();
        }
        if (s.Current != null)
        {
            var c = s.Current;
            c.Stops ??= new Dictionary<string, StopState>();
            c.Band ??= new Dictionary<BandInstrument, BandMember>();
            c.UsedSongs ??= new List<string>();
            if (c.Instruments == null || c.Instruments.Count == 0) c.Instruments = new List<BandInstrument> { BandInstrument.Guitar };
            if (c.GeneratorVersion <= 0) c.GeneratorVersion = 1;
            c.Fans ??= new Dictionary<string, int>();
            c.Crew ??= new List<string>();
            c.Flags ??= new List<string>();
            c.Reviews ??= new List<Review>();
            c.PendingEffects ??= new List<PendingEffect>();
            c.SeenCards ??= new List<string>();
            if (c.Money < 0) c.Money = 0;
            foreach (var k in c.Fans.Keys.ToList()) if (c.Fans[k] < 0) c.Fans[k] = 0;
            if (!Enum.IsDefined(typeof(TravelMode), c.Travel)) c.Travel = TravelMode.Van;
            foreach (var st in c.Stops.Values)
            {
                st.Setlist ??= new List<string>();
                st.Modifiers ??= new List<string>();
                st.Results ??= new Dictionary<string, SongResult>();
                st.Bonus ??= new List<string>();
                st.Added ??= new List<string>();
                st.Removed ??= new List<string>();
                st.Cards ??= new List<CardDraw>();
                st.AwardedFans ??= new Dictionary<string, int>();
            }
        }
        s.Version = CurrentVersion;
    }

    /// <summary>Loads the file; a missing file gives an empty save. A corrupt or newer file is moved aside
    /// (never overwritten) and an empty save is returned with <paramref name="problem"/> set.</summary>
    public static TourSave Load(string path, out string problem)
    {
        problem = null;
        if (!File.Exists(path)) return new TourSave();
        try { return FromJson(File.ReadAllText(path)); }
        catch (Exception e)
        {
            var aside = path + ".unreadable-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss");
            try { File.Copy(path, aside, true); } catch { }
            problem = $"{e.Message} (kept a copy as {Path.GetFileName(aside)})";
            return new TourSave();
        }
    }

    /// <summary>Atomic write: temp file then replace, keeping the previous file as .bak.</summary>
    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, ToJson());
        if (File.Exists(path)) File.Replace(tmp, path, path + ".bak", true);
        else File.Move(tmp, path);
    }
}
