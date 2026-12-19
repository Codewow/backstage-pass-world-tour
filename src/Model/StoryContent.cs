using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BackstagePass.WorldTour.Model;

/// <summary>Conditions on a card or a choice. Every field is optional; empty = no restriction.</summary>
public sealed class StoryCondition
{
    /// <summary>Chapter range [min, max] (1..6), inclusive.</summary>
    public int[] Chapters { get; set; }
    public string[] Crew { get; set; }
    public string[] NotCrew { get; set; }
    public TravelMode? MinTravel { get; set; }
    public TravelMode? MaxTravel { get; set; }
    public string[] Flags { get; set; }
    public string[] NotFlags { get; set; }
    /// <summary>Region fans needed (scaled by chapter like every other number).</summary>
    public int MinFans { get; set; }
}

/// <summary>What a choice does. Numbers are scaled by chapter (see <see cref="StoryEngine.Scale"/>).</summary>
public sealed class StoryEffects
{
    /// <summary>Money gained (>= 0). Spending is <see cref="StoryChoice.Cost"/>.</summary>
    public int Money { get; set; }
    /// <summary>Regional fans gained or lost (never below zero).</summary>
    public int Fans { get; set; }
    /// <summary>The rival band's fans gained or lost.</summary>
    public int RivalFans { get; set; }
    /// <summary>Adds a gig event: "any", "chart", "mishap" or a modifier key. Only when the tour's gig-events option allows it.</summary>
    public string AddEvent { get; set; }
    /// <summary>Removes a gig event: "any", "chart", "mishap" or a modifier key.</summary>
    public string RemoveEvent { get; set; }
    /// <summary>Event changes target the next show instead of this one.</summary>
    public bool NextShow { get; set; }
    /// <summary>A bonus song (busking, a guest spot...) at the next show.</summary>
    public bool ExtraSong { get; set; }
    public string[] SetFlags { get; set; }
    public string[] ClearFlags { get; set; }
}

public sealed class StoryChoice
{
    public string Text { get; set; }
    /// <summary>Shown after the choice is made.</summary>
    public string Result { get; set; }
    /// <summary>Money spent (scaled by chapter). The choice is disabled when you can't afford it.</summary>
    public int Cost { get; set; }
    public StoryCondition When { get; set; }
    public StoryEffects Effects { get; set; }
    [JsonIgnore] public bool ChangesEvents => !string.IsNullOrEmpty(Effects?.AddEvent) || !string.IsNullOrEmpty(Effects?.RemoveEvent);
}

public static class CardKinds
{
    /// <summary>Chapter intro (first stop of a chapter).</summary>
    public const string Intro = "intro";
    /// <summary>The chapter's big mid-chapter fork.</summary>
    public const string Decision = "decision";
    /// <summary>A normal pre-show event card (0-1 per stop).</summary>
    public const string Event = "event";
    /// <summary>A rival encounter that can turn up as the stop's event.</summary>
    public const string Rival = "rival";
    /// <summary>The rival encounter before a battle gig.</summary>
    public const string Battle = "battle";
    /// <summary>Arriving on another continent without a plane.</summary>
    public const string Stranded = "stranded";
    public static readonly string[] All = { Intro, Decision, Event, Rival, Battle, Stranded };
}

public sealed class StoryCard
{
    public string Id { get; set; }
    public string Kind { get; set; } = CardKinds.Event;
    public string Title { get; set; }
    public string Text { get; set; }
    public double Weight { get; set; } = 1;
    /// <summary>"travel": less likely with a better vehicle. "lights": a light-show card.</summary>
    public string[] Tags { get; set; }
    public StoryCondition When { get; set; }
    public List<StoryChoice> Choices { get; set; } = new();
    public bool HasTag(string t) => Tags != null && Tags.Contains(t);
}

public sealed class ReviewTemplate
{
    /// <summary>fail, poor, ok, good, great, fc or rehearsed (an extra line for a rehearsed song that landed).</summary>
    public string Grade { get; set; }
    public string Text { get; set; }
}

public sealed class StoryTip
{
    public string Text { get; set; }
    public StoryCondition When { get; set; }
}

public sealed class RivalNames
{
    public List<string> First { get; set; } = new();
    public List<string> Second { get; set; } = new();
}

/// <summary>
/// The story's text content: chapter and event cards, review lines, outlets, rival names and manager tips.
/// Embedded as story.json; extra files (same format, all fields optional) can add or replace content: a card with
/// the id of an existing card replaces it, everything else is appended.
/// </summary>
public sealed class StoryContent
{
    public int Version { get; set; } = 1;
    public List<StoryCard> Cards { get; set; } = new();
    public List<ReviewTemplate> Reviews { get; set; } = new();
    public List<string> Outlets { get; set; } = new();
    public RivalNames RivalNames { get; set; } = new();
    public List<StoryTip> Tips { get; set; } = new();
    public Dictionary<string, string> ChapterNames { get; set; } = new();

    public static readonly string[] Grades = { "fail", "poor", "ok", "good", "great", "fc", "rehearsed" };

    static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static StoryContent Parse(string json)
    {
        var c = JsonSerializer.Deserialize<StoryContent>(json, Json) ?? new StoryContent();
        c.Normalize();
        return c;
    }

    void Normalize()
    {
        Cards ??= new(); Reviews ??= new(); Outlets ??= new(); Tips ??= new(); ChapterNames ??= new();
        RivalNames ??= new(); RivalNames.First ??= new(); RivalNames.Second ??= new();
        Cards.RemoveAll(c => c == null);
        foreach (var c in Cards)
        {
            c.Kind = string.IsNullOrEmpty(c.Kind) ? CardKinds.Event : c.Kind.ToLowerInvariant();
            c.Choices ??= new();
            c.Choices.RemoveAll(x => x == null);
            foreach (var ch in c.Choices) ch.Effects ??= new StoryEffects();
        }
        Reviews.RemoveAll(r => r == null || string.IsNullOrEmpty(r.Text));
        Tips.RemoveAll(t => t == null || string.IsNullOrEmpty(t.Text));
        Outlets.RemoveAll(string.IsNullOrWhiteSpace);
    }

    /// <summary>Adds another content file on top of this one (cards replace by id, the rest is appended).</summary>
    public void Merge(StoryContent extra)
    {
        if (extra == null) return;
        foreach (var c in extra.Cards)
        {
            int i = Cards.FindIndex(x => x.Id == c.Id);
            if (i >= 0) Cards[i] = c; else Cards.Add(c);
        }
        Reviews.AddRange(extra.Reviews);
        Outlets.AddRange(extra.Outlets.Where(o => !Outlets.Contains(o)));
        RivalNames.First.AddRange(extra.RivalNames.First);
        RivalNames.Second.AddRange(extra.RivalNames.Second);
        Tips.AddRange(extra.Tips);
        foreach (var kv in extra.ChapterNames) ChapterNames[kv.Key] = kv.Value;
    }

    /// <summary>Problems with the content. Cards with problems are dropped by <see cref="DropInvalid"/>.</summary>
    public List<string> Validate()
    {
        var problems = new List<string>();
        var ids = new HashSet<string>();
        foreach (var c in Cards)
            foreach (var p in CardProblems(c))
                problems.Add($"card '{c.Id}': {p}");
        foreach (var c in Cards)
            if (!string.IsNullOrEmpty(c.Id) && !ids.Add(c.Id)) problems.Add($"card '{c.Id}': duplicate id");
        foreach (var r in Reviews)
            if (!Grades.Contains(r.Grade)) problems.Add($"review '{Short(r.Text)}': unknown grade '{r.Grade}'");
        foreach (var g in Grades)
            if (!Reviews.Any(r => r.Grade == g)) problems.Add($"no review lines for grade '{g}'");
        if (Outlets.Count == 0) problems.Add("no outlets");
        if (RivalNames.First.Count == 0 || RivalNames.Second.Count == 0) problems.Add("no rival names");
        return problems;
    }

    public static IEnumerable<string> CardProblems(StoryCard c)
    {
        if (string.IsNullOrWhiteSpace(c.Id)) yield return "missing id";
        if (!CardKinds.All.Contains(c.Kind)) yield return $"unknown kind '{c.Kind}'";
        if (string.IsNullOrWhiteSpace(c.Text)) yield return "missing text";
        if (c.Choices.Count == 0) yield return "no choices";
        if (c.Choices.Count > 3) yield return "more than 3 choices";
        if (c.Kind != CardKinds.Intro && c.Choices.Count < 2) yield return "needs 2-3 choices";
        // Every card needs a way out that is always available: free, unconditional, no event changes.
        if (!c.Choices.Any(IsFallback)) yield return "no free, unconditional choice without event changes";
        foreach (var ch in c.Choices)
        {
            if (string.IsNullOrWhiteSpace(ch.Text)) yield return "choice without text";
            if (ch.Cost < 0) yield return "negative cost";
            if (ch.Effects.Money < 0) yield return "negative money effect (use cost)";
            foreach (var e in new[] { ch.Effects.AddEvent, ch.Effects.RemoveEvent })
                if (!string.IsNullOrEmpty(e) && e is not ("any" or "chart" or "mishap") && ModifierCatalog.Get(e) == null)
                    yield return $"unknown gig event '{e}'";
        }
        if (c.When?.Chapters is { } ch2 && (ch2.Length != 2 || ch2[0] < 1 || ch2[1] > 6 || ch2[0] > ch2[1])) yield return "chapters must be [min, max] within 1..6";
    }

    public static bool IsFallback(StoryChoice ch) => ch.Cost == 0 && ch.When == null && !ch.ChangesEvents;

    public int DropInvalid(Action<string> log = null)
    {
        int n = 0;
        foreach (var c in Cards.ToList())
        {
            var p = CardProblems(c).ToList();
            if (p.Count == 0) continue;
            log?.Invoke($"story card '{c.Id}' skipped: {string.Join("; ", p)}");
            Cards.Remove(c); n++;
        }
        var seen = new HashSet<string>();
        n += Cards.RemoveAll(c => !seen.Add(c.Id));
        Reviews.RemoveAll(r => !Grades.Contains(r.Grade));
        return n;
    }

    static string Short(string s) => s == null ? "" : s.Length > 30 ? s.Substring(0, 30) + "..." : s;

    public static StoryContent LoadEmbedded()
    {
        var asm = typeof(StoryContent).Assembly;
        foreach (var n in asm.GetManifestResourceNames())
            if (n.EndsWith("story.json", StringComparison.OrdinalIgnoreCase))
            {
                using var s = asm.GetManifestResourceStream(n);
                using var r = new StreamReader(s, Encoding.UTF8);
                return Parse(r.ReadToEnd());
            }
        throw new InvalidOperationException("embedded story.json missing");
    }

    /// <summary>The embedded content plus every *.json override in <paramref name="dir"/> (alphabetical). Bad files are reported and skipped.</summary>
    public static StoryContent Load(string dir, Action<string> log)
    {
        var content = LoadEmbedded();
        if (dir != null && Directory.Exists(dir))
            foreach (var f in Directory.GetFiles(dir, "*.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                try { content.Merge(Parse(File.ReadAllText(f))); log?.Invoke("story content added from " + Path.GetFileName(f)); }
                catch (Exception e) { log?.Invoke($"story file {Path.GetFileName(f)} skipped: {e.Message}"); }
            }
        content.DropInvalid(log);
        return content;
    }

    public string ChapterName(int chapter) =>
        ChapterNames.TryGetValue(chapter.ToString(), out var n) ? n : "Chapter " + chapter;
}

/// <summary>Values for the text placeholders {band} {city} {country} {rival} {song} {money} {fans} {accuracy}.</summary>
public sealed class StoryVars
{
    public string Band, City, Country, Rival, Song, Accuracy;
    public int Money, Fans;

    public static string Fill(string template, StoryVars v)
    {
        if (string.IsNullOrEmpty(template) || v == null) return template ?? "";
        var sb = new StringBuilder(template.Length + 32);
        for (int i = 0; i < template.Length; i++)
        {
            char ch = template[i];
            int end = ch == '{' ? template.IndexOf('}', i + 1) : -1;
            if (end < 0) { sb.Append(ch); continue; }
            string key = template.Substring(i + 1, end - i - 1);
            string val = key switch
            {
                "band" => v.Band, "city" => v.City, "country" => v.Country, "rival" => v.Rival,
                "song" => v.Song ?? "the big single", "money" => v.Money.ToString("N0", CultureInfo.InvariantCulture), "fans" => v.Fans.ToString("N0", CultureInfo.InvariantCulture),
                "accuracy" => v.Accuracy,
                _ => null,
            };
            if (val == null) { sb.Append(ch); continue; }
            sb.Append(val);
            i = end;
        }
        return sb.ToString();
    }
}
