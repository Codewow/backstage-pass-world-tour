using System;
using System.Collections.Generic;
using RebirthClient.Common.Cosmetics;

namespace BackstagePass.WorldTour.Game;

internal sealed class CharacterOption
{
    public string Id, Name;
}

/// <summary>Read-only access to the game's character list, filtered by its own ownership check.</summary>
internal static class Cosmetics
{
    /// <summary>Characters the player owns or has unlocked (Cosmetic.IsAvailable), default character first.
    /// Never unlocks, rewards or marks anything.</summary>
    public static List<CharacterOption> Owned()
    {
        var list = new List<CharacterOption>();
        try
        {
            var cfg = RebirthClient.Common.GlobalVariables.Cosmetics?.Config;
            if (cfg == null) return list;
            var def = cfg.DefaultCharacter;
            if (def != null) list.Add(new CharacterOption { Id = def.Id, Name = NameOf(def) + " (default)" });
            var chars = cfg.Characters;
            for (int i = 0, n = Count(chars); i < n; i++)
            {
                var c = chars[i];
                if (c == null || (def != null && c.Id == def.Id)) continue;
                bool ok;
                try { ok = c.IsAvailable(); } catch { ok = false; }
                if (ok) list.Add(new CharacterOption { Id = c.Id, Name = NameOf(c) });
            }
        }
        catch (Exception e) { Plugin.L.LogWarning("Reading characters failed: " + e.Message); }
        return list;
    }

    public static CharacterCosmetic FindCharacter(CosmeticsConfig cfg, string id)
    {
        var chars = cfg.Characters;
        for (int i = 0, n = Count(chars); i < n; i++)
            if (chars[i] != null && chars[i].Id == id) return chars[i];
        return null;
    }

    static int Count(Il2CppSystem.Collections.Generic.IReadOnlyList<CharacterCosmetic> l) =>
        l.Cast<Il2CppSystem.Collections.Generic.IReadOnlyCollection<CharacterCosmetic>>().Count;

    public static string NameOf(Cosmetic c)
    {
        try
        {
            var n = c.ToLocalizedName();
            if (!string.IsNullOrWhiteSpace(n)) return n;
        }
        catch { }
        try { return c.Id; } catch { return "?"; }
    }
}
