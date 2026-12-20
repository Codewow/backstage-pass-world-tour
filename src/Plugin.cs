using System;
using System.IO;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Il2CppInterop.Runtime.Injection;
using UnityEngine;

namespace BackstagePass.WorldTour;

[BepInPlugin(Guid, "Backstage Pass World Tour", Version)]
[BepInDependency(LoaderGuid)]
public class Plugin : BasePlugin
{
    public const string Guid = "local.backstagepass.worldtour";
    public const string Version = "0.3.1";
    public const string LoaderGuid = "local.backstagepass";
    internal static ManualLogSource L;

    internal static ConfigEntry<string> Hotkey;
    internal static ConfigEntry<float> UiScale;
    internal static ConfigEntry<bool> BlockGameInput;
    internal static ConfigEntry<int> MinStarsPerSong;
    internal static ConfigEntry<int> LegsPerTour;
    internal static ConfigEntry<int> StopsPerLeg;
    internal static ConfigEntry<bool> EnableModifiers;
    internal static ConfigEntry<bool> EnableNativeModifiers;
    internal static ConfigEntry<bool> ApplyBandCharacters;
    internal static ConfigEntry<bool> BlockAnalyticsHook;
    internal static ConfigEntry<float> MalfunctionEverySeconds;
    internal static ConfigEntry<float> MalfunctionLengthSeconds;
    internal static ConfigEntry<float> FogFadeScale;
    internal static ConfigEntry<bool> ShowEventBanner;
    internal static ConfigEntry<bool> ReopenAfterGig;
    internal static ConfigEntry<bool> PlayMenuEntry;
    internal static ConfigEntry<string> UiStyle;
    internal static ConfigEntry<bool> NativeCarousels;
    internal static ConfigEntry<int> ListRows;

    /// <summary>Folder for the mode's own progress (never the game's save folder).</summary>
    internal static string DataDir => Path.Combine(Paths.ConfigPath, "BackstagePass.WorldTour");
    internal static string SavePath => Path.Combine(DataDir, "worldtour.json");

    public override void Load()
    {
        L = Log;
        var enabled = Config.Bind("General", "Enabled", true, "Set to false to disable World Tour.").Value;
        Hotkey = Config.Bind("General", "Hotkey", "F6", "Key (UnityEngine.KeyCode name) that opens World Tour in the menus (also listed in the mod manager's Backstage menu when installed).");
        UiScale = Config.Bind("General", "UiScale", 1.0f, "Extra UI scale on top of automatic scaling to the screen height (1080p = 1.0).");
        BlockGameInput = Config.Bind("General", "BlockGameInput", true, "Stop the game's menus from reacting to keyboard/controller input while World Tour is open.");
        ReopenAfterGig = Config.Bind("General", "ReopenAfterGig", true, "Open World Tour again when a tour song ends and you are back in the menus.");
        PlayMenuEntry = Config.Bind("UI", "PlayMenuEntry", true, "Add a 'World Tour' entry to the Home Screen's Play menu, below the game's own Tour.");
        UiStyle = Config.Bind("UI", "Style", "Native", new ConfigDescription("Native: World Tour's screens are built from the game's own menus on the Home Screen (controller, keyboard and mouse). " +
            "Classic: the original overlay. Native falls back to Classic by itself if it can't be built or the Home Screen isn't shown.", new AcceptableValueList<string>("Native", "Classic")));
        NativeCarousels = Config.Bind("UI", "NativeCarousels", true, "Native style: show choices (country, line-up, characters...) as the game's settings carousels. Off: as buttons that cycle with left/right.");
        ListRows = Config.Bind("UI", "ListRows", 0, new ConfigDescription("Native style: rows shown at once in long lists (0 = fit to the screen).", new AcceptableValueRange<int>(0, 24)));
        MinStarsPerSong = Config.Bind("Tour", "MinStarsPerSong", 3, new ConfigDescription("Stars needed on every song of a stop to clear it (and unlock the next stop).", new AcceptableValueRange<int>(0, 5)));
        LegsPerTour = Config.Bind("Tour", "Regions", 6, new ConfigDescription("Regions per new tour (the home region included).", new AcceptableValueRange<int>(1, 20)));
        StopsPerLeg = Config.Bind("Tour", "StopsPerRegion", 3, new ConfigDescription("Cities per region for new tours.", new AcceptableValueRange<int>(1, 8)));
        EnableModifiers = Config.Bind("Modifiers", "Enabled", true, "Apply gig events/modifiers to World Tour songs.");
        EnableNativeModifiers = Config.Bind("Modifiers", "NativeModifiers", true, "Use the game's own note modifiers (strum only, lane swaps, reflection...) for World Tour songs.");
        MalfunctionEverySeconds = Config.Bind("Modifiers", "MalfunctionEverySeconds", 28f, "Average seconds between highway cut-outs (Equipment Malfunction).");
        MalfunctionLengthSeconds = Config.Bind("Modifiers", "MalfunctionLengthSeconds", 2.5f, "Length of a highway cut-out in seconds.");
        FogFadeScale = Config.Bind("Modifiers", "FogFadeScale", 0.35f, "Fog on the Highway: multiplier applied to the highway camera's fade distance (smaller = thicker fog).");
        ShowEventBanner = Config.Bind("Modifiers", "ShowEventBanner", true, "Show a banner when a gig event happens.");
        ApplyBandCharacters = Config.Bind("Band", "ApplyCharacters", true, "Show the tour band's chosen characters (only ones you own) for the players during World Tour songs. Nothing is saved to your profile.");
        BlockAnalyticsHook = Config.Bind("Safety", "SkipAnalyticsForTourSongs", true, "Skip the game's gameplay analytics report for World Tour songs (all HTTP is blocked during tour songs anyway).");
        if (!enabled) { L.LogInfo("Disabled in config."); return; }

        try
        {
            var h = new Harmony(Guid);
            Game.Guards.Apply(h);
            Game.GigEffects.Apply(h);
            Game.BandOverride.Apply(h);
            Game.InputBlock.Apply(h);
            UI.Native.MenuHooks.Apply(h);
            ClassInjector.RegisterTypeInIl2Cpp<UI.TourHost>();
            var go = new GameObject("BackstagePass.WorldTour");
            UnityEngine.Object.DontDestroyOnLoad(go);
            go.hideFlags = HideFlags.HideAndDontSave;
            go.AddComponent<UI.TourHost>();
            L.LogInfo($"World Tour ready. Press {Hotkey.Value} in the menus. Progress: {SavePath}");
        }
        catch (Exception e) { L.LogError("World Tour failed to start: " + e); }
    }
}
