using System;
using System.Collections.Generic;
using System.Linq;
using BackstagePass.WorldTour.Game;
using BackstagePass.WorldTour.Model;
using BackstagePass.WorldTour.UI.Native;
using UnityEngine;
using MainMenuT = RebirthClient.Menu.MainMenu.MainMenu;

namespace BackstagePass.WorldTour.UI;

/// <summary>
/// The native screens: one thin builder per screen on top of <see cref="NativePage"/> (list rows on the left, the
/// info panel on the right). State and actions are shared with the classic overlay; any exception tears the page
/// down and reopens the same screen in the classic overlay.
/// </summary>
internal sealed partial class TourController
{
    enum NScreen { Home, History, Achievements, NewTour, Band, Tour, Stop, Shop, Poster }

    NativePage _page;
    NScreen _ns;
    bool _nativeBroken, _waitLibrary;
    NScreen? _pendingNative;
    double _pendingNativeUntil;
    List<string> _countryNames, _regions;
    List<(double x, double y)> _countryPts;
    double _abandonUntil;

    const string Gold = "#FFCC4D", Green = "#80FF99", Red = "#FF9980", Grey = "#A8AEB8", Blue = "#A8D0FF";
    static string C(string color, string text) => $"<color={color}>{text}</color>";
    static string E(string s) => NativeKit.Esc(s);
    static readonly List<string> EventLabels = Enum.GetValues(typeof(GigEventMode)).Cast<GigEventMode>().Select(m => m.Label()).ToList();
    static readonly List<string> InBand = new() { "In the band", "Not in the band" };

    bool UseNative => !_nativeBroken && !MenuHooks.Failed && _initError == null &&
                      string.Equals(Plugin.UiStyle.Value, "Native", StringComparison.OrdinalIgnoreCase);

    void InitNative()
    {
        MenuHooks.PageOpen = () => NativeOpen;
        MenuHooks.BackRequested = () => { if (NativeOpen) _page?.RequestBack(); };
        MenuHooks.MenuDisabled = () =>
        {
            if (!NativeOpen) return;
            _page?.MenuGone();
            NativeOpen = false;
            try { MainMenuT._currentSubMenu = MainMenuT.SubMenu.Play; } catch { }
        };
        MenuHooks.Disabled = () => NativeFailed("the Home Screen integration", null);
    }

    // ------------------------------------------------------------------ open / close / fallback

    bool TryOpenNative(NScreen screen)
    {
        if (!UseNative || _session == null || !MenuHooks.MenuReady) return false;
        try
        {
            _page ??= new NativePage { Back = NativeBack, MapClicked = NativeMapClick, Gone = () => NativeOpen = false };
            _page.Open(MenuHooks.Menu);
            NativeOpen = true;
            Launcher.LibraryIfReady();
            ShowNative(screen);
            if (NativeOpen && _session.LoadProblem != null) SetStatus("Your previous World Tour save could not be read: " + _session.LoadProblem, true);
            return NativeOpen;
        }
        catch (Exception e) { NativeFailed("opening the World Tour page", e, reopenClassic: false); return false; }
    }

    /// <summary>Opens the native page as soon as the Home Screen is back (after a song); classic if it doesn't come.</summary>
    void RequestNative(NScreen screen)
    {
        if (IsOpen) return;
        if (MenuHooks.MenuReady && TryOpenNative(screen)) return;
        _pendingNative = screen;
        _pendingNativeUntil = Now + 8;
    }

    void CloseNative()
    {
        NativeOpen = false;
        try { _page?.Close(true); }
        catch (Exception e) { Plugin.L.LogWarning("Closing the World Tour page: " + e.Message); }
    }

    void NativeFailed(string what, Exception e, bool reopenClassic = true)
    {
        bool wasOpen = NativeOpen;
        if (!_nativeBroken) Plugin.L.LogError($"World Tour native screens disabled ({what} failed); using the classic overlay. {e}");
        _nativeBroken = true;
        NativeOpen = false;
        try { _page?.Close(true); } catch { }
        try { _page?.Destroy(); } catch { }
        _page = null;
        if (wasOpen && reopenClassic && Launcher.InMenu)
        {
            OpenClassic();
            _screen = ClassicScreen(_ns);
        }
    }

    static Screen ClassicScreen(NScreen s) => s switch
    {
        NScreen.NewTour => Screen.NewTour, NScreen.Band => Screen.Band, NScreen.Tour or NScreen.Stop => Screen.Tour,
        NScreen.Shop => Screen.Shop, NScreen.Poster => Screen.Poster, _ => Screen.Home,
    };

    void UpdateNative()
    {
        if (_pendingNative.HasValue && !IsOpen)
        {
            var s = _pendingNative.Value;
            if (MenuHooks.MenuReady && Launcher.InMenu)
            {
                _pendingNative = null;
                if (!TryOpenNative(s)) { OpenClassic(); _screen = ClassicScreen(s); }
            }
            else if (Now > _pendingNativeUntil)
            {
                _pendingNative = null;
                if (Launcher.InMenu && !Gig.Active) { OpenClassic(); _screen = ClassicScreen(s); }
            }
        }
        if (!NativeOpen || _page == null) return;
        try
        {
            _page.Suspended = _prompt != null;
            _page.Update();
            if (!NativeOpen) return;
            if (_waitLibrary && _library != null) { _waitLibrary = false; RefreshNative(); }
            if (_ns == NScreen.NewTour && _prompt == null && !_page.DialogOpen)
            {
                int sh = NativeKit.Shoulder();
                if (sh != 0) MoveCountry(sh < 0 ? NavDir.Up : NavDir.Down);
            }
        }
        catch (Exception e) { NativeFailed("updating the World Tour page", e); }
    }

    void ShowNative(NScreen s, string key = null)
    {
        if (!NativeOpen || _page == null) return;
        try
        {
            _ns = s;
            switch (s)
            {
                case NScreen.Home: NHome(key); break;
                case NScreen.History: NHistory(key); break;
                case NScreen.Achievements: NAchievements(key); break;
                case NScreen.NewTour: NNewTour(key); break;
                case NScreen.Band: NBand(key); break;
                case NScreen.Tour: NTour(key); break;
                case NScreen.Stop: NStop(key); break;
                case NScreen.Shop: NShop(key); break;
                case NScreen.Poster: NPoster(key); break;
            }
        }
        catch (Exception e) { NativeFailed("showing a World Tour screen", e); }
    }

    void RefreshNative() => ShowNative(_ns, _page?.SelectedKey);

    void NativeBack()
    {
        switch (_ns)
        {
            case NScreen.Home: CloseNative(); break;
            case NScreen.History: ShowNative(NScreen.Home, "hist"); break;
            case NScreen.Achievements: ShowNative(NScreen.Home, "ach"); break;
            case NScreen.NewTour: ShowNative(NScreen.Home, "new"); break;
            case NScreen.Band: ShowNative(_bandForNewTour ? NScreen.NewTour : NScreen.Tour, _bandForNewTour ? "next" : "band"); break;
            case NScreen.Tour: ShowNative(NScreen.Home, "cont"); break;
            case NScreen.Stop: ShowNative(NScreen.Tour, "stop:" + _selectedStop); break;
            case NScreen.Shop: ShowNative(NScreen.Tour, "shop"); break;
            case NScreen.Poster:
                if (_posterView != null) { var id = _posterView.Id; _posterView = null; ShowNative(NScreen.History, "h:" + id); }
                else ShowNative(_session.Tour != null ? NScreen.Tour : NScreen.Home, "poster");
                break;
        }
    }

    void NativeMapClick(Vector2 uv)
    {
        if (_map == null) return;
        if (_ns == NScreen.NewTour)
        {
            int c = _map.CountryAtUv(uv.x, uv.y);
            if (c < 0) return;
            PickCountry(c);
            NativeKit.Sound();
        }
        else if (_ns == NScreen.Tour && _session.Plan != null)
        {
            var stops = _session.Plan.AllStops.ToList();
            int i = _map.PinAtUv(stops.Select(s => new MapView.Pin(s.Lon, s.Lat, 0)).ToList(), uv.x, uv.y);
            if (i >= 0) _page.Select("stop:" + stops[i].Id);
        }
    }

    void LaunchFromNative(Gig gig, byte venue)
    {
        var err = Launcher.Launch(gig, venue);
        if (err != null) { SetStatus(err, true); return; }
        try { MainMenuT._currentSubMenu = MainMenuT.SubMenu.Play; } catch { }
        _page.Freeze(true);
        _page.Status($"Starting {gig.SongName}...", false);
    }

    void NInfo(string title, string header, string body, Texture2D map = null) => _page.Info(title, header, body, map);

    // ------------------------------------------------------------------ shared text

    string TourHeader()
    {
        var t = _session.Tour; var plan = _session.Plan;
        if (t == null || plan == null) return "";
        int cleared = plan.AllStops.Count(s => TourProgress.IsCleared(t, s, _session.MinStars));
        return $"{cleared}/{plan.StopCount} stops   {t.TotalStars} stars   {t.Money:N0} money   {t.TotalFans:N0} fans   Rival: {E(t.RivalName)} ({t.RivalScore:N0})";
    }

    HashSet<int> VisitedCountries()
    {
        var t = _session.Tour; var plan = _session.Plan;
        if (t == null || plan == null) return new HashSet<int>();
        return new HashSet<int>(plan.AllStops.Where(s => TourProgress.IsCleared(t, s, _session.MinStars)).Select(s => _session.World.Get(s.CountryCode)?.Index ?? -1));
    }

    Texture2D TourMap(string highlightId)
    {
        var t = _session.Tour; var plan = _session.Plan;
        if (t == null || plan == null) return null;
        _map ??= new MapView(_session.World);
        int min = _session.MinStars;
        var stops = plan.AllStops.ToList();
        var pins = stops.Select(s => new MapView.Pin(s.Lon, s.Lat, TourProgress.IsCleared(t, s, min) ? 2 : TourProgress.IsUnlocked(plan, t, s, min) ? 1 : 0)).ToList();
        int hi = stops.FindIndex(s => s.Id == highlightId);
        int selCountry = hi >= 0 ? _session.World.Get(stops[hi].CountryCode)?.Index ?? -1 : -1;
        return _map.Composed(-1, selCountry, _session.World.Get(t.Origin)?.Index ?? -1, VisitedCountries(), pins, hi);
    }

    Texture2D PosterMap(TourSummary p)
    {
        _map ??= new MapView(_session.World);
        var pins = p.Route.Select(r => new MapView.Pin(r.Lon, r.Lat, r.Cleared ? 2 : 0)).ToList();
        return _map.Composed(-1, -1, _session.World.Get(p.Origin)?.Index ?? -1, null, pins, -1);
    }

    static string Stars(int n) => n <= 0 ? "no stars" : n == 1 ? "1 star" : $"{n} stars";

    // ------------------------------------------------------------------ home

    void NHome(string key)
    {
        var t = _session.Tour; var plan = _session.Plan;
        _page.Begin("World Tour");
        string about = "Take your band around the world with your own songs. Start at home, play setlists city by city, win fans and money, hire a crew and outplay your rival.\n\n" +
                       C(Grey, "World Tour keeps its own progress file and plays your custom songs offline: tour songs never count towards the game's XP, scores, unlocks or leaderboards, and nothing is sent online while one plays.");
        _map ??= new MapView(_session.World);
        if (t != null && plan != null)
        {
            _page.Button("cont", "Continue tour", () => ShowNative(NScreen.Tour), () =>
            {
                var next = TourProgress.NextStop(plan, t, _session.MinStars);
                NInfo(E(t.BandName), TourHeader(),
                      $"From {E(_session.World.Get(t.Origin)?.Name)}.\n" + (next != null ? $"Next show: {C(Gold, E(next.City))}, {E(next.CountryName)} ({_session.Story.ChapterName(StoryEngine.ChapterOf(plan, next))})." : "Every show is played - see the tour poster."),
                      TourMap(next?.Id));
            });
        }
        _page.Button("new", t != null ? "Start a new tour" : "Start a new World Tour", BeginNewTourNative, () =>
            NInfo("New tour", "", "Pick your home country on the world map, name the band, choose the line-up and the gig events, then the band's characters.\n\n" +
                  (t != null ? C(Red, "Starting a new tour ends the current one (it goes into your history).") + "\n\n" : "") + about, _map.Texture(-1, -1, -1, null)));
        int hist = _session.Save.History.Count;
        _page.Button("hist", $"Past tours ({hist})", () => ShowNative(NScreen.History), () =>
            NInfo("Past tours", "", hist == 0 ? "None yet. Finished and abandoned tours are kept here with their tour poster." :
                  string.Join("\n", _session.Save.History.AsEnumerable().Reverse().Take(8).Select(HistoryLine))),
            locked: hist == 0, lockedPress: () => SetStatus("No past tours yet."));
        int got = _session.Save.Achievements.Count, all = TourPoster.Achievements.Count;
        _page.Button("ach", $"Achievements ({got}/{all})", () => ShowNative(NScreen.Achievements), () =>
            NInfo("World Tour achievements", $"{got} of {all} unlocked",
                  string.Join("\n", TourPoster.Achievements.Select(d => _session.Save.Achievements.Any(a => a.Id == d.Id) ? C(Gold, d.Name) : C(Grey, d.Name))) +
                  "\n\n" + C(Grey, "Kept in World Tour's own save; the game's achievements are never touched.")));
        _page.Button("close", "Close World Tour", CloseNative, () => NInfo("World Tour", "", about, _map.Texture(-1, -1, -1, null)));
        _page.End(key);
    }

    string HistoryLine(TourSummary h) =>
        $"{h.EndedUtc.ToLocalTime():yyyy-MM-dd}  {E(h.BandName)} from {E(_session.World.Get(h.Origin)?.Name ?? h.Origin)}: " +
        $"{(h.Completed ? C(Gold, "completed") : "ended")} - {h.StopsCleared}/{h.StopsTotal} stops, {Stars(h.Stars)}{(h.Fans > 0 ? $", {h.Fans:N0} fans" : "")}";

    void BeginNewTourNative()
    {
        if (_session.Tour != null) SetStatus("Starting a new tour will end the current one (it goes into your history).");
        ShowNative(NScreen.NewTour);
    }

    void NHistory(string key)
    {
        _page.Begin("Past Tours");
        foreach (var h in _session.Save.History.AsEnumerable().Reverse().Take(40))
        {
            var entry = h;
            _page.Button("h:" + h.Id, $"{h.EndedUtc.ToLocalTime():yyyy-MM-dd}  {h.BandName}{(h.Completed ? "" : " (ended)")}",
                () => { _posterView = entry; ShowNative(NScreen.Poster); },
                () => NInfo(E(entry.BandName), $"{entry.StopsCleared}/{entry.StopsTotal} stops   {Stars(entry.Stars)}   {entry.Fans:N0} fans   {entry.Money:N0} money",
                            HistoryLine(entry) + "\n\n" + C(Grey, "Press to see the tour poster."), entry.Route.Count > 0 ? PosterMap(entry) : null));
        }
        _page.Button("back", "Back", NativeBack, () => NInfo("Past tours", "", "Finished and abandoned tours, newest first."));
        _page.End(key);
    }

    void NAchievements(string key)
    {
        _page.Begin("Achievements");
        foreach (var d in TourPoster.Achievements)
        {
            var def = d;
            var rec = _session.Save.Achievements.FirstOrDefault(a => a.Id == def.Id);
            _page.Button("a:" + def.Id, (rec != null ? "Unlocked: " : "") + def.Name, () => { },
                () => NInfo(def.Name, rec != null ? $"Unlocked {rec.EarnedUtc.ToLocalTime():yyyy-MM-dd}{(rec.Band != null ? " with " + E(rec.Band) : "")}" : "Not unlocked yet",
                            E(def.Text) + "\n\n" + C(Grey, "World Tour's own achievements (kept in its save; the game's achievements are never touched).")),
                locked: rec == null, lockedPress: () => { });
        }
        _page.Button("back", "Back", NativeBack, () => NInfo("Achievements", "", "World Tour's own achievements."));
        _page.End(key);
    }

    // ------------------------------------------------------------------ new tour

    void EnsureCountryData()
    {
        if (_countryNames != null) return;
        _map ??= new MapView(_session.World);
        _countryNames = _session.World.Countries.Select(c => c.Name).ToList();
        _countryPts = MapNav.CountryPoints(_session.World, _map.Projection);
        _regions = MapNav.RegionsWestToEast(_session.World);
    }

    int DefaultCountry()
    {
        try
        {
            var code = System.Globalization.RegionInfo.CurrentRegion.ThreeLetterISORegionName;
            var c = _session.World.Get(code);
            if (c != null) return c.Index;
        }
        catch { }
        return (_session.World.Get("USA") ?? _session.World.Countries[0]).Index;
    }

    int RegionIndex(int country) => Math.Max(0, _regions.IndexOf(_session.World.Countries[Math.Max(0, country)].Region));

    bool NewTourReady => _pickedCountry >= 0 && _lineup.Any(i => i != BandInstrument.Vocals);

    void NNewTour(string key)
    {
        EnsureCountryData();
        if (_pickedCountry < 0 || _pickedCountry >= _session.World.Countries.Count) _pickedCountry = DefaultCountry();
        _page.Begin("New Tour");
        _page.Choice("country", "Home country", _countryNames, _pickedCountry, (old, step) => StepCountry(old, step < 0 ? NavDir.Left : NavDir.Right), InfoNewTour);
        _page.Choice("region", "Region", _regions, RegionIndex(_pickedCountry), (old, step) =>
        {
            int r = ListWindow.Wrap(old + step, _regions.Count);
            int c = MapNav.RegionAnchor(_session.World, _regions[r]);
            if (c >= 0) { _pickedCountry = c; _page.SetChoice("country", c); }
            return r;
        }, InfoNewTour);
        _page.Button("name", "Band name: " + _bandName, AskBandName, InfoNewTour);
        foreach (BandInstrument i in Enum.GetValues(typeof(BandInstrument)))
        {
            var inst = i;
            _page.Choice("inst:" + inst, InstrumentName(inst), InBand, _lineup.Contains(inst) ? 0 : 1, (old, step) =>
            {
                if (_lineup.Contains(inst)) _lineup.Remove(inst); else _lineup.Add(inst);
                _page.SetLocked("next", !NewTourReady);
                return _lineup.Contains(inst) ? 0 : 1;
            }, InfoNewTour);
        }
        _page.Choice("events", "Gig events", EventLabels, (int)_newEvents, (old, step) =>
        {
            _newEvents = (GigEventMode)ListWindow.Wrap(old + step, EventLabels.Count);
            return (int)_newEvents;
        }, InfoNewTour);
        _page.Button("next", "Next: the band's characters", () =>
        {
            _owned = Cosmetics.Owned();
            _bandForNewTour = true;
            _charPick.Clear();
            ShowNative(NScreen.Band);
        }, InfoNewTour, locked: !NewTourReady, lockedPress: () => SetStatus("Pick a home country and at least one instrument besides vocals.", true));
        _page.Button("back", "Back", NativeBack, InfoNewTour);
        _page.End(key ?? "country");
    }

    int StepCountry(int from, NavDir dir)
    {
        int n = MapNav.Step(_countryPts, from, dir, MapView.TexW);
        if (n < 0) return from;
        _pickedCountry = n;
        _page.SetChoice("region", RegionIndex(n));
        return n;
    }

    void MoveCountry(NavDir dir)
    {
        int old = _pickedCountry;
        int n = StepCountry(old, dir);
        if (n == old) { NativeKit.Sound(error: true); return; }
        NativeKit.Sound();
        _page.SetChoice("country", n);
        InfoNewTour();
    }

    void PickCountry(int c)
    {
        _pickedCountry = c;
        _page.SetChoice("country", c);
        _page.SetChoice("region", RegionIndex(c));
        InfoNewTour();
    }

    void InfoNewTour()
    {
        EnsureCountryData();
        if (_pickedCountry < 0) return;
        var c = _session.World.Countries[_pickedCountry];
        var home = _session.World.CitiesOf(c.Code).FirstOrDefault();
        var pins = home == null ? new List<MapView.Pin>() : new List<MapView.Pin> { new(home.Lon, home.Lat, 1) };
        string lineup = _lineup.Count == 0 ? C(Red, "nobody yet") : string.Join(", ", _lineup.OrderBy(i => i).Select(InstrumentName));
        string body =
            $"Hometown show: {C(Gold, E(home?.Name ?? "nearby (no city on file)"))}\n" +
            $"Band: {E(_bandName)}\nLine-up: {lineup}\nGig events: {_newEvents.Label()}\n\n" +
            C(Grey, "Left/right on Home country moves across the map (west/east), LB/RB or Page Up/Down north/south. Region jumps around the world. You can also click the map.") + "\n" +
            C(Grey, "Setlists only use songs with a part for your line-up; vocals are cosmetic for now. Map: Natural Earth (public domain).") +
            (_session.Tour != null ? "\n" + C(Red, "Starting a new tour ends the current one (it goes into your history).") : "");
        NInfo(E(c.Name), E(c.Region), body, _map.Composed(-1, _pickedCountry, -1, null, pins, pins.Count > 0 ? 0 : -1, connect: false));
    }

    void AskBandName()
    {
        void Done(string s)
        {
            if (!string.IsNullOrWhiteSpace(s)) { s = s.Trim(); _bandName = s.Length > 40 ? s.Substring(0, 40) : s; }
            if (NativeOpen && _ns == NScreen.NewTour) { _page.SetLabel("name", "Band name: " + _bandName); InfoNewTour(); }
        }
        bool shown = false;
        try { shown = _page.AskText("Band name", "What is your band called?", _bandName, Done); }
        catch (Exception e) { Plugin.L.LogWarning("The game's text entry dialog is unavailable (" + e.Message + "); using World Tour's own"); }
        if (!shown) OpenPrompt("Band name", _bandName, Done);
    }

    // ------------------------------------------------------------------ band

    void NBand(string key)
    {
        _owned ??= Cosmetics.Owned();
        if (!_bandForNewTour && _session.Tour == null) { ShowNative(NScreen.Home); return; }
        var lineup = _bandForNewTour ? _lineup.OrderBy(i => i).ToList() : _session.Tour.Instruments.OrderBy(i => i).ToList();
        var values = new List<string> { "Game default" };
        values.AddRange(_owned.Select(o => o.Name));
        _page.Begin(_bandForNewTour ? "The Band" : "Band");
        foreach (var i in lineup)
        {
            var inst = i;
            if (!_charPick.ContainsKey(inst))
            {
                string current = _bandForNewTour ? null : _session.Tour.Band.TryGetValue(inst, out var bm) ? bm.CosmeticId : null;
                _charPick[inst] = current == null ? -1 : _owned.FindIndex(o => o.Id == current);
            }
            _page.Choice("char:" + inst, InstrumentName(inst), values, _charPick[inst] + 1, (old, step) =>
            {
                int v = ListWindow.Wrap(old + step, values.Count);
                _charPick[inst] = v - 1;
                return v;
            }, InfoBand);
        }
        if (_bandForNewTour) _page.Button("start", "Start the tour!", () => { StartTour(lineup); ShowNative(NScreen.Tour); }, InfoBand);
        else _page.Button("save", "Save band", () =>
        {
            _session.Tour.Band = BandFromPicks(lineup);
            _session.Persist();
            _charPick.Clear();
            SetStatus("Band saved.");
            ShowNative(NScreen.Tour, "band");
        }, InfoBand);
        _page.Button("back", "Back", () => { if (!_bandForNewTour) _charPick.Clear(); NativeBack(); }, InfoBand);
        _page.End(key);
    }

    void InfoBand()
    {
        var lineup = _bandForNewTour ? _lineup.OrderBy(i => i).ToList() : _session.Tour?.Instruments.OrderBy(i => i).ToList() ?? new List<BandInstrument>();
        string picks = string.Join("\n", lineup.Select(i =>
        {
            int idx = _charPick.TryGetValue(i, out var v) ? v : -1;
            return $"{InstrumentName(i)}: {(idx < 0 || idx >= _owned.Count ? C(Grey, "game default (your profile's character)") : C(Gold, E(_owned[idx].Name)))}";
        }));
        NInfo(_bandForNewTour ? E(_bandName) : E(_session.Tour?.BandName), "The band's characters",
              picks + "\n\n" + C(Grey, "Only characters you own or have unlocked in the game are listed. During tour songs each player appears as the character for the instrument they play; your saved profile is not changed.") +
              (_owned.Count == 0 ? "\n" + C(Red, "Characters aren't available right now - the game's defaults will be used.") : ""));
    }

    // ------------------------------------------------------------------ tour (route)

    void NTour(string key)
    {
        var t = _session.Tour; var plan = _session.Plan;
        if (t == null || plan == null) { _ns = NScreen.Home; NHome(null); return; }
        int min = _session.MinStars;
        _selectedStop ??= TourProgress.NextStop(plan, t, min)?.Id ?? plan.AllStops.LastOrDefault()?.Id;
        _page.Begin(t.BandName);
        foreach (var leg in plan.Legs)
            foreach (var stop in leg.Stops)
            {
                var s = stop;
                var st = t.Stop(s.Id);
                bool cleared = TourProgress.IsCleared(t, s, min), open = TourProgress.IsUnlocked(plan, t, s, min);
                string tag = cleared ? $"cleared, {Stars(st?.Stars ?? 0)}" : open ? (st == null || st.Setlist.Count == 0 ? "next show" : $"{st.Results.Count}/{st.Setlist.Count} played") : "locked";
                string role = s.Finale ? " (finale)" : StoryEngine.IsHeadline(plan, s) ? " (headline)" : StoryEngine.IsBattle(plan, s) ? " (battle)" : "";
                _page.Button("stop:" + s.Id, $"{s.City}, {s.CountryName} - {tag}{role}", () =>
                {
                    if (!TourProgress.IsUnlocked(plan, t, s, min)) { SetStatus($"Locked: clear the previous stop ({min}+ stars on every song) to book {s.City}.", true); return; }
                    _selectedStop = s.Id;
                    ShowNative(NScreen.Stop);
                }, () => { _selectedStop = s.Id; NInfo(StopTitle(s), TourHeader(), StopSummary(s, full: false), TourMap(s.Id)); });
            }
        _page.Button("shop", "Crew & travel", () => ShowNative(NScreen.Shop), () => NInfo("Crew & travel", TourHeader(),
            $"Bank: {C(Gold, t.Money.ToString("N0"))} money.\nCrew: {(t.Crew.Count == 0 ? "nobody yet" : string.Join(", ", t.Crew.Select(k => Crew.Get(k)?.Name ?? k)))}\nTravel: {Travel.Name(t.Travel)}\n\n" +
            C(Grey, "Hire crew and upgrade your ride with the money from your shows.")));
        _page.Button("band", "Band", () => { _owned = Cosmetics.Owned(); _charPick.Clear(); _bandForNewTour = false; ShowNative(NScreen.Band); },
            () => NInfo("Band", TourHeader(), string.Join("\n", t.Instruments.OrderBy(i => i).Select(i => $"{InstrumentName(i)}: {(t.Band.TryGetValue(i, out var m) && m?.DisplayName != null ? E(m.DisplayName) : C(Grey, "game default"))}")) +
                            "\n\n" + C(Grey, "Change the characters your band appears as during tour songs.")));
        _page.Button("poster", "Tour poster", () => { _posterView = null; ShowNative(NScreen.Poster); }, () => NInfo("Tour poster", TourHeader(), "The tour so far: route, fans, money, best shows and press quotes.", TourMap(null)));
        _page.Button("home", "World Tour home", () => ShowNative(NScreen.Home, "cont"), () => NInfo("World Tour", TourHeader(), "Past tours, achievements, or a new tour.", TourMap(null)));
        _page.Button("abandon", "Abandon tour", AbandonNative, () => NInfo("Abandon tour", TourHeader(), C(Red, "Ends this tour now. It goes into your history as unfinished.")));
        _page.End(key ?? "stop:" + _selectedStop);
    }

    void AbandonNative()
    {
        void Do()
        {
            _session.EndTour(false);
            SetStatus("Tour abandoned (kept in your history).");
            ShowNative(NScreen.Home);
        }
        bool shown = false;
        try { shown = _page.Confirm("Abandon tour?", "The tour ends here and goes into your history as unfinished.", "Abandon", "Keep touring", Do); }
        catch (Exception e) { Plugin.L.LogWarning("The game's dialog is unavailable (" + e.Message + ")"); }
        if (shown) return;
        if (Now < _abandonUntil) { _abandonUntil = 0; Do(); return; }
        _abandonUntil = Now + 4;
        SetStatus("Press Abandon tour again to confirm.", true);
    }

    string StopTitle(TourStop s) => E(s.City) + (s.Finale ? "  -  Tour finale" : "");


    /// <summary>The stop's facts and state; with <paramref name="full"/> also events, last result, review and hints.</summary>
    string StopSummary(TourStop s, bool full)
    {
        var t = _session.Tour; var plan = _session.Plan; var ctx = _session.Ctx; int min = _session.MinStars;
        var lines = new List<string>
        {
            $"{E(s.CountryName)}  -  {E(s.Region)}  -  {s.DistanceKm:N0} km from home",
            $"Difficulty {1 + (int)(s.Tier * 4.99)}/5  -  {s.SongCount} songs  -  planned venue: {SizeName(s.Size)}",
        };
        int chapter = StoryEngine.ChapterOf(plan, s);
        var tags = new List<string> { $"Chapter {chapter}: {E(_session.Story.ChapterName(chapter))}" };
        if (StoryEngine.IsHeadline(plan, s)) tags.Add(s.Finale ? "finale headline show" : "headline show (+1 song, pick an encore)");
        bool battle = StoryEngine.IsBattle(plan, s);
        if (battle) tags.Add("BATTLE GIG vs " + E(t.RivalName));
        lines.Add(C(Gold, string.Join("  -  ", tags)));
        bool open = TourProgress.IsUnlocked(plan, t, s, min);
        var st = t.Stop(s.Id);
        if (!open) { lines.Add(C(Grey, $"Locked. Clear the previous stop (at least {min} stars on every song) to book this show.")); return string.Join("\n", lines); }
        if (st == null || st.Setlist.Count == 0)
        {
            lines.Add($"{StoryEngine.RegionFans(t, s.Region):N0} fans here.  Not booked yet.");
            if (full) lines.Add("\n" + BookingText(s));
            return string.Join("\n", lines);
        }
        byte venue = byte.TryParse(st.Venue, out var v) ? v : Launcher.VenueFor(st.Size ?? s.Size, s.Seed);
        string offer = st.Offer == StoryEngine.Risky ? "  -  festival slot" : st.Offer == StoryEngine.Safe ? "  -  safe booking" : "";
        lines.Add($"Venue: {Launcher.VenueName(venue)} ({SizeName(st.Size ?? s.Size)}){offer}  -  {StoryEngine.RegionFans(t, s.Region):N0} fans here");
        bool cleared = TourProgress.IsCleared(t, s, min);
        lines.Add(cleared ? C(Green, $"Cleared with {Stars(st.Stars)}.") : $"{st.Results.Count}/{st.Setlist.Count} songs played. Clear it with {min}+ stars on every song (bonus songs are optional).");
        if (battle)
        {
            int rating = StoryEngine.ShowRating(st), target = StoryEngine.BattleTarget(s);
            string state = st.Battle == "won" ? "WON" : st.Battle == "lost" ? "lost so far - replay songs to turn it around" : "decided when the stop is cleared";
            lines.Add(C(Red, $"Battle: your show rating {rating} vs {E(t.RivalName)}'s {target} ({state})"));
        }
        if (StoryEngine.NextCard(st) != null) lines.Add(C(Gold, "Something happened before the show - decide first."));
        if (!full) return string.Join("\n", lines);

        var active = StoryEngine.ActiveEvents(ctx, st);
        bool anyBooked = StoryEngine.ActiveEventKeys(st).Any();
        lines.Add("");
        lines.Add($"Gig events ({t.Events.Label()}): " + (active.Count == 0 ? C(Grey, anyBooked ? "none tonight (this stop's events are switched off)" : "none tonight") :
            string.Join(", ", active.Select(m => C(Red, E(m.Name)) + (st.Added.Contains(m.Key) ? " (story)" : "")))));
        if (active.Count > 0 && active.Count <= 2) foreach (var m in active) lines.Add(C(Grey, $"  {E(m.Name)}: {E(m.Description)}"));

        var rep = _session.LastReport?.StopId == s.Id ? _session.LastReport : null;
        if (rep != null)
        {
            string line = rep.Failed ? $"Missed the star target: {rep.FansDelta:N0} fans." : rep.FansDelta > 0 ? $"Last song: +{rep.FansDelta:N0} fans." : "Last song: no new fans (beat your best to earn more).";
            if (rep.StopCleared) line += $"  Show cleared! Fee {rep.Fee:N0} + merch {rep.Merch:N0} - crew {rep.Upkeep:N0} = +{rep.MoneyEarned:N0} money.";
            if (rep.Battle == "won") line += $"  Battle WON: {rep.RivalSwing:N0} fans swing your way!";
            else if (rep.Battle == "lost") line += $"  Battle lost ({rep.BattleRating} vs {rep.BattleTarget}). Replay to win it back.";
            lines.Add(C(Green, line));
        }
        if (st.LastReview != null)
        {
            var rv = st.LastReview;
            lines.Add(C(Gold, $"{E(rv.Outlet)}  {rv.Stars}/5") + "\n\"" + E(rv.Text) + "\"");
        }
        else
        {
            var lastCard = st.Cards.LastOrDefault(c => c.Resolved && !string.IsNullOrEmpty(c.Outcome));
            if (lastCard != null) lines.Add(C(Blue, E(lastCard.Outcome)));
        }
        lines.Add(C(Grey, "Your instrument and difficulty are the ones set in the game."));
        return string.Join("\n", lines);
    }

    string BookingText(TourStop s)
    {
        var t = _session.Tour;
        var size = StoryEngine.BookedSize(t, s);
        var lines = new List<string> { $"Venue: {SizeName(size)}" + (size < s.Size && !s.Finale
            ? $"  (planned {SizeName(s.Size)}: needs {StoryEngine.FanThreshold[(int)s.Size]:N0} fans here, you have {StoryEngine.EffectiveFans(t, s.Region):N0})" : "") };
        int playable = _library == null ? 0 : Launcher.Playable(_library).Count;
        lines.Add($"Booking picks {s.SongCount + (StoryEngine.IsHeadline(_session.Plan, s) ? 1 : 0)} songs from your library ({playable} playable) and the night's gig events. Something may happen before the show.");
        if (t.PendingEffects.Count > 0)
            lines.Add(C(Blue, "Waiting for this show: " + string.Join(", ", t.PendingEffects.Select(p => p.Kind == "extra" ? "a bonus song" : p.Kind == "add" ? "an extra gig event" : "one less gig event")) + "."));
        var tip = StoryEngine.Tip(_session.Ctx, s);
        if (tip != null) lines.Add(C(Gold, E(tip)));
        return string.Join("\n", lines);
    }

    // ------------------------------------------------------------------ stop (story cards, booking, setlist)

    void NStop(string key)
    {
        var t = _session.Tour; var plan = _session.Plan;
        var s = plan?.Find(_selectedStop);
        if (t == null || plan == null || s == null) { _ns = NScreen.Tour; NTour(null); return; }
        int min = _session.MinStars;
        _page.Begin(s.City);
        void Default() => NInfo(StopTitle(s), TourHeader(), StopSummary(s, full: true));
        var st = t.Stop(s.Id);
        if (!TourProgress.IsUnlocked(plan, t, s, min)) { }
        else if (st == null || st.Setlist.Count == 0) BookingRows(s, Default);
        else
        {
            var card = StoryEngine.NextCard(st);
            if (card != null) { if (!CardRows(s, st, card)) return; }
            else SetlistRows(s, st, Default);
        }
        _page.Button("back", "Back to the route", NativeBack, Default);
        _page.End(key);
    }

    void BookingRows(TourStop s, Action info)
    {
        var t = _session.Tour;
        if (_library == null)
        {
            _waitLibrary = true;
            _page.Button("wait", "Reading your song library...", null, info, locked: true, lockedPress: () => SetStatus("Still reading your song library..."));
            return;
        }
        var playable = Launcher.Playable(_library);
        void Book(string offer)
        {
            var err = _session.Book(s, playable, offer);
            SetStatus(err ?? $"Booked {s.City}!", err != null);
            ShowNative(NScreen.Stop);
        }
        if (StoryEngine.HasOffer(_session.Ctx, s))
        {
            _page.Button("safe", $"Safe gig: a {SizeName(StoryEngine.BookedSize(t, s, StoryEngine.Safe))}", () => Book(StoryEngine.Safe), () =>
                NInfo(StopTitle(s), TourHeader(), C(Gold, "Two promoters want you.") + $"\nSafe gig: a {SizeName(StoryEngine.BookedSize(t, s, StoryEngine.Safe))}, fewer gig events, a smaller fee.\n\n" + StopSummary(s, full: false)));
            _page.Button("risky", $"Festival slot: open-air {SizeName(s.Size)}", () => Book(StoryEngine.Risky), () =>
                NInfo(StopTitle(s), TourHeader(), C(Gold, "Two promoters want you.") + $"\nFestival slot: open air {SizeName(s.Size)}, more gig events, +60% fee and +40% fans.\n\n" + StopSummary(s, full: false)));
        }
        else _page.Button("book", "Book this show", () => Book(null), info);
    }

    /// <summary>Rows for a story card's choices. False if the card vanished and the screen was rebuilt.</summary>
    bool CardRows(TourStop s, StopState st, CardDraw d)
    {
        var ctx = _session.Ctx;
        var card = StoryEngine.Card(ctx, d.CardId);
        if (card == null)
        {
            // Content removed since the card was drawn: let it pass.
            d.Choice = 0; d.Outcome = ""; _session.Persist();
            ShowNative(NScreen.Stop);
            return false;
        }
        int index = st.Cards.IndexOf(d);
        string kind = d.Kind switch
        {
            CardKinds.Intro => $"Chapter {d.Chapter}: {_session.Story.ChapterName(d.Chapter)}",
            CardKinds.Decision => "A big decision",
            CardKinds.Rival => "The rival",
            CardKinds.Battle => "Battle gig",
            CardKinds.Stranded => "Stranded!",
            _ => "Before the show",
        };
        string title = E(StoryEngine.CardTitle(ctx, s, d));
        string text = E(StoryEngine.CardText(ctx, s, d));
        string footer = C(Grey, $"You have {_session.Tour.Money:N0} money and {StoryEngine.RegionFans(_session.Tour, s.Region):N0} fans here. Decide before the show starts.");
        foreach (var choice in StoryEngine.Choices(ctx, s, d))
        {
            var v = choice;
            var hints = new List<string>();
            if (v.Cost > 0) hints.Add($"-{v.Cost:N0} money");
            if (v.Money > 0) hints.Add($"+{v.Money:N0} money");
            if (v.Fans != 0) hints.Add($"{(v.Fans > 0 ? "+" : "")}{v.Fans:N0} fans");
            if (v.RivalFans != 0) hints.Add($"rival {(v.RivalFans > 0 ? "+" : "")}{v.RivalFans:N0} fans");
            if (v.ExtraSong) hints.Add("bonus song at the next show");
            if (v.ChangesEvents) hints.Add("changes gig events");
            string hint = hints.Count == 0 ? "" : C(v.Enabled ? Blue : Red, string.Join("  -  ", hints));
            if (!v.Enabled && v.Reason != null) hint = C(Red, E(v.Reason)) + (hint.Length > 0 ? "  -  " + hint : "");
            _page.Button("choice:" + v.Index, v.Text, () =>
            {
                var err = _session.Do(c => StoryEngine.Resolve(c, s, index, v.Index));
                SetStatus(err ?? (string.IsNullOrEmpty(d.Outcome) ? "On with the show!" : d.Outcome), err != null);
                ShowNative(NScreen.Stop);
            }, () => NInfo(title, C(Gold, $"{kind}   ({index + 1}/{st.Cards.Count})"),
                           text + "\n\n" + C(Gold, "> ") + E(v.Text) + (hint.Length > 0 ? "\n" + hint : "") + "\n\n" + footer),
               locked: !v.Enabled, lockedPress: () => SetStatus(v.Reason ?? "You can't pick that right now.", true));
        }
        return true;
    }

    void SetlistRows(TourStop s, StopState st, Action info)
    {
        var t = _session.Tour; var ctx = _session.Ctx; int min = _session.MinStars;
        byte venue = byte.TryParse(st.Venue, out var vb) ? vb : Launcher.VenueFor(st.Size ?? s.Size, s.Seed);
        string why = Launcher.CannotLaunch();
        int cost = StoryEngine.RehearsalCost(s);
        for (int i = 0; i < st.Setlist.Count; i++)
        {
            var id = st.Setlist[i];
            _songsById.TryGetValue(id, out var song);
            st.Results.TryGetValue(id, out var res);
            string tag = st.Encore == id ? " [encore]" : st.Bonus.Contains(id) ? " [bonus]" : "";
            if (st.Rehearsed == id) tag += " [rehearsed]";
            string name = song != null ? $"{song.Artist} - {song.Name}" : "(song no longer in your library)";
            string label = $"{(res == null ? "Play" : "Replay")}  {i + 1}. {name}{(res != null ? $"  ({Stars(res.Stars)})" : "")}{tag}";
            string detail = (song != null ? $"{C(Gold, E(song.Name))}\n{E(song.Artist)}{(song.Year > 0 ? $" ({song.Year})" : "")}{(string.IsNullOrEmpty(song.Genre) ? "" : " - " + E(song.Genre))}\n" : "") +
                            (res != null ? (res.Stars >= min ? C(Green, $"Best: {Stars(res.Stars)}, {res.Score:N0} points, {res.Accuracy * 100:F1}%{(res.FullCombo ? ", full combo" : "")}")
                                                             : C(Red, $"Best: {Stars(res.Stars)} - you need {min} to clear the stop.")) : $"Not played yet. You need {min}+ stars.") +
                            (st.Rehearsed == id ? "\n" + C(Blue, "Rehearsed: 4+ stars earns extra fans and a better review.") : "") +
                            (why != null ? "\n" + C(Red, E(why)) : "") + "\n\n" + StopSummary(s, full: true);
            _page.Button("play:" + id, label, () => PlaySong(s, st, id, song, venue), () => NInfo(StopTitle(s), TourHeader(), detail),
                locked: song == null || why != null, lockedPress: () => SetStatus(song == null ? "This song is no longer in your library." : why, true));
            bool canRehearse = st.Rehearsed == null && res == null && !st.Bonus.Contains(id);
            if (canRehearse && song != null)
                _page.Button("reh:" + id, $"Rehearse {song.Name} ({cost:N0} money)", () =>
                {
                    var err = _session.Do(c => StoryEngine.Rehearse(c, s, id));
                    SetStatus(err ?? $"Rehearsed {song.Name}. Get 4+ stars on it for extra fans and a better review.", err != null);
                    ShowNative(NScreen.Stop, "play:" + id);
                }, () => NInfo(StopTitle(s), TourHeader(), $"Pay {cost:N0} money to rehearse {C(Gold, E(song.Name))} before the show: 4+ stars on it earns extra fans and a better review.\nYou have {t.Money:N0} money."),
                locked: t.Money < cost, lockedPress: () => SetStatus($"A rehearsal costs {cost:N0} money; you have {t.Money:N0}.", true));
        }
        var encore = StoryEngine.EncoreOptions(ctx, s, x => _songsById.ContainsKey(x));
        foreach (var e in encore)
        {
            var id = e;
            _page.Button("enc:" + id, "Encore: " + SongTitle(id), () =>
            {
                var err = _session.Do(c => StoryEngine.ChooseEncore(c, s, id, x => _songsById.ContainsKey(x)));
                SetStatus(err ?? $"Encore: {SongTitle(id)}!", err != null);
                ShowNative(NScreen.Stop, "play:" + id);
            }, () => NInfo(StopTitle(s), TourHeader(), C(Gold, "Pick the encore") + " from your best-played songs: a bonus song worth 1.5x fans.\n\n" + StopSummary(s, full: true)));
        }
        _page.Choice("events", "Gig events", EventLabels, (int)t.Events, (old, step) =>
        {
            t.Events = (GigEventMode)ListWindow.Wrap(old + step, EventLabels.Count);
            _session.Persist();
            return (int)t.Events;
        }, info);
    }

    // ------------------------------------------------------------------ crew & travel

    void NShop(string key)
    {
        var t = _session.Tour;
        if (t == null) { _ns = NScreen.Home; NHome(null); return; }
        _page.Begin("Crew & Travel");
        string fans()
        {
            var legs = _session.Plan?.Legs ?? new List<TourLeg>();
            return C(Gold, $"Fans: {t.TotalFans:N0}") + "\n" + string.Join("\n", legs.Select(l => $"{E(l.Region)}: {StoryEngine.RegionFans(t, l.Region):N0}")) +
                   "\n" + C(Red, $"{E(t.RivalName)}: {t.RivalScore:N0} fans");
        }
        string bank = $"Bank: {t.Money:N0} money";
        foreach (var c in Crew.All)
        {
            var crew = c;
            bool have = t.HasCrew(crew.Key);
            _page.Button("crew:" + crew.Key, have ? $"{crew.Name}: on the crew" : $"Hire {crew.Name} ({crew.Cost:N0} money)", () =>
            {
                var err = _session.Do(ctx => StoryEngine.Hire(ctx.State, crew.Key));
                SetStatus(err ?? $"{crew.Name} joins the crew!", err != null);
                ShowNative(NScreen.Shop, "crew:" + crew.Key);
            }, () => NInfo(crew.Name, bank, E(crew.Description) + $"\n\nEach crew member takes {Crew.UpkeepShare * 100:F0}% of every gig fee.\n\n" + fans()),
            locked: have || t.Money < crew.Cost, lockedPress: () => SetStatus(have ? $"{crew.Name} is already on the crew." : $"Hiring costs {crew.Cost:N0} money; you have {t.Money:N0}.", !have));
        }
        if (t.Travel < TravelMode.Plane)
        {
            var next = t.Travel + 1;
            int cost = Travel.Cost(next);
            _page.Button("travel", $"Upgrade to {Travel.Name(next)} ({cost:N0} money)", () =>
            {
                var err = _session.Do(ctx => StoryEngine.Upgrade(ctx.State));
                SetStatus(err ?? $"New wheels: {Travel.Name(t.Travel)}!", err != null);
                ShowNative(NScreen.Shop, "travel");
            }, () => NInfo("Travel", bank, $"Now: {Travel.Name(t.Travel)} - {E(Travel.Description(t.Travel))}\nUpgrade: {C(Gold, Travel.Name(next))} - {E(Travel.Description(next))}\n\n" +
                           C(Grey, "A better ride means fewer road troubles before shows; the plane also stops you getting stranded on a new continent.") + "\n\n" + fans()),
            locked: t.Money < cost, lockedPress: () => SetStatus($"The {Travel.Name(next)} costs {cost:N0} money; you have {t.Money:N0}.", true));
        }
        else _page.Button("travel", $"Travel: {Travel.Name(t.Travel)}", () => { }, () => NInfo("Travel", bank, E(Travel.Description(t.Travel)) + "\n\n" + fans()), locked: true, lockedPress: () => { });
        _page.Button("back", "Back", NativeBack, () => NInfo("Crew & travel", bank, C(Grey, "Rehearsals are booked per song from a stop's setlist.") + "\n\n" + fans()));
        _page.End(key);
    }

    // ------------------------------------------------------------------ tour poster

    void NPoster(string key)
    {
        var t = _session.Tour; var plan = _session.Plan;
        bool live = _posterView == null;
        if (live && (t == null || plan == null)) { _ns = NScreen.Home; NHome(null); return; }
        bool complete = live && _session.IsComplete;
        var p = live ? TourPoster.Build(plan, t, _session.MinStars, complete, DateTime.UtcNow) : _posterView;
        string head = live ? (complete ? $"{E(p.BandName)} CONQUERED THE WORLD" : $"{E(p.BandName)}: the tour so far") : $"{E(p.BandName)} WORLD TOUR {p.StartedUtc.ToLocalTime():yyyy}";
        string stats = $"From {E(_session.World.Get(p.Origin)?.Name ?? p.Origin)}  -  {p.StopsCleared}/{p.StopsTotal} cities  -  {Stars(p.Stars)}  -  {p.Score:N0} points" +
                       (p.Fans > 0 || p.Money > 0 ? $"  -  {p.Fans:N0} fans  -  {p.Money:N0} money" : "") + (live ? "" : p.Completed ? "  -  COMPLETED" : "  -  ended early");
        var body = new List<string>();
        if (p.Route.Count > 0) body.Add(C(Blue, E(string.Join("  >  ", p.Route.Select(r => r.City)))));
        else body.Add(C(Grey, "(This tour was played before tour posters existed.)"));
        var rival = TourPoster.RivalLine(p);
        if (rival != null) body.Add(C(Red, E(rival)));
        if (p.BestPerRegion.Count > 0) body.Add(C(Gold, "Best performance per region") + "\n" + string.Join("\n", p.BestPerRegion.Select(E)));
        if (p.Quotes.Count > 0) body.Add(C(Gold, "Press") + "\n" + string.Join("\n", p.Quotes.Select(q => $"\"{E(q.Text)}\" " + C(Grey, $"- {E(q.Outlet)}, {E(q.City)} {q.Stars}/5"))));
        if (p.Achievements.Count > 0) body.Add(C(Gold, "Achievements: ") + E(string.Join(", ", p.Achievements)));
        void Info() => NInfo(head, stats, string.Join("\n\n", body), PosterMap(p));
        _page.Begin("Tour Poster");
        if (complete)
            _page.Button("finish", "Finish tour", () =>
            {
                _session.EndTour(true);
                var got = _session.NewAchievements;
                SetStatus("Tour complete! The poster is in your history." + (got.Count > 0 ? " New achievements: " + string.Join(", ", got.Select(a => a.Name)) : ""));
                ShowNative(NScreen.Home, "hist");
            }, Info);
        _page.Button("back", "Back", NativeBack, Info);
        _page.End(key);
    }
}
