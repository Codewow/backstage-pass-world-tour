using System;
using System.Collections.Generic;
using System.Linq;

namespace BackstagePass.WorldTour.Model;

/// <summary>Unlock rules and booking of stops (setlist + modifiers), all pure.</summary>
public static class TourProgress
{
    /// <summary>A stop opens when it is the first of the tour, or the previous stop (in tour order) is cleared.
    /// Clearing the last stop of a leg therefore opens the next region.</summary>
    public static bool IsUnlocked(TourPlan plan, TourState state, TourStop stop, int minStarsPerSong)
    {
        if (stop.Number == 0) return true;
        var prev = plan.AllStops.FirstOrDefault(s => s.Number == stop.Number - 1);
        return prev == null || IsCleared(state, prev, minStarsPerSong);
    }

    public static bool IsCleared(TourState state, TourStop stop, int minStarsPerSong) =>
        state.Stop(stop.Id)?.IsCleared(minStarsPerSong) == true;

    public static bool IsLegUnlocked(TourPlan plan, TourState state, TourLeg leg, int minStarsPerSong) =>
        leg.Stops.Count > 0 && IsUnlocked(plan, state, leg.Stops[0], minStarsPerSong);

    /// <summary>The first stop that is unlocked but not cleared (null when the tour is complete).</summary>
    public static TourStop NextStop(TourPlan plan, TourState state, int minStarsPerSong) =>
        plan.AllStops.FirstOrDefault(s => !IsCleared(state, s, minStarsPerSong));

    public static bool IsComplete(TourPlan plan, TourState state, int minStarsPerSong) =>
        plan.StopCount > 0 && plan.AllStops.All(s => IsCleared(state, s, minStarsPerSong));

    /// <summary>
    /// Books a stop the first time it is opened: setlist from the library and modifiers from the catalog.
    /// Booked stops never change afterwards (library changes don't rewrite history).
    /// Returns false when the library has no playable song for the band.
    /// </summary>
    public static bool EnsureBooked(TourState state, TourStop stop, IEnumerable<TourSong> library, IReadOnlyList<GigModifier> modifiers)
    {
        if (state.Stops.TryGetValue(stop.Id, out var existing) && existing.Setlist.Count > 0) return true;
        var songs = SetlistPicker.Pick(library, stop, state.Instruments, state.UsedSongs);
        if (songs.Count == 0) return false;
        var st = existing ?? new StopState();
        st.Setlist = songs.Select(s => s.Id).ToList();
        st.Modifiers = ModifierPicker.Pick(modifiers, stop, state.Instruments).Select(m => m.Key).ToList();
        state.Stops[stop.Id] = st;
        foreach (var id in st.Setlist)
            if (!state.UsedSongs.Contains(id)) state.UsedSongs.Add(id);
        return true;
    }

    /// <summary>Records a result, keeping the best (stars, then score) per song. Returns true if it improved.</summary>
    public static bool Record(TourState state, string stopId, SongResult r)
    {
        var st = state.Stop(stopId);
        if (st == null || r?.SongId == null || !st.Setlist.Contains(r.SongId)) return false;
        if (st.Results.TryGetValue(r.SongId, out var old) && (old.Stars > r.Stars || (old.Stars == r.Stars && old.Score >= r.Score)))
            return false;
        st.Results[r.SongId] = r;
        return true;
    }

    public static TourSummary Summarize(TourPlan plan, TourState state, int minStarsPerSong, bool completed, DateTime now) => new()
    {
        Id = state.Id, BandName = state.BandName, Origin = state.Origin,
        StartedUtc = state.StartedUtc, EndedUtc = now, Completed = completed,
        StopsTotal = plan.StopCount,
        StopsCleared = plan.AllStops.Count(s => IsCleared(state, s, minStarsPerSong)),
        Stars = state.TotalStars,
        Score = state.Stops.Values.SelectMany(s => s.Results.Values).Sum(r => r.Score),
    };
}
