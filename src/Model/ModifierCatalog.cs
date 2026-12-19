using System.Collections.Generic;

namespace BackstagePass.WorldTour.Model;

/// <summary>
/// The gig events World Tour can attach to a stop. Native ones are the game's own note modifiers (the ones its
/// tour bosses switch on); flag values are the game's NoteModifier bits. See docs/research.md.
/// </summary>
public static class ModifierCatalog
{
    static readonly BandInstrument[] Frets = { BandInstrument.Guitar, BandInstrument.Bass };
    static readonly BandInstrument[] FretsAndPad = { BandInstrument.Guitar, BandInstrument.Bass, BandInstrument.Gamepad };

    public const string Malfunction = "malfunction", Fog = "fog", Blink = "blink";

    public static readonly IReadOnlyList<GigModifier> All = new List<GigModifier>
    {
        // ---- native (the game's own implementation, via its modifier flags; five-fret / gamepad parts only)
        new() { Key = "allstrums", Name = "Strum Only", Kind = ModifierKind.Native, Flags = 0x100, MinTier = 0.3, Instruments = Frets,
                Description = "Every note must be strummed (no hammer-ons or taps).", ConflictsWith = new[] { "alltaps" } },
        new() { Key = "alltaps", Name = "Tap Only", Kind = ModifierKind.Native, Flags = 0x400, MinTier = 0.45, Instruments = Frets,
                Description = "Every note is a tap note.", ConflictsWith = new[] { "allstrums" } },
        new() { Key = "doublenotes", Name = "Double Notes", Kind = ModifierKind.Native, Flags = 0x2000, MinTier = 0.6, Instruments = Frets,
                Description = "Single notes become chords." },
        new() { Key = "gyflip", Name = "Green/Yellow Swap", Kind = ModifierKind.Native, Flags = 0x2, MinTier = 0.35, Instruments = Frets,
                Description = "Green and yellow frets trade places." },
        new() { Key = "rbflip", Name = "Red/Blue Swap", Kind = ModifierKind.Native, Flags = 0x4, MinTier = 0.35, Instruments = Frets,
                Description = "Red and blue frets trade places." },
        new() { Key = "mirror", Name = "Reflection", Kind = ModifierKind.Native, Flags = 0x10, MinTier = 0.3, Instruments = FretsAndPad,
                Description = "The chart is mirrored left to right." },
        new() { Key = "shiftdown", Name = "Shift Down", Kind = ModifierKind.Native, Flags = 0x20, MinTier = 0.4, Instruments = Frets,
                Description = "Notes move one lane to the left.", ConflictsWith = new[] { "shiftup" } },
        new() { Key = "shiftup", Name = "Shift Up", Kind = ModifierKind.Native, Flags = 0x40, MinTier = 0.4, Instruments = Frets,
                Description = "Notes move one lane to the right.", ConflictsWith = new[] { "shiftdown" } },
        new() { Key = "shuffle", Name = "Wicked Mode", Kind = ModifierKind.Native, Flags = 0x80, MinTier = 0.75, Instruments = Frets,
                Description = "Note colours are shuffled." },

        // ---- reimplemented (the game has no client implementation outside its tour flow, or none at all)
        new() { Key = Malfunction, Name = "Equipment Malfunction", Kind = ModifierKind.Reimplemented, MinTier = 0.3,
                Description = "The highway cuts out for a few seconds at random moments.", ConflictsWith = new[] { Blink } },
        new() { Key = Fog, Name = "Fog on the Highway", Kind = ModifierKind.Reimplemented, MinTier = 0.4,
                Description = "Stage fog: notes only appear close to the strikeline.", ConflictsWith = new[] { Blink } },
        new() { Key = Blink, Name = "Hard to See", Kind = ModifierKind.Reimplemented, MinTier = 0.55,
                Description = "Notes flicker out of sight now and then (the highway stays).", ConflictsWith = new[] { Malfunction, Fog } },
    };

    public static GigModifier Get(string key)
    {
        foreach (var m in All) if (m.Key == key) return m;
        return null;
    }
}
