using System;
using System.Reflection;

namespace BackstagePass.WorldTour.Game;

/// <summary>
/// Registers World Tour with the Backstage Pass Mod Manager's in-game "Backstage" menu when it is installed:
/// BackstagePass.ModManager.ModHub.Register(id, title, description, Action open, Func&lt;bool&gt; isAvailable),
/// called by reflection so there is no hard dependency. Retried for a while (plugin load order).
/// </summary>
internal static class ModHubBridge
{
    static bool _done;
    static int _tries;

    public static void TryRegister(Action open, Func<bool> isAvailable)
    {
        if (_done || _tries > 20) return;
        _tries++;
        try
        {
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                var t = asm.GetType("BackstagePass.ModManager.ModHub", false);
                if (t == null) continue;
                var m = t.GetMethod("Register", BindingFlags.Public | BindingFlags.Static, null,
                    new[] { typeof(string), typeof(string), typeof(string), typeof(Action), typeof(Func<bool>) }, null);
                if (m == null) { Plugin.L.LogWarning("ModHub found but Register(id, title, description, open, isAvailable) is missing"); _done = true; return; }
                m.Invoke(null, new object[] { "backstagepass.worldtour", "World Tour",
                    "Take your band on a world tour: pick a home country, play setlists city by city, survive gig events.", open, isAvailable });
                Plugin.L.LogInfo("Registered with the mod manager's Backstage menu");
                _done = true;
                return;
            }
        }
        catch (Exception e) { Plugin.L.LogWarning("ModHub registration failed: " + (e.InnerException ?? e).Message); _done = true; }
    }
}
