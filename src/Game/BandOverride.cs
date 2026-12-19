using System;
using System.Collections.Generic;
using BackstagePass.WorldTour.Model;
using HarmonyLib;
using RebirthClient.Common.Cosmetics;
using RebirthClient.Common.Players;
using Instrument = RebirthCommon.Info.Instrument;

namespace BackstagePass.WorldTour.Game;

/// <summary>
/// Shows the tour band's characters for the local players during a World Tour song.
/// A postfix on Persona.get_Character (no arguments, returns a class) substitutes the chosen character while the
/// venue spawns performers. Nothing is written: the profile's saved CharacterId reads the field, not the getter.
/// Only characters the game itself reports as available (Cosmetic.IsAvailable) are ever returned.
/// The override is armed at launch and disarmed when gameplay starts (VenueController.GameplayStart) or after 90 s.
/// </summary>
internal static class BandOverride
{
    static readonly Dictionary<IntPtr, CharacterCosmetic> Map = new();
    static float _armedUntil;
    static bool _armed;

    public static void Apply(Harmony h)
    {
        try
        {
            var getter = AccessTools.PropertyGetter(typeof(Persona), "Character");
            h.Patch(getter, postfix: new HarmonyMethod(typeof(BandOverride), nameof(CharacterPostfix)));
            var vc = AccessTools.TypeByName("RebirthClient.Venues.Common.VenueController");
            var start = vc == null ? null : AccessTools.Method(vc, "GameplayStart");
            if (start != null) h.Patch(start, postfix: new HarmonyMethod(typeof(BandOverride), nameof(Disarm)));
        }
        catch (Exception e) { Plugin.L.LogWarning("Band character hook failed (the game's own characters will be used): " + e.Message); }
    }

    public static BandInstrument? ToBand(Instrument i) => i switch
    {
        Instrument.FiveFretGuitar => BandInstrument.Guitar,
        Instrument.FiveFretRhythm => BandInstrument.Bass,
        Instrument.FourLaneDrums or Instrument.ProDrums => BandInstrument.Drums,
        Instrument.Vocals or Instrument.Harmony => BandInstrument.Vocals,
        Instrument.FourLanePad or Instrument.FiveLanePad => BandInstrument.Gamepad,
        _ => null,
    };

    /// <summary>Maps each local player's persona to the band member for the instrument they play.</summary>
    public static void Arm(IReadOnlyDictionary<BandInstrument, string> choice)
    {
        Map.Clear();
        _armed = false;
        if (!Plugin.ApplyBandCharacters.Value || choice == null || choice.Count == 0) return;
        try
        {
            var players = RebirthClient.Common.GlobalVariables.Players;
            var cfg = RebirthClient.Common.GlobalVariables.Cosmetics?.Config;
            if (players == null || cfg == null) return;
            for (int i = 0; i < 8; i++)
            {
                Player p;
                try { p = players.GetPlayer(i); } catch { continue; }
                var prof = p?.Profile;
                var persona = prof?.Persona;
                if (persona == null) continue;
                var band = ToBand(prof.Instrument);
                if (band == null || !choice.TryGetValue(band.Value, out var id) || string.IsNullOrEmpty(id)) continue;
                var c = Cosmetics.FindCharacter(cfg, id);
                if (c == null || !c.IsAvailable()) continue;   // the game's own ownership check
                Map[persona.Pointer] = c;
                Plugin.L.LogInfo($"Band: player {i + 1} ({band}) appears as {Cosmetics.NameOf(c)}");
            }
        }
        catch (Exception e) { Plugin.L.LogWarning("Arming band characters failed: " + e.Message); Map.Clear(); }
        _armed = Map.Count > 0;
        _armedUntil = UnityEngine.Time.unscaledTime + 90f;
    }

    public static void Disarm()
    {
        if (_armed) Plugin.L.LogInfo("Band characters: override released");
        _armed = false;
        Map.Clear();
    }

    static void CharacterPostfix(Persona __instance, ref CharacterCosmetic __result)
    {
        if (!_armed || __instance == null) return;
        try
        {
            if (UnityEngine.Time.unscaledTime > _armedUntil || !Gig.Active) { Disarm(); return; }
            if (Map.TryGetValue(__instance.Pointer, out var c) && c != null && c.IsAvailable()) __result = c;
        }
        catch { }
    }
}
