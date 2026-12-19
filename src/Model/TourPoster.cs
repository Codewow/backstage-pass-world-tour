using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace BackstagePass.WorldTour.Model;

/// <summary>The end-of-tour poster (kept in the tour history) and World Tour's own achievements.</summary>
public static class TourPoster
{
    public sealed class AchievementDef
    {
        public string Id, Name, Text;
        public Func<TourPlan, TourState, int, bool, bool> Earned;
    }

    public static readonly IReadOnlyList<AchievementDef> Achievements = new List<AchievementDef>
    {
        new() { Id = "world_conquered", Name = "World Conquered", Text = "Finish a whole World Tour.", Earned = (p, s, m, done) => done },
        new() { Id = "full_combo", Name = "Not a Single Note Dropped", Text = "Full combo a tour song.",
                Earned = (p, s, m, d) => s.Stops.Values.Any(st => st.Results.Values.Any(r => r.FullCombo)) },
        new() { Id = "rival_crusher", Name = "Rival Crusher", Text = "Win both battle gigs against the rival band.",
                Earned = (p, s, m, d) => { var b = StoryEngine.BattleStops(p); return b.Count > 0 && b.All(id => s.Stop(id)?.Battle == "won"); } },
        new() { Id = "full_crew", Name = "It Takes a Village", Text = "Hire every crew member.", Earned = (p, s, m, d) => Crew.All.All(c => s.HasCrew(c.Key)) },
        new() { Id = "jet_set", Name = "Frequent Flyers", Text = "Upgrade to the chartered plane.", Earned = (p, s, m, d) => s.Travel == TravelMode.Plane },
        new() { Id = "ten_thousand", Name = "Ten Thousand Screaming Fans", Text = "Reach 10,000 fans on one tour.", Earned = (p, s, m, d) => s.TotalFans >= 10000 },
        new() { Id = "money_bags", Name = "Sensible Accountants", Text = "Have 10,000 in the bank at the end of a tour.", Earned = (p, s, m, d) => s.Money >= 10000 },
        new() { Id = "rehearsal_pays", Name = "Practice Makes Perfect", Text = "Get 4+ stars on a rehearsed song.",
                Earned = (p, s, m, d) => s.Stops.Values.Any(st => st.Rehearsed != null && st.Results.TryGetValue(st.Rehearsed, out var r) && r.Stars >= 4) },
        new() { Id = "encore", Name = "One More Song!", Text = "Play an encore.",
                Earned = (p, s, m, d) => s.Stops.Values.Any(st => st.Encore != null && st.Results.ContainsKey(st.Encore)) },
    };

    public static List<AchievementDef> Earned(TourPlan plan, TourState state, int minStars, bool completed) =>
        Achievements.Where(a => a.Earned(plan, state, minStars, completed)).ToList();

    /// <summary>Records newly earned achievements in World Tour's save (never the game's). Returns the new ones.</summary>
    public static List<AchievementRecord> Award(TourSave save, TourPlan plan, TourState state, int minStars, bool completed, DateTime now)
    {
        var added = new List<AchievementRecord>();
        foreach (var a in Earned(plan, state, minStars, completed))
        {
            if (save.Achievements.Any(x => x.Id == a.Id)) continue;
            var rec = new AchievementRecord { Id = a.Id, Name = a.Name, Text = a.Text, Band = state.BandName, EarnedUtc = now };
            save.Achievements.Add(rec);
            added.Add(rec);
        }
        return added;
    }

    /// <summary>The tour summary with the poster: route, fans, money, best show per region, press quotes, rival result.</summary>
    public static TourSummary Build(TourPlan plan, TourState state, int minStars, bool completed, DateTime now)
    {
        var s = TourProgress.Summarize(plan, state, minStars, completed, now);
        s.Fans = state.TotalFans;
        s.Money = state.Money;
        s.RivalName = state.RivalName;
        s.RivalFans = state.RivalScore;
        var battles = StoryEngine.BattleStops(plan).Select(id => state.Stop(id)?.Battle).ToList();
        s.BattlesWon = battles.Count(b => b == "won");
        s.BattlesLost = battles.Count(b => b == "lost");
        s.Route = plan.AllStops.Select(x => new PosterStop
        {
            City = x.City, Country = x.CountryName, Lon = x.Lon, Lat = x.Lat, Cleared = TourProgress.IsCleared(state, x, minStars),
        }).ToList();
        foreach (var leg in plan.Legs)
        {
            var best = leg.Stops
                .SelectMany(x => (state.Stop(x.Id)?.Results.Values ?? Enumerable.Empty<SongResult>()).Select(r => (stop: x, r)))
                .OrderByDescending(t => t.r.Stars).ThenByDescending(t => t.r.Accuracy).ThenByDescending(t => t.r.Score).ThenBy(t => t.r.SongId, StringComparer.Ordinal)
                .FirstOrDefault();
            if (best.r != null)
                s.BestPerRegion.Add($"{leg.Region}: {best.r.SongName ?? "a song"} in {best.stop.City} ({best.r.Stars} stars, " +
                                    $"{(best.r.Accuracy * 100).ToString("F1", CultureInfo.InvariantCulture)}%{(best.r.FullCombo ? ", FC" : "")})");
        }
        // Press quotes: the best reviews, plus the most recent harsh one for balance.
        var quotes = state.Reviews.Select((r, i) => (r, i)).OrderByDescending(t => t.r.Stars).ThenBy(t => t.i).Take(3).Select(t => t.r).ToList();
        var harsh = state.Reviews.LastOrDefault(r => r.Stars <= 2 && !quotes.Contains(r));
        if (harsh != null) quotes.Add(harsh);
        s.Quotes = quotes;
        s.Achievements = Earned(plan, state, minStars, completed).Select(a => a.Name).ToList();
        return s;
    }

    /// <summary>One line on how the rivalry went.</summary>
    public static string RivalLine(TourSummary s)
    {
        if (string.IsNullOrEmpty(s.RivalName)) return null;
        string battles = s.BattlesWon + s.BattlesLost == 0 ? "no battles fought" : $"battles won {s.BattlesWon}, lost {s.BattlesLost}";
        string verdict = s.Fans > s.RivalFans ? $"You out-drew {s.RivalName}" : s.Fans == s.RivalFans ? $"Dead heat with {s.RivalName}" : $"{s.RivalName} out-drew you";
        return $"{verdict}: {s.Fans:N0} fans to their {s.RivalFans:N0} ({battles}).";
    }
}
