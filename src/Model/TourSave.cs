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
    public bool IsCleared(int minStarsPerSong) =>
        Setlist.Count > 0 && Setlist.All(id => Results.TryGetValue(id, out var r) && r.Stars >= minStarsPerSong);
}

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
}

/// <summary>The mode's own progress file. Never touches the game's saves.</summary>
public sealed class TourSave
{
    public const int CurrentVersion = 1;
    public int Version { get; set; } = CurrentVersion;
    public TourState Current { get; set; }
    public List<TourSummary> History { get; set; } = new();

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
        s.History ??= new List<TourSummary>();
        if (s.Current != null)
        {
            var c = s.Current;
            c.Stops ??= new Dictionary<string, StopState>();
            c.Band ??= new Dictionary<BandInstrument, BandMember>();
            c.UsedSongs ??= new List<string>();
            if (c.Instruments == null || c.Instruments.Count == 0) c.Instruments = new List<BandInstrument> { BandInstrument.Guitar };
            if (c.GeneratorVersion <= 0) c.GeneratorVersion = 1;
            foreach (var st in c.Stops.Values)
            {
                st.Setlist ??= new List<string>();
                st.Modifiers ??= new List<string>();
                st.Results ??= new Dictionary<string, SongResult>();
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
