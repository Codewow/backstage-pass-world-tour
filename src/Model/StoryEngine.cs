using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace BackstagePass.WorldTour.Model;

/// <summary>Crew members the band can hire (once each).</summary>
public static class Crew
{
    public const string Sound = "sound", Guitar = "guitar", Manager = "manager", Lighting = "lighting";

    public sealed class Info
    {
        public string Key, Name, Description;
        public int Cost;
    }

    public static readonly IReadOnlyList<Info> All = new List<Info>
    {
        new() { Key = Sound, Name = "Sound tech", Cost = 800, Description = "Halves the chance of Equipment Malfunction and Hard to See." },
        new() { Key = Guitar, Name = "Guitar tech", Cost = 800, Description = "Halves the chance of chart modifiers (swaps, Strum Only...)." },
        new() { Key = Manager, Name = "Manager+", Cost = 1500, Description = "More booking offers and 15% better gig fees." },
        new() { Key = Lighting, Name = "Lighting designer", Cost = 1000, Description = "Lasers! Unlocks light-show cards." },
    };

    public static Info Get(string key) => All.FirstOrDefault(c => c.Key == key);

    /// <summary>Upkeep: each crew member takes this share of every gig fee.</summary>
    public const double UpkeepShare = 0.05;
}

public static class Travel
{
    public static int Cost(TravelMode m) => m switch { TravelMode.Bus => 1500, TravelMode.Plane => 5000, _ => 0 };
    public static string Name(TravelMode m) => m switch { TravelMode.Bus => "Tour bus", TravelMode.Plane => "Chartered plane", _ => "Van" };
    public static string Description(TravelMode m) => m switch
    {
        TravelMode.Bus => "Fewer breakdowns and road trouble. Has a fridge.",
        TravelMode.Plane => "Crosses oceans without getting stranded. Hardly any road trouble.",
        _ => "Held together with tape and optimism.",
    };
}

/// <summary>Everything the story needs to act on a tour.</summary>
public sealed class StoryContext
{
    public TourPlan Plan;
    public TourState State;
    public StoryContent Content;
    /// <summary>The gig events booking may use (the session's catalog, after config).</summary>
    public IReadOnlyList<GigModifier> Catalog = ModifierCatalog.All;
    public int MinStars = 3;
    /// <summary>Instruments songs are booked for (the line-up without vocals). Null = derived from the state.</summary>
    public IReadOnlyCollection<BandInstrument> SongBand;
    /// <summary>Song id to display name (for {song}); null = the id.</summary>
    public Func<string, string> SongName;

    public IReadOnlyCollection<BandInstrument> Band => SongBand ?? State.Instruments.Where(i => i != BandInstrument.Vocals).ToList();
    public GigModifier Find(string key) => Catalog?.FirstOrDefault(m => m.Key == key) ?? ModifierCatalog.Get(key);
    public string Name(string songId) => songId == null ? null : SongName?.Invoke(songId) ?? songId;
    public GigEventMode Mode => State.Events;
}

/// <summary>What one song result did to the story, for the UI.</summary>
public sealed class ShowReport
{
    public string StopId, SongId;
    public int FansDelta;
    public bool Failed;
    public Review Review;
    public bool StopCleared;
    public int Fee, Merch, Upkeep;
    public Review ShowReview;
    public string Battle;
    public int BattleRating, BattleTarget;
    public int RivalSwing;
    public int MoneyEarned => Math.Max(0, Fee + Merch - Upkeep);
}

public sealed class ChoiceView
{
    public int Index;
    public string Text;
    public bool Enabled;
    public string Reason;
    public int Cost, Money, Fans, RivalFans;
    public bool ChangesEvents, ExtraSong;
}

/// <summary>
/// Story mode rules: fans, money, crew, travel, booking offers, story cards, the rival and reviews.
/// Pure and deterministic: every random draw uses a per-stop seed, so the same tour and the same choices give the same story.
/// Nothing here touches the game; all of it lives in World Tour's save.
/// </summary>
public static class StoryEngine
{
    public const int StartMoney = 300, RivalStartFans = 150;
    public const string Safe = "safe", Risky = "risky";
    public static readonly int[] VenueFee = { 150, 400, 900, 2000 };
    /// <summary>Effective fans needed per venue size (club, theater, arena, stadium).</summary>
    public static readonly int[] FanThreshold = { 0, 150, 700, 1800 };

    // ------------------------------------------------------------------ chapters and stop roles

    /// <summary>Chapter 1..6 for a leg: the six regions of a default tour map to the six chapters; other tour lengths are spread over them.</summary>
    public static int Chapter(int leg, int legCount)
    {
        if (legCount <= 1 || leg <= 0) return 1;
        if (leg >= legCount - 1) return 6;
        return Math.Clamp(1 + (int)Math.Round(leg * 5.0 / (legCount - 1), MidpointRounding.AwayFromZero), 1, 6);
    }

    public static int ChapterOf(TourPlan plan, TourStop stop) => Chapter(stop.Leg, plan.Legs.Count);

    /// <summary>Numbers in cards grow with the chapter, so late-tour money matters as much as early-tour money.</summary>
    public static double Scale(int chapter) => 1 + 0.5 * (Math.Clamp(chapter, 1, 6) - 1);
    public static int ScaleMoney(int v, int chapter) => (int)(Math.Round(v * Scale(chapter) / 10.0, MidpointRounding.AwayFromZero) * 10);
    public static int ScaleFans(int v, int chapter) => (int)(Math.Round(v * Scale(chapter) / 5.0, MidpointRounding.AwayFromZero) * 5);

    static TourLeg LegOf(TourPlan plan, TourStop stop) => plan.Legs.FirstOrDefault(l => l.Index == stop.Leg);

    /// <summary>The last stop of each region is a headline show: a longer setlist and an encore.</summary>
    public static bool IsHeadline(TourPlan plan, TourStop stop)
    {
        var leg = LegOf(plan, stop);
        return leg != null && leg.Stops.Count > 0 && leg.Stops[^1].Id == stop.Id;
    }

    /// <summary>First stop of the first leg of a chapter (the chapter intro).</summary>
    public static bool IsChapterStart(TourPlan plan, TourStop stop)
    {
        if (stop.IndexInLeg != 0) return false;
        int ch = ChapterOf(plan, stop);
        return stop.Leg == 0 || Chapter(stop.Leg - 1, plan.Legs.Count) != ch;
    }

    /// <summary>The middle stop of the first leg of a chapter carries the chapter's big decision.</summary>
    public static bool IsDecisionStop(TourPlan plan, TourStop stop)
    {
        var leg = LegOf(plan, stop);
        if (leg == null || leg.Stops.Count == 0) return false;
        int ch = ChapterOf(plan, stop);
        if (stop.Leg > 0 && Chapter(stop.Leg - 1, plan.Legs.Count) == ch) return false;
        return stop.IndexInLeg == leg.Stops.Count / 2;
    }

    /// <summary>The first stop of a leg on another continent than home.</summary>
    public static bool IsOverseasStart(TourPlan plan, TourStop stop)
    {
        var home = plan.Legs.FirstOrDefault()?.Stops.FirstOrDefault();
        return stop.IndexInLeg == 0 && stop.Leg > 0 && home?.Continent != null && stop.Continent != null && stop.Continent != home.Continent;
    }

    /// <summary>The two rival battle gigs (about 40% and 75% through the tour; never the first stop or the finale).</summary>
    public static List<string> BattleStops(TourPlan plan)
    {
        var all = plan.AllStops.ToList();
        var ids = new List<string>();
        if (all.Count < 4) return ids;
        foreach (var f in new[] { 0.4, 0.75 })
        {
            int i = Math.Clamp((int)Math.Round(f * (all.Count - 1)), 1, all.Count - 2);
            while (i < all.Count - 1 && ids.Contains(all[i].Id)) i++;
            if (i < all.Count - 1) ids.Add(all[i].Id);
        }
        return ids;
    }

    public static bool IsBattle(TourPlan plan, TourStop stop) => BattleStops(plan).Contains(stop.Id);

    /// <summary>Show rating to beat at a battle gig (0..100): rises with the stop's difficulty.</summary>
    public static int BattleTarget(TourStop stop) => (int)Math.Round(62 + 25 * stop.Tier);

    /// <summary>The band's show rating (0..100) from the best results of the required songs: stars count 60, accuracy 40.</summary>
    public static int ShowRating(StopState st)
    {
        var rs = st.Required.Select(id => st.Results.TryGetValue(id, out var r) ? r : null).ToList();
        if (rs.Count == 0 || rs.Any(r => r == null)) return 0;
        return (int)Math.Round(rs.Average(r => Math.Min(r.Stars, 5) / 5.0 * 60 + Math.Clamp(r.Accuracy, 0, 1) * 40));
    }

    // ------------------------------------------------------------------ economy

    public static int Basis(TourStop stop) => (int)Math.Round(20 + 80 * Math.Clamp(stop.Tier, 0, 1));
    public static int RegionFans(TourState s, string region) => region != null && s.Fans.TryGetValue(region, out var f) ? f : 0;

    /// <summary>Fans that count for venue size in a region: the region's own plus a third of the band's fans elsewhere.</summary>
    public static int EffectiveFans(TourState s, string region)
    {
        int r = RegionFans(s, region);
        return r + (s.TotalFans - r) / 3;
    }

    public static VenueSize AllowedSize(int effectiveFans)
    {
        for (int i = FanThreshold.Length - 1; i > 0; i--) if (effectiveFans >= FanThreshold[i]) return (VenueSize)i;
        return VenueSize.Club;
    }

    /// <summary>The venue a stop gets: the smaller of its planned size and what the region's fans allow.
    /// The finale is always a stadium; a risky festival slot ignores the fan cap; a safe offer is one size smaller.</summary>
    public static VenueSize BookedSize(TourState s, TourStop stop, string offer = null)
    {
        if (stop.Finale) return VenueSize.Stadium;
        if (offer == Risky) return stop.Size;
        var allowed = AllowedSize(EffectiveFans(s, stop.Region));
        var size = (VenueSize)Math.Min((int)stop.Size, (int)allowed);
        if (offer == Safe && size > VenueSize.Club) size--;
        return size;
    }

    public static void AddFans(TourState s, string region, int delta)
    {
        if (region == null || delta == 0) return;
        s.Fans[region] = Math.Max(0, RegionFans(s, region) + delta);
    }

    public static void Earn(TourState s, int amount) { if (amount > 0) s.Money += amount; }

    /// <summary>Spends money if there is enough. Money never goes below zero.</summary>
    public static bool TrySpend(TourState s, int amount)
    {
        if (amount < 0 || amount > s.Money) return false;
        s.Money -= amount;
        return true;
    }

    /// <summary>Fans a song result is worth (before subtracting what that song already earned).</summary>
    public static int SongFans(StoryContext ctx, TourStop stop, StopState st, SongResult r)
    {
        if (r == null || r.Stars < ctx.MinStars) return 0;
        double b = Basis(stop);
        double v = b * Math.Min(r.Stars, 5) / 5.0;
        if (r.FullCombo) v *= 1.25;
        v += b * 0.5;                                               // clearing the song
        if (IsHeadline(ctx.Plan, stop)) v *= 1.25;
        if (st.Offer == Risky) v *= 1.4; else if (st.Offer == Safe) v *= 0.85;
        if (st.Encore == r.SongId) v *= 1.5;
        if (st.Rehearsed == r.SongId && r.Stars >= 4) v *= 1.5;
        return (int)Math.Round(v);
    }

    /// <summary>Fans lost for a song under the star target (a little; never below zero).</summary>
    public static int FailLoss(TourState s, TourStop stop) => Math.Min(RegionFans(s, stop.Region), Math.Max(5, (int)Math.Round(Basis(stop) * 0.3)));

    public static int RehearsalCost(TourStop stop) => (int)(Math.Round((100 + 400 * stop.Tier) / 10) * 10);

    // ------------------------------------------------------------------ starting the story

    public static string MakeRivalName(StoryContent content, ulong seed, string bandName)
    {
        var rng = new Rng(seed ^ Rng.Hash("rival"));
        var a = content?.RivalNames?.First; var b = content?.RivalNames?.Second;
        if (a == null || b == null || a.Count == 0 || b.Count == 0) return "The Other Band";
        for (int i = 0; i < 8; i++)
        {
            var n = $"The {rng.Pick(a)} {rng.Pick(b)}";
            if (!string.Equals(n, bandName, StringComparison.OrdinalIgnoreCase)) return n;
        }
        return "The Other Band";
    }

    /// <summary>Starts the story for a tour that has none yet (a new tour, or a tour from a v1 save): starting money,
    /// a rival, and back pay (fans, fees) for stops already cleared. Returns true when it changed the state.</summary>
    public static bool EnsureStarted(StoryContext ctx)
    {
        var s = ctx.State;
        if (s.StoryVersion > 0) return false;
        s.Money += StartMoney;
        s.RivalName ??= MakeRivalName(ctx.Content, s.Seed, s.BandName);
        s.RivalScore = Math.Max(s.RivalScore, RivalStartFans);
        if (ctx.Plan != null)
            foreach (var stop in ctx.Plan.AllStops)
            {
                var st = s.Stop(stop.Id);
                if (st == null || st.Paid || !st.IsCleared(ctx.MinStars)) continue;
                foreach (var id in st.Required)
                    if (st.Results.TryGetValue(id, out var r)) AwardSong(ctx, stop, st, r);
                PayShow(ctx, stop, st, new ShowReport(), keepReview: false);
            }
        s.StoryVersion = 1;
        return true;
    }

    static int AwardSong(StoryContext ctx, TourStop stop, StopState st, SongResult r)
    {
        int target = SongFans(ctx, stop, st, r);
        st.AwardedFans.TryGetValue(r.SongId, out var had);
        int gain = Math.Max(0, target - had);
        if (gain > 0) { AddFans(ctx.State, stop.Region, gain); st.AwardedFans[r.SongId] = target; }
        return gain;
    }

    // ------------------------------------------------------------------ booking

    /// <summary>Whether this stop offers a choice of two gigs (safe or a risky festival slot).</summary>
    public static bool HasOffer(StoryContext ctx, TourStop stop)
    {
        if (stop.Leg == 0 || stop.Finale || IsHeadline(ctx.Plan, stop) || IsBattle(ctx.Plan, stop)) return false;
        double chance = ctx.State.HasCrew(Crew.Manager) ? 0.5 : 0.3;
        return new Rng(stop.Seed ^ Rng.Hash("story:offer")).NextDouble() < chance;
    }

    /// <summary>
    /// Books a stop: setlist and gig events (the classic rules), then the story layer: a longer setlist at headline
    /// shows, the booking offer, crew lowering event chances, the venue size from fans, effects waiting from earlier
    /// choices, and the pre-show story cards. Returns an error or null. Already-booked stops are left alone.
    /// </summary>
    public static string Book(StoryContext ctx, TourStop stop, IEnumerable<TourSong> library, string offer = null)
    {
        var s = ctx.State;
        if (s.Stop(stop.Id)?.Setlist.Count > 0) return null;
        EnsureStarted(ctx);
        bool hasOffer = HasOffer(ctx, stop);
        if (!hasOffer) offer = null;
        else if (offer != Safe && offer != Risky) return "Pick one of the two offers first.";
        var band = ctx.Band.ToList();
        if (band.Count == 0) return "Your band needs at least one instrument besides vocals (custom songs have no sung parts).";
        var lib = (library ?? Enumerable.Empty<TourSong>()).ToList();

        var booked = stop.Clone();
        if (IsHeadline(ctx.Plan, stop)) booked.SongCount = Math.Min(6, booked.SongCount + 1);
        if (offer == Safe) booked.ModifierCount = Math.Max(0, booked.ModifierCount - 1);
        if (offer == Risky) booked.ModifierCount = Math.Min(3, booked.ModifierCount + 1);
        var view = new TourState { Instruments = band, UsedSongs = s.UsedSongs, Stops = s.Stops };
        if (!TourProgress.EnsureBooked(view, booked, lib, ctx.Catalog ?? Array.Empty<GigModifier>()))
            return "No playable custom songs for this band. Add songs to your library (or change the band's instruments).";
        var st = s.Stops[stop.Id];

        // Crew: a sound tech halves the chance of highway mishaps, a guitar tech the chance of chart modifiers.
        var crewRng = new Rng(stop.Seed ^ Rng.Hash("story:crew"));
        st.Modifiers = st.Modifiers.Where(k =>
        {
            double roll = crewRng.NextDouble();
            var m = ctx.Find(k);
            bool halved = m != null && ((m.Kind == ModifierKind.Native && s.HasCrew(Crew.Guitar)) ||
                                        ((k == ModifierCatalog.Malfunction || k == ModifierCatalog.Blink) && s.HasCrew(Crew.Sound)));
            return !halved || roll >= 0.5;
        }).ToList();

        st.Offer = offer;
        st.Size = BookedSize(s, stop, offer);

        // Effects waiting for this show.
        var pending = s.PendingEffects.ToList();
        s.PendingEffects.Clear();
        int n = 0;
        foreach (var p in pending)
        {
            string salt = "pending:" + n++ + ":" + p.Source;
            if (p.Kind == "extra") AddExtraSong(ctx, stop, st, lib, salt);
            else if (p.Kind == "add") TryAddEvent(ctx, stop, st, p.What, salt);
            else if (p.Kind == "remove") TryRemoveEvent(ctx, stop, st, p.What, salt);
        }

        st.Cards = DrawCards(ctx, stop, st);
        return null;
    }

    static void AddExtraSong(StoryContext ctx, TourStop stop, StopState st, List<TourSong> lib, string salt)
    {
        var one = stop.Clone();
        one.SongCount = 1;
        one.Seed = Rng.Mix(stop.Seed, "extra:" + salt);
        var used = ctx.State.UsedSongs.Concat(st.Setlist).Distinct().ToList();
        var pick = SetlistPicker.Pick(lib.Where(x => !st.Setlist.Contains(x.Id)), one, ctx.Band, used).FirstOrDefault();
        if (pick == null) return;
        st.Setlist.Add(pick.Id);
        st.Bonus.Add(pick.Id);
        if (!ctx.State.UsedSongs.Contains(pick.Id)) ctx.State.UsedSongs.Add(pick.Id);
    }

    // ------------------------------------------------------------------ gig events (always through GigEventMode)

    public static IEnumerable<string> ActiveEventKeys(StopState st) =>
        st.Modifiers.Concat(st.Added ?? new List<string>()).Distinct().Where(k => st.Removed == null || !st.Removed.Contains(k));

    /// <summary>The gig events that will actually play at a stop: booked + added - removed, filtered by the tour's option.</summary>
    public static List<GigModifier> ActiveEvents(StoryContext ctx, StopState st) =>
        ActiveEventKeys(st).Select(ctx.Find).Where(m => m != null && ctx.Mode.Allows(m)).ToList();

    static bool Matches(string what, GigModifier m) => what switch
    {
        "any" => true,
        "chart" => m.Kind == ModifierKind.Native,
        "mishap" => m.Kind == ModifierKind.Reimplemented,
        _ => m.Key == what,
    };

    /// <summary>Events a choice could add here (allowed by the tour's option, fit the band, don't clash with tonight's events).</summary>
    public static List<GigModifier> AddCandidates(StoryContext ctx, TourStop stop, StopState st, string what)
    {
        if (string.IsNullOrEmpty(what) || ctx.Mode == GigEventMode.Off || ctx.Catalog == null) return new List<GigModifier>();
        var active = ActiveEventKeys(st).Select(ctx.Find).Where(m => m != null).ToList();
        return ctx.Catalog
            .Where(m => Matches(what, m) && ctx.Mode.Allows(m) && m.AppliesTo(ctx.Band) && m.MinTier <= stop.Tier + 0.25)
            .Where(m => active.All(a => a.Key != m.Key && !a.ConflictsWith.Contains(m.Key) && !m.ConflictsWith.Contains(a.Key)
                                        && !(a.Kind == ModifierKind.Native && m.Kind == ModifierKind.Native && (a.Flags & m.Flags) != 0)))
            .OrderBy(m => m.Key, StringComparer.Ordinal).ToList();
    }

    public static List<GigModifier> RemoveCandidates(StoryContext ctx, StopState st, string what) =>
        string.IsNullOrEmpty(what) ? new List<GigModifier>() : ActiveEvents(ctx, st).Where(m => Matches(what, m)).OrderBy(m => m.Key, StringComparer.Ordinal).ToList();

    static GigModifier TryAddEvent(StoryContext ctx, TourStop stop, StopState st, string what, string salt)
    {
        var c = AddCandidates(ctx, stop, st, what);
        if (c.Count == 0) return null;
        var m = new Rng(stop.Seed ^ Rng.Hash("story:add:" + salt)).Pick(c);
        if (!ctx.Mode.Allows(m)) return null;   // belt and braces
        if (st.Removed.Contains(m.Key)) st.Removed.Remove(m.Key);
        if (!st.Modifiers.Contains(m.Key) && !st.Added.Contains(m.Key)) st.Added.Add(m.Key);
        return m;
    }

    static GigModifier TryRemoveEvent(StoryContext ctx, TourStop stop, StopState st, string what, string salt)
    {
        var c = RemoveCandidates(ctx, st, what);
        if (c.Count == 0) return null;
        var m = new Rng(stop.Seed ^ Rng.Hash("story:remove:" + salt)).Pick(c);
        if (st.Added.Contains(m.Key)) st.Added.Remove(m.Key); else if (!st.Removed.Contains(m.Key)) st.Removed.Add(m.Key);
        return m;
    }

    /// <summary>Whether the tour's option allows any event of this kind for the band at all (for next-show effects).</summary>
    static bool ModeAllowsAny(StoryContext ctx, string what) =>
        ctx.Mode != GigEventMode.Off && ctx.Catalog != null && ctx.Catalog.Any(m => Matches(what, m) && ctx.Mode.Allows(m) && m.AppliesTo(ctx.Band));

    // ------------------------------------------------------------------ cards

    public static bool Meets(StoryContext ctx, StoryCondition c, int chapter, string region, out string reason)
    {
        reason = null;
        if (c == null) return true;
        var s = ctx.State;
        if (c.Chapters is { Length: 2 } ch && (chapter < ch[0] || chapter > ch[1])) { reason = "Not in this chapter"; return false; }
        if (c.Crew != null) foreach (var k in c.Crew) if (!s.HasCrew(k)) { reason = "Needs a " + (Crew.Get(k)?.Name.ToLowerInvariant() ?? k); return false; }
        if (c.NotCrew != null && c.NotCrew.Any(s.HasCrew)) { reason = "Your crew wouldn't allow it"; return false; }
        if (c.MinTravel.HasValue && s.Travel < c.MinTravel.Value) { reason = "Needs a " + Travel.Name(c.MinTravel.Value).ToLowerInvariant(); return false; }
        if (c.MaxTravel.HasValue && s.Travel > c.MaxTravel.Value) { reason = "Not with your current ride"; return false; }
        if (c.Flags != null && !c.Flags.All(s.HasFlag)) { reason = "Not available"; return false; }
        if (c.NotFlags != null && c.NotFlags.Any(s.HasFlag)) { reason = "Not available"; return false; }
        if (c.MinFans > 0 && RegionFans(s, region) < ScaleFans(c.MinFans, chapter)) { reason = $"Needs {ScaleFans(c.MinFans, chapter):N0} fans here"; return false; }
        return true;
    }

    public static StoryCard Card(StoryContext ctx, string id) => ctx.Content?.Cards.FirstOrDefault(c => c.Id == id);

    static StoryCard PickCard(StoryContext ctx, Rng rng, TourStop stop, int chapter, Func<StoryCard, bool> kind, bool allowSeen = false)
    {
        var eligible = (ctx.Content?.Cards ?? new List<StoryCard>())
            .Where(c => kind(c) && Meets(ctx, c.When, chapter, stop.Region, out _))
            .OrderBy(c => c.Id, StringComparer.Ordinal).ToList();
        var pool = eligible.Where(c => !ctx.State.SeenCards.Contains(c.Id)).ToList();
        if (pool.Count == 0 && allowSeen) pool = eligible;   // repeatable kinds: prefer unseen, fall back to seen
        double roll = rng.NextDouble();
        if (pool.Count == 0) return null;
        double W(StoryCard c) => Math.Max(0.01, c.Weight) * (c.HasTag("travel") ? Math.Max(0.2, 1 - 0.4 * (int)ctx.State.Travel) : 1);
        double pick = roll * pool.Sum(W);
        foreach (var c in pool) { pick -= W(c); if (pick <= 0) return c; }
        return pool[^1];
    }

    /// <summary>Chance of a random event card before a show: more in later chapters, fewer with a better ride and more crew.</summary>
    public static double EventChance(TourState s, int chapter) =>
        Math.Clamp(0.45 + 0.07 * (chapter - 1) - 0.06 * (int)s.Travel - 0.03 * s.Crew.Count, 0.15, 0.85);

    static List<CardDraw> DrawCards(StoryContext ctx, TourStop stop, StopState st)
    {
        var rng = new Rng(stop.Seed ^ Rng.Hash("story:cards"));
        var s = ctx.State;
        int ch = ChapterOf(ctx.Plan, stop);
        var draws = new List<CardDraw>();
        var required = st.Required.ToList();
        void Add(StoryCard c)
        {
            if (c == null) return;
            string song = required.Count == 0 ? null : required[rng.Next(required.Count)];
            draws.Add(new CardDraw { CardId = c.Id, Kind = c.Kind, Chapter = ch, Song = song });
            if (!s.SeenCards.Contains(c.Id)) s.SeenCards.Add(c.Id);
        }
        if (IsChapterStart(ctx.Plan, stop)) Add(PickCard(ctx, rng, stop, ch, c => c.Kind == CardKinds.Intro, allowSeen: true));
        if (IsDecisionStop(ctx.Plan, stop)) Add(PickCard(ctx, rng, stop, ch, c => c.Kind == CardKinds.Decision));
        StoryCard extra = null;
        if (IsOverseasStart(ctx.Plan, stop) && s.Travel < TravelMode.Plane) extra = PickCard(ctx, rng, stop, ch, c => c.Kind == CardKinds.Stranded, allowSeen: true);
        if (extra == null && IsBattle(ctx.Plan, stop)) extra = PickCard(ctx, rng, stop, ch, c => c.Kind == CardKinds.Battle, allowSeen: true);
        bool hasDecision = draws.Any(d => d.Kind == CardKinds.Decision);
        double roll = rng.NextDouble();
        if (extra == null && !hasDecision && stop.Number > 0 && roll < EventChance(s, ch))
            extra = PickCard(ctx, rng, stop, ch, c => c.Kind == CardKinds.Event || (c.Kind == CardKinds.Rival && ch >= 2));
        Add(extra);
        return draws;
    }

    public static bool CardsResolved(StopState st) => st?.Cards == null || st.Cards.All(d => d.Resolved);
    public static CardDraw NextCard(StopState st) => st?.Cards?.FirstOrDefault(d => !d.Resolved);

    public static StoryVars Vars(StoryContext ctx, TourStop stop, string songId = null) => new()
    {
        Band = ctx.State.BandName, City = stop?.City, Country = stop?.CountryName, Rival = ctx.State.RivalName ?? "the rival band",
        Song = ctx.Name(songId), Money = ctx.State.Money, Fans = stop == null ? ctx.State.TotalFans : RegionFans(ctx.State, stop.Region),
    };

    public static string CardText(StoryContext ctx, TourStop stop, CardDraw d)
    {
        var c = Card(ctx, d.CardId);
        return c == null ? "" : StoryVars.Fill(c.Text, Vars(ctx, stop, d.Song));
    }

    public static string CardTitle(StoryContext ctx, TourStop stop, CardDraw d)
    {
        var c = Card(ctx, d.CardId);
        return c == null ? "" : StoryVars.Fill(c.Title ?? "", Vars(ctx, stop, d.Song));
    }

    /// <summary>The visible choices of a drawn card. Event-changing choices are hidden when the tour's gig-events option
    /// (or tonight's events) leave nothing to change; unaffordable or unmet choices are shown disabled.</summary>
    public static List<ChoiceView> Choices(StoryContext ctx, TourStop stop, CardDraw d)
    {
        var list = new List<ChoiceView>();
        var card = Card(ctx, d.CardId);
        var st = ctx.State.Stop(stop.Id);
        if (card == null || st == null) return list;
        for (int i = 0; i < card.Choices.Count; i++)
        {
            var c = card.Choices[i];
            var e = c.Effects ?? new StoryEffects();
            if (!ChoiceVisible(ctx, stop, st, c)) continue;
            var v = new ChoiceView
            {
                Index = i, Cost = ScaleMoney(c.Cost, d.Chapter), Money = ScaleMoney(e.Money, d.Chapter),
                Fans = ScaleFans(e.Fans, d.Chapter), RivalFans = ScaleFans(e.RivalFans, d.Chapter),
                ChangesEvents = c.ChangesEvents, ExtraSong = e.ExtraSong, Enabled = true,
            };
            var vars = Vars(ctx, stop, d.Song);
            vars.Money = v.Cost > 0 ? v.Cost : v.Money;
            vars.Fans = Math.Abs(v.Fans);
            v.Text = StoryVars.Fill(c.Text, vars);
            if (!Meets(ctx, c.When, d.Chapter, stop.Region, out var why)) { v.Enabled = false; v.Reason = why; }
            else if (v.Cost > ctx.State.Money) { v.Enabled = false; v.Reason = $"Can't afford {v.Cost:N0}"; }
            list.Add(v);
        }
        return list;
    }

    static bool ChoiceVisible(StoryContext ctx, TourStop stop, StopState st, StoryChoice c)
    {
        var e = c.Effects;
        if (e == null || !c.ChangesEvents) return true;
        if (ctx.Mode == GigEventMode.Off) return false;
        if (!string.IsNullOrEmpty(e.AddEvent) && (e.NextShow ? !ModeAllowsAny(ctx, e.AddEvent) : AddCandidates(ctx, stop, st, e.AddEvent).Count == 0)) return false;
        if (!string.IsNullOrEmpty(e.RemoveEvent) && (e.NextShow ? !ModeAllowsAny(ctx, e.RemoveEvent) : RemoveCandidates(ctx, st, e.RemoveEvent).Count == 0)) return false;
        return true;
    }

    /// <summary>Makes a choice on a drawn card. Returns an error, or null on success (the outcome is stored on the draw).</summary>
    public static string Resolve(StoryContext ctx, TourStop stop, int drawIndex, int choiceIndex)
    {
        var s = ctx.State;
        var st = s.Stop(stop.Id);
        if (st == null || drawIndex < 0 || drawIndex >= st.Cards.Count) return "No such card.";
        var d = st.Cards[drawIndex];
        if (d.Resolved) return "Already decided.";
        var view = Choices(ctx, stop, d).FirstOrDefault(v => v.Index == choiceIndex);
        if (view == null) return "That choice isn't available.";
        if (!view.Enabled) return view.Reason ?? "That choice isn't available.";
        var c = Card(ctx, d.CardId).Choices[choiceIndex];
        var e = c.Effects ?? new StoryEffects();
        if (!TrySpend(s, view.Cost)) return $"Can't afford {view.Cost:N0}.";
        Earn(s, view.Money);
        AddFans(s, stop.Region, view.Fans);
        s.RivalScore = Math.Max(0, s.RivalScore + view.RivalFans);
        if (e.SetFlags != null) foreach (var f in e.SetFlags) if (!s.Flags.Contains(f)) s.Flags.Add(f);
        if (e.ClearFlags != null) foreach (var f in e.ClearFlags) s.Flags.Remove(f);
        if (e.ExtraSong) s.PendingEffects.Add(new PendingEffect { Kind = "extra", Source = d.CardId });
        var notes = new List<string>();
        string salt = d.CardId + ":" + choiceIndex;
        if (!string.IsNullOrEmpty(e.RemoveEvent))
        {
            if (e.NextShow) s.PendingEffects.Add(new PendingEffect { Kind = "remove", What = e.RemoveEvent, Source = d.CardId });
            else { var m = TryRemoveEvent(ctx, stop, st, e.RemoveEvent, salt); if (m != null) notes.Add($"No {m.Name} tonight."); }
        }
        if (!string.IsNullOrEmpty(e.AddEvent))
        {
            if (e.NextShow) s.PendingEffects.Add(new PendingEffect { Kind = "add", What = e.AddEvent, Source = d.CardId });
            else { var m = TryAddEvent(ctx, stop, st, e.AddEvent, salt); if (m != null) notes.Add($"Tonight's show gets {m.Name}."); }
        }
        d.Choice = choiceIndex;
        var vars = Vars(ctx, stop, d.Song);
        vars.Money = view.Cost > 0 ? view.Cost : view.Money;
        vars.Fans = Math.Abs(view.Fans);
        d.Outcome = string.Join(" ", new[] { StoryVars.Fill(c.Result ?? "", vars) }.Concat(notes).Where(x => x.Length > 0));
        return null;
    }

    // ------------------------------------------------------------------ shop

    public static string Hire(TourState s, string crewKey)
    {
        var c = Crew.Get(crewKey);
        if (c == null) return "Unknown crew member.";
        if (s.HasCrew(c.Key)) return c.Name + " is already on the crew.";
        if (!TrySpend(s, c.Cost)) return $"{c.Name} costs {c.Cost:N0}; you have {s.Money:N0}.";
        s.Crew.Add(c.Key);
        return null;
    }

    public static string Upgrade(TourState s)
    {
        if (s.Travel >= TravelMode.Plane) return "You already fly everywhere.";
        var next = s.Travel + 1;
        if (!TrySpend(s, Travel.Cost(next))) return $"The {Travel.Name(next).ToLowerInvariant()} costs {Travel.Cost(next):N0}; you have {s.Money:N0}.";
        s.Travel = next;
        return null;
    }

    public static string Rehearse(StoryContext ctx, TourStop stop, string songId)
    {
        var st = ctx.State.Stop(stop.Id);
        if (st == null || st.Setlist.Count == 0) return "Book the show first.";
        if (st.Rehearsed != null) return "You already rehearsed for this show.";
        if (!st.Setlist.Contains(songId)) return "That song isn't on tonight's setlist.";
        if (st.Results.ContainsKey(songId)) return "Too late, you've already played it.";
        int cost = RehearsalCost(stop);
        if (!TrySpend(ctx.State, cost)) return $"Rehearsal costs {cost:N0}; you have {ctx.State.Money:N0}.";
        st.Rehearsed = songId;
        return null;
    }

    /// <summary>Encore candidates for a headline show: the band's best-played songs from earlier stops.</summary>
    public static List<string> EncoreOptions(StoryContext ctx, TourStop stop, Func<string, bool> available = null)
    {
        var st = ctx.State.Stop(stop.Id);
        if (st == null || st.Setlist.Count == 0 || st.Encore != null || !IsHeadline(ctx.Plan, stop)) return new List<string>();
        var best = new Dictionary<string, SongResult>();
        foreach (var other in ctx.State.Stops)
        {
            if (other.Key == stop.Id) continue;
            foreach (var r in other.Value.Results.Values)
                if (!best.TryGetValue(r.SongId, out var b) || r.Stars > b.Stars || (r.Stars == b.Stars && r.Score > b.Score)) best[r.SongId] = r;
        }
        return best.Values.Where(r => !st.Setlist.Contains(r.SongId) && (available == null || available(r.SongId)))
            .OrderByDescending(r => r.Stars).ThenByDescending(r => r.Score).ThenBy(r => r.SongId, StringComparer.Ordinal)
            .Take(3).Select(r => r.SongId).ToList();
    }

    public static string ChooseEncore(StoryContext ctx, TourStop stop, string songId, Func<string, bool> available = null)
    {
        if (!EncoreOptions(ctx, stop, available).Contains(songId)) return "That song can't be the encore.";
        var st = ctx.State.Stop(stop.Id);
        st.Encore = songId;
        st.Setlist.Add(songId);
        st.Bonus.Add(songId);
        return null;
    }

    // ------------------------------------------------------------------ results

    /// <summary>Applies a song result to the story: fans won or lost, a press blurb, and on the stop's first clear the
    /// gig fee, merch, the kept review, the rival's growth and the battle. Call after <see cref="TourProgress.Record"/>.</summary>
    public static ShowReport OnResult(StoryContext ctx, TourStop stop, SongResult r)
    {
        var s = ctx.State;
        var st = s.Stop(stop.Id);
        if (st == null || r?.SongId == null || !st.Setlist.Contains(r.SongId)) return null;
        EnsureStarted(ctx);
        st.Attempts++;
        var rep = new ShowReport { StopId = stop.Id, SongId = r.SongId };
        bool bonus = st.Bonus.Contains(r.SongId);
        string grade;
        if (r.Stars < ctx.MinStars && !bonus)
        {
            int loss = FailLoss(s, stop);
            AddFans(s, stop.Region, -loss);
            rep.FansDelta = -loss;
            rep.Failed = true;
            grade = "fail";
        }
        else
        {
            rep.FansDelta = AwardSong(ctx, stop, st, r);
            grade = SongGrade(r);
        }
        var rng = new Rng(stop.Seed ^ Rng.Hash("review:" + r.SongId + ":" + st.Attempts));
        bool rehearsedHit = st.Rehearsed == r.SongId && r.Stars >= 4;
        rep.Review = MakeReview(ctx, stop, rng, grade, r.SongId, r.Accuracy, rehearsedHit);
        st.LastReview = rep.Review;

        if (!st.Paid && st.IsCleared(ctx.MinStars)) PayShow(ctx, stop, st, rep, keepReview: true);
        else if (st.Paid && st.Battle == "lost") SettleBattle(ctx, stop, st, rep);
        return rep;
    }

    static string SongGrade(SongResult r)
    {
        int stars = Math.Min(r.Stars, 5);
        if (r.FullCombo && stars >= 4) return "fc";
        return stars <= 2 ? "poor" : stars == 3 ? "ok" : stars == 4 ? "good" : "great";
    }

    static int GradeStars(string grade) => grade switch { "fail" => 1, "poor" => 2, "ok" => 3, "good" => 4, _ => 5 };

    static Review MakeReview(StoryContext ctx, TourStop stop, Rng rng, string grade, string songId, double accuracy, bool rehearsedHit)
    {
        var lines = ctx.Content?.Reviews.Where(x => x.Grade == grade).ToList() ?? new List<ReviewTemplate>();
        var outlets = ctx.Content?.Outlets ?? new List<string>();
        var vars = Vars(ctx, stop, songId);
        vars.Accuracy = (Math.Clamp(accuracy, 0, 1) * 100).ToString("F0", CultureInfo.InvariantCulture) + "%";
        string text = lines.Count == 0 ? "The band played." : StoryVars.Fill(rng.Pick(lines).Text, vars);
        int stars = GradeStars(grade);
        if (rehearsedHit)
        {
            var extra = ctx.Content?.Reviews.Where(x => x.Grade == "rehearsed").ToList();
            if (extra?.Count > 0) text += " " + StoryVars.Fill(rng.Pick(extra).Text, vars);
            stars = Math.Min(5, stars + 1);
        }
        return new Review
        {
            StopId = stop.Id, City = stop.City, Grade = grade, Stars = stars, Text = text,
            Outlet = outlets.Count == 0 ? "The Local Paper" : rng.Pick(outlets),
        };
    }

    static void PayShow(StoryContext ctx, TourStop stop, StopState st, ShowReport rep, bool keepReview)
    {
        var s = ctx.State;
        var size = st.Size ?? BookedSize(s, stop);
        double fee = VenueFee[(int)size];
        if (s.HasCrew(Crew.Manager)) fee *= 1.15;
        if (st.Offer == Risky) fee *= 1.6; else if (st.Offer == Safe) fee *= 0.8;
        if (IsHeadline(ctx.Plan, stop)) fee *= 1.25;
        fee += EffectiveFans(s, stop.Region) * 0.05;
        rep.Fee = (int)Math.Round(fee);
        rep.Upkeep = (int)Math.Round(rep.Fee * Crew.UpkeepShare * s.Crew.Count);
        rep.Merch = (int)Math.Round(st.AwardedFans.Values.Sum() * 0.5 + s.TotalFans * 0.02);
        Earn(s, rep.MoneyEarned);
        st.Paid = true;
        rep.StopCleared = true;

        // The rival is touring too.
        var rng = new Rng(stop.Seed ^ Rng.Hash("story:rival"));
        s.RivalScore += (int)Math.Round(Basis(stop) * 6 * (0.8 + 0.4 * rng.NextDouble()));

        if (keepReview)
        {
            var req = st.Required.Select(id => st.Results.TryGetValue(id, out var r) ? r : null).Where(r => r != null).ToList();
            double avg = req.Count == 0 ? 0 : req.Average(r => Math.Min(r.Stars, 5));
            string grade = req.Count > 0 && req.All(r => r.FullCombo) && avg >= 4 ? "fc" : avg < 2.5 ? "poor" : avg < 3.5 ? "ok" : avg < 4.5 ? "good" : "great";
            var bestSong = req.OrderByDescending(r => r.Stars).ThenByDescending(r => r.Score).FirstOrDefault()?.SongId;
            bool rehearsedHit = st.Rehearsed != null && st.Results.TryGetValue(st.Rehearsed, out var rr) && rr.Stars >= 4;
            rep.ShowReview = MakeReview(ctx, stop, new Rng(stop.Seed ^ Rng.Hash("review:show")), grade, bestSong,
                                        req.Count == 0 ? 0 : req.Average(r => r.Accuracy), rehearsedHit);
            s.Reviews.RemoveAll(x => x.StopId == stop.Id);
            s.Reviews.Add(rep.ShowReview);
            if (IsBattle(ctx.Plan, stop)) SettleBattle(ctx, stop, st, rep);
        }
    }

    /// <summary>Decides a battle gig: beat the rival's target rating to swing fans your way. A lost battle can still be won
    /// by replaying the stop's songs; the win is applied once.</summary>
    static void SettleBattle(StoryContext ctx, TourStop stop, StopState st, ShowReport rep)
    {
        if (st.Battle == "won") return;
        var s = ctx.State;
        int b = Basis(stop);
        rep.BattleRating = ShowRating(st);
        rep.BattleTarget = BattleTarget(stop);
        if (rep.BattleRating >= rep.BattleTarget)
        {
            int swing = b * 3;
            s.RivalScore = Math.Max(0, s.RivalScore - swing);
            AddFans(s, stop.Region, swing);
            st.Battle = "won";
            rep.Battle = "won";
            rep.RivalSwing = swing;
        }
        else if (st.Battle == null)
        {
            s.RivalScore += b * 2;
            AddFans(s, stop.Region, -Math.Min(RegionFans(s, stop.Region), b));
            st.Battle = "lost";
            rep.Battle = "lost";
            rep.RivalSwing = -b * 2;
        }
    }

    // ------------------------------------------------------------------ manager tips

    public static string Tip(StoryContext ctx, TourStop stop)
    {
        var tips = ctx.Content?.Tips.Where(t => Meets(ctx, t.When, ChapterOf(ctx.Plan, stop), stop.Region, out _)).ToList();
        if (tips == null || tips.Count == 0) return null;
        return StoryVars.Fill(new Rng(stop.Seed ^ Rng.Hash("tip")).Pick(tips).Text, Vars(ctx, stop));
    }
}
