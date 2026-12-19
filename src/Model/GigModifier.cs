using System;
using System.Collections.Generic;
using System.Linq;

namespace BackstagePass.WorldTour.Model;

public enum ModifierKind
{
    /// <summary>The game's own implementation, switched on through its per-player modifier flags.</summary>
    Native,
    /// <summary>Implemented by this mod (the game only has it inside its own tour flow, or not at all).</summary>
    Reimplemented,
}

/// <summary>A gig event/modifier the tour can attach to a stop.</summary>
public sealed class GigModifier
{
    public string Key, Name, Description;
    public ModifierKind Kind;
    /// <summary>For native modifiers: the game's modifier flag bits (its NoteModifier enum, a long).</summary>
    public long Flags;
    /// <summary>Lowest stop tier (0..1) this can appear at.</summary>
    public double MinTier;
    /// <summary>Instruments it makes sense for; empty = any.</summary>
    public BandInstrument[] Instruments = Array.Empty<BandInstrument>();
    /// <summary>Keys this cannot be combined with.</summary>
    public string[] ConflictsWith = Array.Empty<string>();

    public bool AppliesTo(IReadOnlyCollection<BandInstrument> band) => Instruments.Length == 0 || band.Any(Instruments.Contains);
}

public static class ModifierPicker
{
    /// <summary>Picks up to stop.ModifierCount compatible modifiers unlocked by the stop's tier. Deterministic per stop.</summary>
    public static List<GigModifier> Pick(IReadOnlyList<GigModifier> catalog, TourStop stop, IReadOnlyCollection<BandInstrument> band)
    {
        var result = new List<GigModifier>();
        if (catalog == null || stop.ModifierCount <= 0) return result;
        var rng = new Rng(stop.Seed ^ Rng.Hash("modifiers"));
        var pool = catalog.Where(m => m.MinTier <= stop.Tier && m.AppliesTo(band)).OrderBy(m => m.Key, StringComparer.Ordinal).ToList();
        while (result.Count < stop.ModifierCount && pool.Count > 0)
        {
            var m = pool[rng.Next(pool.Count)];
            pool.Remove(m);
            if (result.Any(r => r.ConflictsWith.Contains(m.Key) || m.ConflictsWith.Contains(r.Key))) continue;
            if (m.Kind == ModifierKind.Native && result.Any(r => (r.Flags & m.Flags) != 0)) continue;
            result.Add(m);
        }
        return result;
    }
}
