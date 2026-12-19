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

    public Session(WorldData world)
    {
        World = world;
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
        catch (Exception e) { Plugin.L.LogError("Rebuilding the tour failed: " + e.Message); }
    }

    public void Persist()
    {
        try { Save.Save(Plugin.SavePath); }
        catch (Exception e) { Plugin.L.LogError("Saving World Tour progress failed: " + e.Message); }
    }

    public void StartTour(string origin, string bandName, List<BandInstrument> instruments, Dictionary<BandInstrument, BandMember> band, GigEventMode events = GigEventMode.All)
    {
        if (Tour != null && Plan != null) Save.History.Add(TourProgress.Summarize(Plan, Tour, MinStars, false, DateTime.UtcNow));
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
        if (Plan != null) Save.History.Add(TourProgress.Summarize(Plan, Tour, MinStars, completed, DateTime.UtcNow));
        Save.Current = null;
        Plan = null;
        Persist();
    }

    public bool IsComplete => Plan != null && Tour != null && TourProgress.IsComplete(Plan, Tour, MinStars);

    /// <summary>Books the stop (setlist + modifiers + venue) the first time it's opened.</summary>
    public string Book(TourStop stop, List<TourSong> library)
    {
        if (Tour.Stop(stop.Id)?.Setlist.Count > 0) return null;
        var catalog = Plugin.EnableModifiers.Value ? ModifierCatalog.All.Where(m => m.Kind == ModifierKind.Reimplemented || (Plugin.EnableNativeModifiers.Value && GigEffects.NativeReady)).ToList() : new List<GigModifier>();
        var bandForSongs = Tour.Instruments.Where(i => i != BandInstrument.Vocals).ToList();
        if (bandForSongs.Count == 0) return "Your band needs at least one instrument besides vocals (custom songs have no sung parts).";
        var view = new TourState { Instruments = bandForSongs, UsedSongs = Tour.UsedSongs, Stops = Tour.Stops };
        if (!TourProgress.EnsureBooked(view, stop, library, catalog))
            return "No playable custom songs for this band. Add songs to your library (or change the band's instruments).";
        Tour.Stops[stop.Id].Venue = Launcher.VenueFor(stop.Size, stop.Seed).ToString();
        Persist();
        return null;
    }

    public void RecordResult(Gig gig)
    {
        if (Tour == null || gig?.Result == null) return;
        if (TourProgress.Record(Tour, gig.StopId, gig.Result)) Persist();
    }
}
