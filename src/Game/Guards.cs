using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BackstagePass.WorldTour.Model;
using HarmonyLib;

namespace BackstagePass.WorldTour.Game;

/// <summary>
/// Keeps World Tour songs off the game's progression and off the network, and reads their results.
/// While <see cref="Gig.Active"/>:
///  - every HTTP request is redirected to a dead local address (HttpClient.SendAsync/SendAsyncWorker, as the loader does);
///  - the performance-tracking server is cancelled and the band's stat saving disabled when players spawn
///    (the same calls the game makes when a player drops out mid-song);
///  - ProgressionTracker.UpdateSongStats (XP, best scores, quests), GameplayManager.SaveReplayAndStats and
///    AchievementManager.ApplyResultStats are skipped;
///  - the result is copied (read-only) from Band.CreateResultStats.
/// If any required guard cannot be installed, <see cref="Ready"/> stays false and no gig can be launched.
/// </summary>
internal static class Guards
{
    public static bool Ready { get; private set; }
    public static readonly List<string> Missing = new();

    public static void Apply(Harmony h)
    {
        bool ok = true;

        // 1. HTTP gate (fail closed while a gig is active).
        var gates = AccessTools.GetDeclaredMethods(typeof(Il2CppSystem.Net.Http.HttpClient))
            .Where(m => (m.Name == "SendAsync" || m.Name == "SendAsyncWorker") && m.GetParameters().FirstOrDefault()?.ParameterType == typeof(Il2CppSystem.Net.Http.HttpRequestMessage))
            .ToList();
        int gated = 0;
        foreach (var g in gates)
            if (Patch(h, g, nameof(HttpGatePrefix), null)) gated++;
        if (gated == 0 || !gates.Any(g => g.Name == "SendAsyncWorker")) { ok = false; Missing.Add("HTTP gate"); }

        // 2. Progression / saving / achievements.
        ok &= Require(h, "RebirthClient.Common.Progression.ProgressionTracker", "UpdateSongStats", nameof(SkipBoolPrefix), null);
        ok &= Require(h, "RebirthClient.Gameplay.GameplayManager", "SaveReplayAndStats", nameof(SkipPrefix), null);
        ok &= Require(h, "RebirthClient.Common.Achievements.AchievementManager", "ApplyResultStats", nameof(SkipPrefix), null);
        ok &= Require(h, "RebirthClient.Gameplay.GameplayManager", "SpawnPlayers", null, nameof(SpawnPlayersPostfix));

        // 3. Result capture (read-only).
        ok &= Require(h, "RebirthCommon.Engine.Band", "CreateResultStats", null, nameof(CreateResultStatsPostfix));

        // 4. Optional: analytics report (takes a struct by value - optional, the HTTP gate covers it anyway).
        if (Plugin.BlockAnalyticsHook.Value)
            Require(h, "RebirthClient.Gameplay.GameplayAnalyticsReporter", "TrySubmit", nameof(SkipPrefix), null);

        Ready = ok;
        if (ok) Plugin.L.LogInfo($"Offline guards installed (HTTP gate on {gated} methods)");
        else Plugin.L.LogError("World Tour guards incomplete (" + string.Join(", ", Missing) + ") - gigs are DISABLED so nothing reaches your progress or the servers.");
    }

    static bool Require(Harmony h, string type, string method, string prefix, string postfix)
    {
        var t = AccessTools.TypeByName(type);
        var m = t == null ? null : AccessTools.GetDeclaredMethods(t).FirstOrDefault(x => x.Name == method);
        if (m == null) { Missing.Add(type + "." + method + " (not found)"); return false; }
        if (Patch(h, m, prefix, postfix)) return true;
        Missing.Add(type + "." + method);
        return false;
    }

    static bool Patch(Harmony h, MethodBase m, string prefix, string postfix)
    {
        try
        {
            h.Patch(m, prefix: prefix == null ? null : new HarmonyMethod(typeof(Guards), prefix),
                       postfix: postfix == null ? null : new HarmonyMethod(typeof(Guards), postfix));
            return true;
        }
        catch (Exception e) { Plugin.L.LogWarning($"hook {m.DeclaringType?.Name}.{m.Name} failed: {e.Message}"); return false; }
    }

    // ------------------------------------------------------------------ prefixes

    static void HttpGatePrefix(Il2CppSystem.Net.Http.HttpRequestMessage request)
    {
        if (!Gig.Active) return;
        try
        {
            var uri = request?.RequestUri?.ToString();
            request.RequestUri = new Il2CppSystem.Uri("http://127.0.0.1:9/blocked-by-backstagepass-worldtour");
            if (uri != null) Plugin.L.LogInfo("World Tour song: blocked online request " + SafePath(uri));
        }
        catch (Exception e) { Plugin.L.LogError("HTTP gate error: " + e.Message); }
    }

    static string SafePath(string uri)
    {
        try { return new Uri(uri).AbsolutePath; } catch { return "(request)"; }
    }

    static bool SkipPrefix(MethodBase __originalMethod)
    {
        if (!Gig.Active) return true;
        Plugin.L.LogInfo($"World Tour song: skipped {__originalMethod.DeclaringType?.Name}.{__originalMethod.Name}");
        return false;
    }

    static bool SkipBoolPrefix(ref bool __result)
    {
        if (!Gig.Active) return true;
        __result = false;
        Plugin.L.LogInfo("World Tour song: skipped progression update (no XP, best scores or quests)");
        return false;
    }

    static void SpawnPlayersPostfix(RebirthClient.Gameplay.GameplayManager __instance)
    {
        if (!Gig.Active) return;
        try { __instance.CancelPerformanceServer("World Tour (offline)"); }
        catch (Exception e) { Plugin.L.LogWarning("CancelPerformanceServer: " + e.Message); }
        try
        {
            var band = __instance._band;
            if (band != null) { band.DisableSaves(); Plugin.L.LogInfo("World Tour song: stat saving disabled, performance tracking cancelled"); }
            else Plugin.L.LogWarning("World Tour song: band not created yet; relying on the skipped save/progression hooks");
        }
        catch (Exception e) { Plugin.L.LogWarning("DisableSaves: " + e.Message); }
    }

    static void CreateResultStatsPostfix(RebirthCommon.Engine.Stats.ResultStats __result)
    {
        var gig = Gig.Current;
        if (gig == null || __result == null) return;
        try
        {
            bool failed = __result.Failed;
            int stars = failed ? 0 : (int)Math.Floor(__result.BandStars + 1e-4);
            gig.Result = new SongResult
            {
                SongId = gig.SongId, SongName = gig.SongName,
                Score = (long)Math.Min(long.MaxValue, __result.BandScore),
                Stars = Math.Clamp(stars, 0, 7),
                Accuracy = __result.BandAccuracy > 1.0001f ? __result.BandAccuracy / 100.0 : __result.BandAccuracy,
                FullCombo = __result.BandFullCombo,
                PlayedUtc = DateTime.UtcNow,
            };
            Plugin.L.LogInfo($"World Tour result: {gig.SongName}: {gig.Result.Score} pts, {__result.BandStars:F2} stars, accuracy {__result.BandAccuracy:F3}{(failed ? " (failed)" : "")}");
        }
        catch (Exception e) { Plugin.L.LogWarning("Reading results failed: " + e.Message); }
    }
}
