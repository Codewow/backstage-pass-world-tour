using System;
using System.Collections.Generic;
using BackstagePass.WorldTour.Model;

namespace BackstagePass.WorldTour.Game;

/// <summary>The World Tour song currently being played (launch -> gameplay -> results -> back in the menus).</summary>
internal sealed class Gig
{
    public string StopId, SongId, SongName;
    public List<GigModifier> Modifiers = new();
    public Dictionary<BandInstrument, string> Characters = new();   // cosmetic ids per instrument
    public DateTime LaunchedUtc;
    public bool LeftMenu;            // the game has left the menu scene since launch
    public SongResult Result;        // set when the song finished (read from the game's result stats)

    /// <summary>The active gig, or null. Every guard and effect keys off this.</summary>
    public static volatile Gig Current;

    public static bool Active => Current != null;

    public long NativeFlags
    {
        get
        {
            long f = 0;
            foreach (var m in Modifiers) if (m.Kind == ModifierKind.Native) f |= m.Flags;
            return f;
        }
    }

    public bool Has(string key) => Modifiers.Exists(m => m.Key == key);

    /// <summary>Raised on the main thread when a result was captured.</summary>
    public static event Action<Gig> Finished;
    internal static void RaiseFinished(Gig g) { try { Finished?.Invoke(g); } catch (Exception e) { Plugin.L.LogWarning("Finished handler: " + e.Message); } }
}
