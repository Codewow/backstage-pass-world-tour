using System;
using System.Collections.Generic;
using System.Linq;
using BackstagePass.WorldTour.Game;
using BackstagePass.WorldTour.Model;

namespace BackstagePass.WorldTour;

/// <summary>The loaded save, the regenerated plan of the current tour, and the actions the UI performs.</summary>
internal sealed class Session
{
    public WorldData World { get; }
    public TourSave Save { get; private set; }
    public TourPlan Plan { get; private set; }
    public string LoadProblem { get; private set; }
    public TourState Tour => Save.Current;
    public int MinStars => Plugin.MinStarsPerSong.Value;
    /// <summary>Story text (embedded story.json plus override files from the config folder).</summary>
    public StoryContent Story { get; private set; }
    /// <summary>Song id to display name (set by the UI once the library is read).</summary>
    public Func<string, string> SongName;
    /// <summary>What the last song result did to the story (not saved).</summary>
    public ShowReport LastReport { get; private set; }
    /// <summary>Achievements earned when the last tour ended (not saved here; they are in the save).</summary>
    public List<AchievementRecord> NewAchievements { get; private set; } = new();

    public static string StoryDir => System.IO.Path.Combine(Plugin.DataDir, "story");

    public Session(WorldData world)
    {
        World = world;
        try { Story = StoryContent.Load(StoryDir, m => Plugin.L.LogInfo(m)); }
        catch (Exception e) { Story = new StoryContent(); Plugin.L.LogError("Story content failed to load: " + e.Message); }
        Plugin.L.LogInfo($"World Tour story: {Story.Cards.Count} cards, {Story.Reviews.Count} review lines");
        Save = TourSave.Load(Plugin.SavePath, out var problem);
        LoadProblem = problem;
        if (problem != null) Plugin.L.LogWarning("World Tour save: " + problem);
        Rebuild();
    }

    void Rebuild()
    {
        Plan = null;
        if (Tour == null) return;
        try { Plan = TourGenerator.Generate(World, Tour.Origin, Tour.Seed, Tour.Options()); }
        catch (Exception e) { Plugin.L.LogError("Rebuilding the tour failed: " + e.Message); return; }
        // Tours from before story mode start their story now (cleared stops are back-paid).
        if (StoryEngine.EnsureStarted(Ctx)) Persist();
    }

    /// <summary>The gig events booking may use, after config.</summary>
    public List<GigModifier> Catalog => Plugin.EnableModifiers.Value
        ? ModifierCatalog.All.Where(m => m.Kind == ModifierKind.Reimplemented || (Plugin.EnableNativeModifiers.Value && GigEffects.NativeReady)).ToList()
        : new List<GigModifier>();

    /// <summary>The story context for the current tour (null without one).</summary>
    public StoryContext Ctx => Tour == null || Plan == null ? null : new StoryContext
    {
        Plan = Plan, State = Tour, Content = Story, Catalog = Catalog, MinStars = MinStars, SongName = SongName,
        SongBand = Tour.Instruments.Where(i => i != BandInstrument.Vocals).ToList(),
    };

    public void Persist()
    {
        try { Save.Save(Plugin.SavePath); }
        catch (Exception e) { Plugin.L.LogError("Saving World Tour progress failed: " + e.Message); }
    }

    public void StartTour(string origin, string bandName, List<BandInstrument> instruments, Dictionary<BandInstrument, BandMember> band, GigEventMode events = GigEventMode.All)
    {
        if (Tour != null && Plan != null) Save.History.Add(TourPoster.Build(Plan, Tour, MinStars, false, DateTime.UtcNow));
        LastReport = null;
        var seed = (ulong)DateTime.UtcNow.Ticks ^ Rng.Hash(origin + bandName);
        Save.Current = new TourState
        {
            Id = Guid.NewGuid().ToString("N").Substring(0, 12),
            BandName = string.IsNullOrWhiteSpace(bandName) ? "The Backstage Band" : bandName.Trim(),
            Origin = origin, Seed = seed, StartedUtc = DateTime.UtcNow,
            MaxLegs = Plugin.LegsPerTour.Value, StopsPerLeg = Plugin.StopsPerLeg.Value,
            Instruments = instruments.Count > 0 ? instruments : new List<BandInstrument> { BandInstrument.Guitar },
            Band = band ?? new Dictionary<BandInstrument, BandMember>(),
            Events = events,
        };
        Rebuild();
        Persist();
        Plugin.L.LogInfo($"New World Tour from {World.Get(origin)?.Name}: {Plan?.StopCount} stops in {Plan?.Legs.Count} regions");
    }

    /// <summary>Archives the current tour (completed or abandoned) into the history.</summary>
    public void EndTour(bool completed)
    {
        if (Tour == null) return;
        NewAchievements = new List<AchievementRecord>();
        if (Plan != null)
        {
            Save.History.Add(TourPoster.Build(Plan, Tour, MinStars, completed, DateTime.UtcNow));
            NewAchievements = TourPoster.Award(Save, Plan, Tour, MinStars, completed, DateTime.UtcNow);
        }
        LastReport = null;
        Save.Current = null;
        Plan = null;
        Persist();
    }

    public bool IsComplete => Plan != null && Tour != null && TourProgress.IsComplete(Plan, Tour, MinStars);

    /// <summary>Books the stop (setlist, gig events, venue, story cards) the first time it's opened.
    /// <paramref name="offer"/> is "safe" or "risky" when the stop has a booking offer.</summary>
    public string Book(TourStop stop, List<TourSong> library, string offer = null)
    {
        if (Tour.Stop(stop.Id)?.Setlist.Count > 0) return null;
        var err = StoryEngine.Book(Ctx, stop, library, offer);
        if (err != null) return err;
        var st = Tour.Stops[stop.Id];
        // A risky festival slot is an open-air show; otherwise the venue follows the booked size.
        st.Venue = (st.Offer == StoryEngine.Risky ? (byte)11 : Launcher.VenueFor(st.Size ?? stop.Size, stop.Seed)).ToString();
        Persist();
        return null;
    }

    public void RecordResult(Gig gig)
    {
        if (Tour == null || gig?.Result == null) return;
        TourProgress.Record(Tour, gig.StopId, gig.Result);
        var stop = Plan?.Find(gig.StopId);
        LastReport = stop == null ? null : StoryEngine.OnResult(Ctx, stop, gig.Result);
        Persist();
    }

    /// <summary>Runs a story action against the current tour and saves on success. Returns an error or null.</summary>
    public string Do(Func<StoryContext, string> action)
    {
        var ctx = Ctx;
        if (ctx == null) return "No tour in progress.";
        var err = action(ctx);
        if (err == null) Persist();
        return err;
    }
}
