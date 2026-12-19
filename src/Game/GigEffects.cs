using System;
using System.Collections.Generic;
using BackstagePass.WorldTour.Model;
using HarmonyLib;
using UnityEngine;
using NoteModifier = RebirthCommon.Engine.NoteModifier;
using Instrument = RebirthCommon.Info.Instrument;

namespace BackstagePass.WorldTour.Game;

/// <summary>
/// Gig events during World Tour songs.
/// Native: the game's own note modifiers, OR-ed into the per-player InstrumentSelection the gameplay manager hands
///   to the engine (GameplayManager.GetInstrumentSelection postfix) - the saved profile is never touched.
/// Reimplemented: highway cut-outs / fog / flicker, driven through the highway camera (HighwayCamera.Camera.enabled
///   and HighwayCamera.FadeDistance), because the game has no client implementation of these outside its own tour.
/// </summary>
internal static class GigEffects
{
    // Flags the game's modifier panel allows per part (NoteModifierSets), so a flag never reaches a part that ignores it.
    const long FiveFretMask = 0x100 | 0x200 | 0x400 | 0x800 | 0x1000 | 0x2 | 0x4 | 0x20 | 0x40 | 0x2000 | 0x10 | 0x80;
    const long PadMask = 0x10;

    public static bool NativeReady { get; private set; }

    public static void Apply(Harmony h)
    {
        var gm = AccessTools.TypeByName("RebirthClient.Gameplay.GameplayManager");
        var sel = gm == null ? null : AccessTools.Method(gm, "GetInstrumentSelection");
        var mods = gm == null ? null : AccessTools.Method(gm, "GetModifiers");
        try
        {
            if (sel != null)
            {
                h.Patch(sel, postfix: new HarmonyMethod(typeof(GigEffects), nameof(SelectionPostfix)));
                NativeReady = true;
            }
            else Plugin.L.LogWarning("GameplayManager.GetInstrumentSelection not found; native modifiers unavailable");
            if (mods != null) h.Patch(mods, postfix: new HarmonyMethod(typeof(GigEffects), nameof(ModifiersPostfix)));
        }
        catch (Exception e) { NativeReady = false; Plugin.L.LogWarning("Native modifier hook failed: " + e.Message); }
    }

    static long Extra(Instrument instrument)
    {
        var gig = Gig.Current;
        if (gig == null || !Plugin.EnableModifiers.Value || !Plugin.EnableNativeModifiers.Value) return 0;
        long mask = instrument is Instrument.FiveFretGuitar or Instrument.FiveFretRhythm ? FiveFretMask
                  : instrument is Instrument.FourLanePad or Instrument.FiveLanePad ? PadMask : 0;
        return gig.NativeFlags & mask;
    }

    static void SelectionPostfix(ref RebirthCommon.Info.InstrumentSelection __result)
    {
        try
        {
            long extra = Extra(__result.Instrument);
            if (extra != 0) __result.Modifiers = (NoteModifier)((long)__result.Modifiers | extra);
        }
        catch (Exception e) { LogOnce("selection postfix: " + e.Message); }
    }

    static void ModifiersPostfix(RebirthClient.Common.Players.Player player, ref NoteModifier __result)
    {
        try
        {
            if (!Gig.Active || player?.Profile == null) return;
            long extra = Extra(player.Profile.Instrument);
            if (extra != 0) __result = (NoteModifier)((long)__result | extra);
        }
        catch (Exception e) { LogOnce("modifiers postfix: " + e.Message); }
    }

    static readonly HashSet<string> Logged = new();
    static void LogOnce(string s) { if (Logged.Add(s)) Plugin.L.LogWarning(s); }

    // ------------------------------------------------------------------ reimplemented events (main thread)

    static float _nextCut = -1, _cutUntil = -1, _flickerUntil = -1, _nextFlicker = -1;
    static readonly Dictionary<IntPtr, float> FogOriginal = new();
    static Gig _for;
    static float _scan;
    static List<RebirthClient.Common.Visuals.Highway.HighwayCamera> _cams = new();
    static System.Random _rng = new();

    public static string Banner { get; private set; }
    public static float BannerUntil { get; private set; }

    /// <summary>Called every frame by the host.</summary>
    public static void Update()
    {
        var gig = Gig.Current;
        if (gig != _for) { Restore(); _for = gig; _nextCut = _nextFlicker = -1; }
        if (gig == null || !Plugin.EnableModifiers.Value) return;
        bool malfunction = gig.Has(ModifierCatalog.Malfunction), fog = gig.Has(ModifierCatalog.Fog), blink = gig.Has(ModifierCatalog.Blink);
        if (!malfunction && !fog && !blink) return;

        float now = Time.unscaledTime;
        if (now >= _scan) { _scan = now + 1f; FindCameras(); }
        if (_cams.Count == 0) return;
        bool paused = Time.timeScale < 0.01f;

        if (fog)
            foreach (var c in _cams)
            {
                if (c == null || FogOriginal.ContainsKey(c.Pointer)) continue;
                float orig = c.FadeDistance;
                FogOriginal[c.Pointer] = orig;
                c.FadeDistance = orig * Math.Clamp(Plugin.FogFadeScale.Value, 0.05f, 1f);
                Plugin.L.LogInfo($"Fog on the Highway: fade distance {orig:F2} -> {c.FadeDistance:F2}");
                ShowBanner("Fog on the highway!");
            }

        bool hide = false;
        if (malfunction && !paused)
        {
            float every = Math.Max(8, Plugin.MalfunctionEverySeconds.Value), len = Math.Clamp(Plugin.MalfunctionLengthSeconds.Value, 0.5f, 8f);
            if (_nextCut < 0) _nextCut = now + 15 + (float)_rng.NextDouble() * every;    // never in the first 15 s
            if (now >= _nextCut && _cutUntil < now)
            {
                _cutUntil = now + len;
                _nextCut = now + len + every * (0.6f + (float)_rng.NextDouble() * 0.8f);
                ShowBanner("Equipment malfunction!");
            }
            hide |= now < _cutUntil;
        }
        if (blink && !paused)
        {
            if (_nextFlicker < 0) _nextFlicker = now + 12 + (float)_rng.NextDouble() * 15;
            if (now >= _nextFlicker && _flickerUntil < now)
            {
                _flickerUntil = now + 1.2f;
                _nextFlicker = now + 1.2f + 14 + (float)_rng.NextDouble() * 16;
                ShowBanner("Hard to see!");
            }
            if (now < _flickerUntil) hide |= ((int)((_flickerUntil - now) * 8)) % 2 == 0;   // ~4 Hz flicker
        }
        SetHidden(hide);
    }

    static bool _hidden;
    static void SetHidden(bool hide)
    {
        if (hide == _hidden) return;
        _hidden = hide;
        foreach (var c in _cams)
            try { var cam = c == null ? null : c.Camera; if (cam != null) cam.enabled = !hide; } catch { }
    }

    static void FindCameras()
    {
        try
        {
            _cams.Clear();
            foreach (var c in UnityEngine.Object.FindObjectsOfType<RebirthClient.Common.Visuals.Highway.HighwayCamera>())
                if (c != null) _cams.Add(c);
        }
        catch (Exception e) { LogOnce("finding highway cameras: " + e.Message); }
    }

    static void ShowBanner(string s)
    {
        if (!Plugin.ShowEventBanner.Value) return;
        Banner = s; BannerUntil = Time.unscaledTime + 2.5f;
    }

    /// <summary>Puts every touched highway camera back as it was.</summary>
    public static void Restore()
    {
        try
        {
            if (_hidden) { _hidden = true; SetHidden(false); }
            foreach (var c in _cams)
                if (c != null && FogOriginal.TryGetValue(c.Pointer, out var f)) c.FadeDistance = f;
        }
        catch { }
        FogOriginal.Clear();
        _cams.Clear();
        _cutUntil = _flickerUntil = -1;
        Banner = null;
    }
}
