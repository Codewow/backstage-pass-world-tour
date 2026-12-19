using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BackstagePass.WorldTour.Model;
using RebirthClient.Common;
using RebirthClient.Common.Loading;
using RebirthClient.Common.Song;
using RebirthCommon.Song;
using RebirthCommon.Info;

namespace BackstagePass.WorldTour.Game;

/// <summary>Song library (from the Backstage Pass loader) and launching a song the way the game's own
/// difficulty-select screen does: GameplayParameters -> LoadingRoutineHelpers.EnqueueGameplayScene ->
/// LoadingManager.UnloadSceneAndLoad. Quickplay type, chosen venue, no active official tour.</summary>
internal static class Launcher
{
    static Task<List<TourSong>> _library;

    /// <summary>The loader's custom songs as tour songs (scanned in the background; null until ready).</summary>
    public static List<TourSong> LibraryIfReady()
    {
        _library ??= Task.Run(() =>
        {
            var list = new List<TourSong>();
            foreach (var s in BackstagePass.Game.CustomSongs.WaitForScan())
            {
                var t = new TourSong { Id = s.Id, Name = s.Name, Artist = s.Artist, Genre = s.Genre, Year = s.Year, LengthMs = s.LengthMs };
                int D(bool has, int d) => !has ? -1 : d < 0 ? -2 : Math.Clamp(d, 0, 6);
                t.Diff[(int)BandInstrument.Guitar] = D(s.HasGuitar || s.HasKeys, s.HasGuitar ? s.DiffGuitar : s.DiffKeys);
                t.Diff[(int)BandInstrument.Bass] = D(s.HasBass || s.HasGuitar || s.HasKeys, s.HasBass ? s.DiffBass : s.DiffGuitar);
                t.Diff[(int)BandInstrument.Drums] = D(s.HasDrums, s.DiffDrums);
                // The loader gives custom songs an empty (placeholder) vocal part, so vocals never qualify a song.
                t.Diff[(int)BandInstrument.Vocals] = -1;
                t.Diff[(int)BandInstrument.Gamepad] = D(s.HasGuitar || s.HasBass || s.HasKeys, s.HasGuitar ? s.DiffGuitar : s.HasBass ? s.DiffBass : s.DiffKeys);
                list.Add(t);
            }
            Plugin.L.LogInfo($"World Tour library: {list.Count} custom songs");
            return list;
        });
        if (!_library.IsCompleted) return null;
        if (_library.IsFaulted) { Plugin.L.LogError("Library scan failed: " + _library.Exception?.GetBaseException().Message); _library = Task.FromResult(new List<TourSong>()); }
        return _library.Result;
    }

    /// <summary>Songs the game actually has in its list right now (the loader merged them in).</summary>
    public static List<TourSong> Playable(List<TourSong> library)
    {
        try
        {
            var byId = GlobalVariables.Songs?.Cache?.SongsByID;
            if (byId == null) return new List<TourSong>();
            return library.Where(s => byId.ContainsKey(s.Id)).ToList();
        }
        catch { return library; }
    }

    public static bool InMenu
    {
        get { try { return GlobalVariables.LoadingManager?.CurrentScene == SceneIndex.Menu; } catch { return false; } }
    }

    public static SceneIndex? CurrentScene
    {
        get { try { return GlobalVariables.LoadingManager?.CurrentScene; } catch { return null; } }
    }

    /// <summary>Why a gig can't start now (null = it can).</summary>
    public static string CannotLaunch()
    {
        if (!Guards.Ready) return "Safety hooks are missing (see the log) - World Tour songs are disabled.";
        if (Gig.Active) return "A tour song is already running.";
        try
        {
            if (!InMenu) return "Go back to the main menus first.";
            if (GlobalVariables.Tour != null) return "Leave the game's own tour mode first.";
            if (GlobalVariables.Social != null && GlobalVariables.Social.IsInRoom) return "World Tour is offline only - leave the online room first.";
        }
        catch (Exception e) { return "Game not ready: " + e.Message; }
        return null;
    }

    /// <summary>Venue (scene build index) for a stop's size class; the game's VenueIndex values.</summary>
    public static byte VenueFor(VenueSize size, ulong seed)
    {
        byte[] pool = size switch
        {
            VenueSize.Club => new byte[] { 8, 13, 12 },       // dive bar, garage, skatepark
            VenueSize.Theater => new byte[] { 7, 9 },          // steel & sound hall, cathedral
            VenueSize.Arena => new byte[] { 10 },              // arena
            _ => new byte[] { 11 },                            // open-air arena
        };
        return pool[(int)(seed % (ulong)pool.Length)];
    }

    public static string VenueName(byte v) => v switch
    {
        7 => "Steel & Sound", 8 => "Dive Bar", 9 => "Cathedral", 10 => "Arena", 11 => "Arena (open air)",
        12 => "Skatepark", 13 => "Garage", _ => "Venue " + v,
    };

    /// <summary>The interop type exposes two parameterless constructors (the game's own .ctor and the
    /// interop allocator); prefer the game's (it sets the game's defaults), we set every field anyway.</summary>
    static GameplayParameters NewParameters()
    {
        var ctors = typeof(GameplayParameters).GetConstructors().Where(c => c.GetParameters().Length == 0).ToList();
        var pick = ctors.FirstOrDefault(c => c.GetCustomAttributes(false).Any(a => a.GetType().Name.Contains("CallerCount"))) ?? ctors.First();
        return (GameplayParameters)pick.Invoke(null);
    }

    /// <summary>Starts loading the gameplay scene for one tour song. Returns an error message or null.</summary>
    public static string Launch(Gig gig, byte venue)
    {
        var why = CannotLaunch();
        if (why != null) return why;
        SongEntry entry = null;
        try
        {
            var byId = GlobalVariables.Songs?.Cache?.SongsByID;
            if (byId == null || !byId.TryGetValue(gig.SongId, out entry) || entry == null)
                return "This song isn't in the game's song list (is the song loader running?).";
        }
        catch (Exception e) { return "Song lookup failed: " + e.Message; }

        Gig.Current = gig;                       // guards on before anything loads
        gig.LaunchedUtc = DateTime.UtcNow;
        try
        {
            BandOverride.Arm(gig.Characters);
            var p = NewParameters();
            p.Type = GameplayType.Quickplay;
            p.Mode = GameplayMode.Standard;
            p.Venue = (VenueIndex)venue;
            p.SongSelection = new SongSelection(entry);
            p.SpeedPercentage = 100;
            p.GlobalModifiers = 0;
            var routines = new Il2CppSystem.Collections.Generic.List<ILoadingRoutine>();
            LoadingRoutineHelpers.EnqueueGameplayScene(routines, p);
            GlobalVariables.LoadingManager.UnloadSceneAndLoad(routines.Cast<Il2CppSystem.Collections.Generic.IEnumerable<ILoadingRoutine>>());
            Plugin.L.LogInfo($"World Tour: launching {gig.SongName} at {VenueName(venue)} with [{string.Join(", ", gig.Modifiers.Select(m => m.Name))}]");
            return null;
        }
        catch (Exception e)
        {
            Gig.Current = null;
            BandOverride.Disarm();
            Plugin.L.LogError("Launch failed: " + e);
            return "Could not start the song: " + e.Message;
        }
    }
}
