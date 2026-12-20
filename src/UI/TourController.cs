using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using BackstagePass.WorldTour.Game;
using BackstagePass.WorldTour.Model;
using UnityEngine;

namespace BackstagePass.WorldTour.UI;

/// <summary>
/// The World Tour overlay. IMGUI with GUI.* calls and explicit rects only (GUILayout, Toggle, sliders and scroll
/// views may be stripped from the IL2CPP build). Virtual 1080-unit-high canvas scaled with GUI.matrix.
/// </summary>
internal sealed partial class TourController
{
    enum Screen { Home, NewTour, Band, Tour, Poster, Shop }

    /// <summary>World Tour is on screen (classic overlay or native page).</summary>
    public static bool IsOpen => ClassicOpen || NativeOpen;
    static bool ClassicOpen, NativeOpen;
    public static TourController Instance { get; private set; }

    Screen _screen = Screen.Home;
    Session _session;
    MapView _map;
    string _initError;

    float _scale = 1, W = 1920, H = 1080;
    Texture2D _white;
    GUIStyle _lbl, _lblSmall, _lblBold, _lblTitle, _lblRight, _lblWrap, _lblWrapBig, _lblBanner;
    KeyCode _toggleKey = KeyCode.F6;
    UnityEngine.InputSystem.Key _toggleInputKey = UnityEngine.InputSystem.Key.F6;
    readonly Stopwatch _time = Stopwatch.StartNew();
    double Now => _time.Elapsed.TotalSeconds;
    double _lastToggle = -10;
    string _lastGuiError;
    UnityEngine.EventSystems.EventSystem _disabledEventSystem;

    // new tour
    int _hover = -1, _pickedCountry = -1;
    string _bandName = "The Backstage Band";
    readonly HashSet<BandInstrument> _lineup = new() { BandInstrument.Guitar };
    readonly Dictionary<BandInstrument, int> _charPick = new();
    List<CharacterOption> _owned;
    bool _bandForNewTour;
    GigEventMode _newEvents = GigEventMode.All;

    // tour
    string _selectedStop;
    int _legTop;
    bool _confirmAbandon;
    double _confirmUntil;
    List<TourSong> _library;
    Dictionary<string, TourSong> _songsById = new();
    TourSummary _posterView;    // a history entry shown on the poster screen (null = the current tour)

    // status
    string _status = "";
    double _statusTime;
    bool _statusError;

    public TourController()
    {
        Instance = this;
        Native.PlayEntry.Open = () => { if (!IsOpen) Open(); };
        InitNative();
        Native.PlayEntry.Description = PreviewDescription;
        Native.PlayEntry.PreviewMap = PreviewMap;
        if (Enum.TryParse<KeyCode>(Plugin.Hotkey.Value, true, out var k)) _toggleKey = k;
        else Plugin.L.LogWarning($"Unknown Hotkey '{Plugin.Hotkey.Value}', using F6");
        if (!Enum.TryParse(_toggleKey.ToString(), true, out _toggleInputKey)) _toggleInputKey = UnityEngine.InputSystem.Key.None;
        try
        {
            var world = WorldData.LoadEmbedded();
            _session = new Session(world);
            _session.SongName = SongTitle;
        }
        catch (Exception e) { _initError = "World data failed to load: " + e.Message; Plugin.L.LogError(_initError); }
    }

    // ------------------------------------------------------------------ lifecycle

    void Toggle()
    {
        if (Now - _lastToggle < 0.3) return;
        _lastToggle = Now;
        if (IsOpen) Close(); else Open();
    }

    public void Open()
    {
        if (IsOpen) return;
        if (Gig.Active) { SetStatus("A World Tour song is in progress."); return; }
        if (!Launcher.InMenu) { Plugin.L.LogInfo("World Tour opens from the menus only"); return; }
        if (TryOpenNative(NScreen.Home)) return;
        OpenClassic();
    }

    void OpenClassic()
    {
        if (ClassicOpen) return;
        ClassicOpen = true;
        InputBlock.OverlayOpen = true;
        try
        {
            var es = UnityEngine.EventSystems.EventSystem.current;
            if (es != null && es.enabled) { es.enabled = false; _disabledEventSystem = es; }
        }
        catch (Exception e) { Plugin.L.LogWarning("Could not disable EventSystem: " + e.Message); }
        _screen = _session?.Tour != null ? Screen.Tour : Screen.Home;
        if (_session?.LoadProblem != null) SetStatus("Your previous World Tour save could not be read: " + _session.LoadProblem, true);
        Launcher.LibraryIfReady();   // start the scan early
    }

    public void Close()
    {
        if (NativeOpen) CloseNative();
        if (ClassicOpen) CloseClassic();
    }

    void CloseClassic()
    {
        ClassicOpen = false;
        InputBlock.OverlayOpen = _prompt != null;
        try { if (_disabledEventSystem != null) _disabledEventSystem.enabled = true; } catch { }
        _disabledEventSystem = null;
        try { GUIUtility.keyboardControl = 0; } catch { }
    }

    bool TogglePressedInputSystem()
    {
        var kb = UnityEngine.InputSystem.Keyboard.current;
        if (kb == null || _toggleInputKey == UnityEngine.InputSystem.Key.None) return false;
        return kb[_toggleInputKey].wasPressedThisFrame;
    }

    bool _inputSystemFailed;
    double _nextHub;

    public void Update()
    {
        try
        {
            if (Now >= _nextHub) { _nextHub = Now + 3; ModHubBridge.TryRegister(Open, () => Launcher.InMenu && !Gig.Active); }
            Native.NativeKit.RunPosted();
            Native.PlayEntry.Update();
            UpdateNative();
            if (!_inputSystemFailed)
            {
                try { if (TogglePressedInputSystem() && (IsOpen || Launcher.InMenu)) Toggle(); }
                catch (Exception e) { _inputSystemFailed = true; Plugin.L.LogWarning("Input System toggle unavailable: " + e.Message); }
            }
            TrackGig();
            GigEffects.Update();
            if (_library == null && IsOpen)
            {
                var lib = Launcher.LibraryIfReady();
                if (lib != null) { _library = lib; _songsById = lib.GroupBy(s => s.Id).ToDictionary(g => g.Key, g => g.First()); }
            }
        }
        catch (Exception e) { LogOnce("Update: " + e); }
    }

    void TrackGig()
    {
        var gig = Gig.Current;
        if (gig == null) return;
        var scene = Launcher.CurrentScene;
        if (scene != null && scene != RebirthClient.Common.Loading.SceneIndex.Menu) gig.LeftMenu = true;
        bool timedOut = !gig.LeftMenu && (DateTime.UtcNow - gig.LaunchedUtc).TotalSeconds > 90;
        if (!(gig.LeftMenu && Launcher.InMenu) && !timedOut) return;

        // Back in the menus: the gig is over.
        Gig.Current = null;
        GigEffects.Restore();
        BandOverride.Disarm();
        if (timedOut) { _page?.Freeze(false); SetStatus("The tour song did not start.", true); return; }
        if (gig.Result != null)
        {
            _session?.RecordResult(gig);
            var r = gig.Result;
            var rep = _session.LastReport;
            string story = rep == null ? "" : rep.FansDelta > 0 ? $"  +{rep.FansDelta:N0} fans." : rep.FansDelta < 0 ? $"  {rep.FansDelta:N0} fans." : "";
            if (rep?.StopCleared == true) story += $"  Show cleared: +{rep.MoneyEarned:N0} money.";
            SetStatus($"{gig.SongName}: {r.Score:N0} points, {r.Stars} stars, {r.Accuracy * 100:F1}% accuracy" +
                      (r.Stars < _session.MinStars && rep?.Failed != false ? $" - you need {_session.MinStars} stars to clear the stop." : "") + story);
        }
        else SetStatus($"{gig.SongName}: no result (song quit before the end).");
        Gig.RaiseFinished(gig);
        if (Plugin.ReopenAfterGig.Value)
        {
            _selectedStop = gig.StopId;
            _posterView = null;
            bool complete = _session?.IsComplete == true;
            if (UseNative) { RequestNative(complete ? NScreen.Poster : NScreen.Stop); return; }
            Open();
            if (complete) _screen = Screen.Poster;
        }
    }

    // ------------------------------------------------------------------ Play menu preview card

    string PreviewDescription()
    {
        if (_session == null) return "Take your band on a world tour with your own songs.";
        var t = _session.Tour;
        if (t != null && _session.Plan != null)
        {
            int cleared = _session.Plan.AllStops.Count(s => TourProgress.IsCleared(t, s, _session.MinStars));
            return $"{t.BandName} is on the road: {cleared}/{_session.Plan.StopCount} stops cleared, {t.TotalFans:N0} fans, {t.Money:N0} money.\n\n" +
                   "Pick up where you left off, or plan a new tour.";
        }
        return "Take your band around the world with your own songs. Pick a home country, play setlists city by city, " +
               "win fans and money, hire a crew and outplay a rival band.\n\nOffline: your game progress is never changed.";
    }

    Texture2D PreviewMap()
    {
        if (_session == null) return null;
        _map ??= new MapView(_session.World);
        var t = _session.Tour;
        int origin = t == null ? -1 : _session.World.Get(t.Origin)?.Index ?? -1;
        return _map.Texture(-1, -1, origin, t == null ? null : VisitedCountries());
    }

    // ------------------------------------------------------------------ GUI

    public void OnGUI()
    {
        try
        {
            var e = Event.current;
            if (e == null) return;
            if (e.type == EventType.KeyDown && e.keyCode == _toggleKey && _toggleKey != KeyCode.None && (IsOpen || Launcher.InMenu)) { Toggle(); e.Use(); return; }

            EnsureResources();
            _scale = Math.Max(0.5f, UnityEngine.Screen.height / 1080f * Math.Clamp(Plugin.UiScale.Value, 0.5f, 3f));
            W = UnityEngine.Screen.width / _scale; H = UnityEngine.Screen.height / _scale;
            GUI.matrix = Matrix4x4.Scale(new Vector3(_scale, _scale, 1));

            if (!ClassicOpen) { DrawPrompt(e); DrawGigBanner(); return; }
            if (e.type == EventType.KeyDown && e.keyCode == KeyCode.Escape) { Back(); e.Use(); }

            Fill(new Rect(0, 0, W, H), new Color(0.03f, 0.04f, 0.07f, 0.95f));
            Text(new Rect(32, 16, 900, 44), "WORLD TOUR", _lblTitle, new Color(1f, 0.78f, 0.3f));
            if (Button(new Rect(W - 140, 18, 110, 36), "Close")) { Close(); return; }

            if (_initError != null) Text(new Rect(32, 80, W - 64, 30), _initError, _lbl, new Color(1, 0.5f, 0.4f));
            else switch (_screen)
            {
                case Screen.Home: DrawHome(); break;
                case Screen.NewTour: DrawNewTour(e); break;
                case Screen.Band: DrawBand(); break;
                case Screen.Tour: DrawTour(e); break;
                case Screen.Poster: DrawPoster(); break;
                case Screen.Shop: DrawShop(); break;
            }
            DrawStatus();
            if (e.type == EventType.KeyDown || e.type == EventType.MouseDown || e.type == EventType.ScrollWheel) e.Use();
        }
        catch (Exception ex) { LogOnce("OnGUI: " + ex); }
        finally { try { GUI.matrix = Matrix4x4.identity; GUI.color = Color.white; GUI.enabled = true; } catch { } }
    }

    void Back()
    {
        switch (_screen)
        {
            case Screen.NewTour: _screen = Screen.Home; break;
            case Screen.Band: _screen = _bandForNewTour ? Screen.NewTour : Screen.Tour; break;
            case Screen.Poster: _screen = _posterView == null && _session.Tour != null ? Screen.Tour : Screen.Home; _posterView = null; break;
            case Screen.Shop: _screen = Screen.Tour; break;
            default: Close(); break;
        }
    }

    // ---------------------------------------------------------------- home

    void DrawHome()
    {
        float x = 64, y = 100;
        var t = _session.Tour;
        Text(new Rect(x, y, 1400, 30), "Take your band around the world. Start at home, play setlists city by city, win fans, hire a crew and outplay your rival.", _lbl, new Color(0.8f, 0.85f, 0.9f));
        y += 60;
        if (t != null && _session.Plan != null)
        {
            var cleared = _session.Plan.AllStops.Count(s => TourProgress.IsCleared(t, s, _session.MinStars));
            Text(new Rect(x, y, 1300, 30), $"{t.BandName} - from {_session.World.Get(t.Origin)?.Name}: {cleared}/{_session.Plan.StopCount} stops cleared, {t.TotalStars} stars, " +
                 $"{t.TotalFans:N0} fans, {t.Money:N0} money", _lblBold);
            y += 44;
            if (Button(new Rect(x, y, 260, 48), "Continue tour")) _screen = Screen.Tour;
            if (Button(new Rect(x + 280, y, 260, 48), "Start a new tour")) BeginNewTour();
            y += 70;
        }
        else
        {
            if (Button(new Rect(x, y, 300, 54), "Start a new World Tour")) BeginNewTour();
            y += 80;
        }
        Text(new Rect(x, y, 600, 30), "Past tours (click one for its poster)", _lblBold);
        y += 36;
        if (_session.Save.History.Count == 0) Text(new Rect(x, y, 600, 26), "None yet.", _lblSmall, Color.gray);
        foreach (var h in _session.Save.History.AsEnumerable().Reverse().Take(10))
        {
            string fans = h.Fans > 0 ? $", {h.Fans:N0} fans" : "";
            if (Button(new Rect(x, y, 1100, 28), $"{h.EndedUtc.ToLocalTime():yyyy-MM-dd}  {h.BandName} from {_session.World.Get(h.Origin)?.Name ?? h.Origin}: " +
                 $"{(h.Completed ? "COMPLETED" : "ended")} - {h.StopsCleared}/{h.StopsTotal} stops, {h.Stars} stars{fans}"))
            { _posterView = h; _screen = Screen.Poster; }
            y += 32;
        }

        // World Tour's own achievements (kept in its save only).
        float ax = Math.Max(x + 1140, W - 560), ay = 220;
        Text(new Rect(ax, ay, 520, 30), $"World Tour achievements ({_session.Save.Achievements.Count}/{TourPoster.Achievements.Count})", _lblBold);
        ay += 34;
        foreach (var def in TourPoster.Achievements)
        {
            var got = _session.Save.Achievements.FirstOrDefault(a => a.Id == def.Id);
            Text(new Rect(ax, ay, 520, 24), (got != null ? "[x] " : "[ ] ") + def.Name, _lbl, got != null ? new Color(1f, 0.8f, 0.3f) : Color.gray);
            Text(new Rect(ax + 30, ay + 22, 490, 20), def.Text, _lblSmall, Color.gray);
            ay += 48;
        }

        y = H - 120;
        Text(new Rect(x, y, W - 128, 50), "World Tour keeps its own progress file and plays your custom songs offline: tour songs never count towards the game's XP, " +
             "scores, unlocks or leaderboards, and nothing is sent online while one plays. Fans, money, crew and achievements exist only in World Tour.", _lblWrap, new Color(0.6f, 0.65f, 0.7f));
    }

    void BeginNewTour()
    {
        _pickedCountry = -1;
        _screen = Screen.NewTour;
        if (_session.Tour != null) SetStatus("Starting a new tour will end the current one (it goes into your history).");
    }

    // ---------------------------------------------------------------- new tour (world map)

    Rect MapRect(float x, float y, float maxW, float maxH)
    {
        float w = maxW, h = w * MapView.TexH / MapView.TexW;
        if (h > maxH) { h = maxH; w = h * MapView.TexW / MapView.TexH; }
        return new Rect(x, y, w, h);
    }

    void DrawNewTour(Event e)
    {
        _map ??= new MapView(_session.World);
        var r = MapRect(32, 80, W - 520, H - 170);
        _hover = _map.HitTest(r, e.mousePosition);
        if (e.type == EventType.MouseDown && e.button == 0 && _hover >= 0) { _pickedCountry = _hover; }
        GUI.DrawTexture(r, _map.Texture(_hover, _pickedCountry, -1, null));
        if (_hover >= 0)
        {
            var c = _session.World.Countries[_hover];
            var m = e.mousePosition;
            Fill(new Rect(m.x + 14, m.y + 8, 300, 46), new Color(0, 0, 0, 0.8f));
            Text(new Rect(m.x + 22, m.y + 10, 290, 22), c.Name, _lblBold);
            Text(new Rect(m.x + 22, m.y + 30, 290, 20), c.Region, _lblSmall, Color.gray);
        }
        Text(new Rect(r.x, r.yMax + 6, r.width, 24), "Click your band's home country. The tour starts there and spreads out region by region. Map: Natural Earth (public domain).", _lblSmall, Color.gray);

        float px = W - 470, py = 80, pw = 440;
        Fill(new Rect(px - 12, py - 8, pw + 24, H - 150), new Color(1, 1, 1, 0.04f));
        Text(new Rect(px, py, pw, 30), "Home country", _lblBold); py += 32;
        if (_pickedCountry >= 0)
        {
            var c = _session.World.Countries[_pickedCountry];
            var home = _session.World.CitiesOf(c.Code).FirstOrDefault();
            Text(new Rect(px, py, pw, 28), c.Name, _lbl, new Color(1f, 0.8f, 0.3f)); py += 28;
            Text(new Rect(px, py, pw, 24), home != null ? $"Hometown show: {home.Name}" : "No city on file - the tour opens nearby.", _lblSmall, Color.gray); py += 24;
            Text(new Rect(px, py, pw, 24), c.Region, _lblSmall, Color.gray); py += 34;
        }
        else { Text(new Rect(px, py, pw, 28), "(none - click the map)", _lbl, Color.gray); py += 62; }

        Text(new Rect(px, py, pw, 28), "Band name", _lblBold); py += 30;
        _bandName = GUI.TextField(new Rect(px, py, pw, 32), _bandName ?? "", 40); py += 46;

        Text(new Rect(px, py, pw, 28), "Line-up", _lblBold); py += 30;
        foreach (BandInstrument i in Enum.GetValues(typeof(BandInstrument)))
        {
            bool on = _lineup.Contains(i);
            if (Button(new Rect(px, py, pw, 34), (on ? "[x] " : "[ ] ") + InstrumentName(i), on))
            {
                if (on) _lineup.Remove(i); else _lineup.Add(i);
            }
            py += 38;
        }
        Text(new Rect(px, py, pw, 40), "Setlists only use songs with a part for your line-up. Vocals are cosmetic for now (custom songs have no sung parts).", _lblWrap, Color.gray);
        py += 52;
        if (Button(new Rect(px, py, pw, 38), "Gig events: " + _newEvents.Label())) _newEvents = _newEvents.Next();
        py += 46;
        bool ready = _pickedCountry >= 0 && _lineup.Any(i => i != BandInstrument.Vocals);
        if (Button(new Rect(px, py, pw, 46), "Next: choose the band's characters", false, ready))
        {
            _owned = Cosmetics.Owned();
            _bandForNewTour = true;
            _screen = Screen.Band;
        }
    }

    // ---------------------------------------------------------------- band (characters)

    void DrawBand()
    {
        _owned ??= Cosmetics.Owned();
        float x = 64, y = 100;
        Text(new Rect(x, y, 1400, 30), "Pick a character for each band member. Only characters you own or have unlocked in the game are listed.", _lbl, new Color(0.8f, 0.85f, 0.9f));
        y += 34;
        Text(new Rect(x, y, 1400, 26), "During tour songs each player appears as the character for the instrument they play. Your saved profile is not changed.", _lblSmall, Color.gray);
        y += 50;
        var lineup = _bandForNewTour ? _lineup.OrderBy(i => i).ToList() : _session.Tour.Instruments.OrderBy(i => i).ToList();
        if (_bandForNewTour && !lineup.Contains(BandInstrument.Vocals)) { }
        if (_owned.Count == 0) { Text(new Rect(x, y, 900, 28), "Characters aren't available right now - the game's defaults will be used.", _lbl, Color.gray); y += 40; }
        foreach (var inst in lineup)
        {
            if (!_charPick.ContainsKey(inst))
            {
                string current = _bandForNewTour ? null : _session.Tour.Band.TryGetValue(inst, out var bm) ? bm.CosmeticId : null;
                _charPick[inst] = current == null ? -1 : _owned.FindIndex(o => o.Id == current);
            }
            int idx = _charPick[inst];
            Text(new Rect(x, y + 6, 200, 30), InstrumentName(inst), _lblBold);
            if (Button(new Rect(x + 210, y, 50, 40), "<", false, _owned.Count > 0)) _charPick[inst] = idx <= -1 ? _owned.Count - 1 : idx - 1;
            Fill(new Rect(x + 270, y, 460, 40), new Color(1, 1, 1, 0.06f));
            Text(new Rect(x + 282, y + 6, 440, 30), idx < 0 || idx >= _owned.Count ? "Game default (your profile's character)" : _owned[idx].Name, _lbl);
            if (Button(new Rect(x + 740, y, 50, 40), ">", false, _owned.Count > 0)) _charPick[inst] = idx >= _owned.Count - 1 ? -1 : idx + 1;
            y += 52;
        }
        y += 20;
        if (_bandForNewTour)
        {
            if (Button(new Rect(x, y, 300, 50), "Start the tour!")) StartTour(lineup);
            if (Button(new Rect(x + 320, y, 200, 50), "Back")) _screen = Screen.NewTour;
        }
        else
        {
            if (Button(new Rect(x, y, 240, 50), "Save band"))
            {
                _session.Tour.Band = BandFromPicks(lineup);
                _session.Persist();
                _screen = Screen.Tour;
                SetStatus("Band saved.");
            }
            if (Button(new Rect(x + 260, y, 200, 50), "Back")) { _charPick.Clear(); _screen = Screen.Tour; }
        }
    }

    Dictionary<BandInstrument, BandMember> BandFromPicks(List<BandInstrument> lineup)
    {
        var d = new Dictionary<BandInstrument, BandMember>();
        foreach (var i in lineup)
            if (_charPick.TryGetValue(i, out var idx) && idx >= 0 && idx < _owned.Count)
                d[i] = new BandMember { CosmeticId = _owned[idx].Id, DisplayName = _owned[idx].Name };
        return d;
    }

    void StartTour(List<BandInstrument> lineup)
    {
        var c = _session.World.Countries[_pickedCountry];
        _session.StartTour(c.Code, _bandName, lineup, BandFromPicks(lineup), _newEvents);
        _charPick.Clear();
        _selectedStop = _session.Plan?.AllStops.FirstOrDefault()?.Id;
        _legTop = 0;
        _screen = Screen.Tour;
        SetStatus($"{_session.Tour.BandName} hits the road from {c.Name}!");
    }

    // ---------------------------------------------------------------- tour

    void DrawTour(Event e)
    {
        var t = _session.Tour; var plan = _session.Plan;
        if (t == null || plan == null) { _screen = Screen.Home; return; }
        _map ??= new MapView(_session.World);
        int min = _session.MinStars;
        var origin = _session.World.Get(t.Origin);
        var stops = plan.AllStops.ToList();
        _selectedStop ??= TourProgress.NextStop(plan, t, min)?.Id ?? stops.LastOrDefault()?.Id;
        var sel = plan.Find(_selectedStop) ?? stops.FirstOrDefault();

        Text(new Rect(260, 22, 1500, 34), $"{t.BandName}  -  {plan.AllStops.Count(s => TourProgress.IsCleared(t, s, min))}/{plan.StopCount} stops  -  {t.TotalStars} stars  -  " +
             $"{t.Money:N0} money  -  {t.TotalFans:N0} fans  -  rival: {t.RivalName} ({t.RivalScore:N0} fans)", _lblBold);

        // Map with the route.
        var r = MapRect(24, 72, W * 0.56f, H - 150);
        var visited = new HashSet<int>(stops.Where(s => TourProgress.IsCleared(t, s, min)).Select(s => _session.World.Get(s.CountryCode)?.Index ?? -1));
        if (_visitedKey != string.Join(",", visited.OrderBy(i => i))) { _visitedKey = string.Join(",", visited.OrderBy(i => i)); _visitedSet = visited; }
        int selCountry = sel == null ? -1 : _session.World.Get(sel.CountryCode)?.Index ?? -1;
        GUI.DrawTexture(r, _map.Texture(-1, selCountry, origin?.Index ?? -1, _visitedSet));
        DrawRoute(r, stops.Select(s => (s.Lon, s.Lat, TourProgress.IsCleared(t, s, min) || TourProgress.IsUnlocked(plan, t, s, min))).ToList());
        foreach (var s in stops)
        {
            var p = _map.ToScreen(r, s.Lon, s.Lat);
            bool cleared = TourProgress.IsCleared(t, s, min), open = TourProgress.IsUnlocked(plan, t, s, min);
            var col = cleared ? new Color(0.4f, 1f, 0.5f) : open ? new Color(1f, 0.8f, 0.3f) : new Color(0.55f, 0.55f, 0.6f);
            float d = s.Id == sel?.Id ? 14 : 9;
            var pr = new Rect(p.x - d / 2, p.y - d / 2, d, d);
            Fill(pr, col);
            if (e.type == EventType.MouseDown && new Rect(pr.x - 6, pr.y - 6, pr.width + 12, pr.height + 12).Contains(e.mousePosition)) { _selectedStop = s.Id; e.Use(); }
        }
        if (sel != null) { var p = _map.ToScreen(r, sel.Lon, sel.Lat); Text(new Rect(p.x + 10, p.y - 12, 260, 24), sel.City, _lblBold, Color.white); }

        // Leg / stop list under the map.
        float ly = r.yMax + 12, lx = 24, lw = r.width;
        int perPage = Math.Max(1, (int)((H - 60 - ly) / 30));
        var rows = new List<(TourLeg leg, TourStop stop)>();
        foreach (var leg in plan.Legs) { rows.Add((leg, null)); foreach (var s in leg.Stops) rows.Add((leg, s)); }
        _legTop = Math.Clamp(_legTop, 0, Math.Max(0, rows.Count - perPage));
        for (int i = _legTop; i < Math.Min(rows.Count, _legTop + perPage); i++)
        {
            var (leg, s) = rows[i];
            var rr = new Rect(lx, ly, lw - 70, 28);
            if (s == null)
            {
                bool open = TourProgress.IsLegUnlocked(plan, t, leg, min);
                int ch = StoryEngine.Chapter(leg.Index, plan.Legs.Count);
                Text(rr, $"Leg {leg.Index + 1}: {leg.Region}  -  {_session.Story.ChapterName(ch)}  -  {StoryEngine.RegionFans(t, leg.Region):N0} fans{(open ? "" : "  (locked)")}", _lblBold, open ? new Color(1f, 0.8f, 0.3f) : Color.gray);
            }
            else
            {
                var st = t.Stop(s.Id);
                bool cleared = TourProgress.IsCleared(t, s, min), open = TourProgress.IsUnlocked(plan, t, s, min);
                string tag = cleared ? $"cleared, {st.Stars} stars" : open ? (st == null ? "open" : $"{st.Results.Count}/{st.Setlist.Count} played") : "locked";
                string role = s.Finale ? "  (FINALE)" : StoryEngine.IsHeadline(plan, s) ? "  (headline)" : StoryEngine.IsBattle(plan, s) ? "  (battle)" : "";
                if (Button(rr, $"   {s.City}, {s.CountryName}  -  {tag}{role}", s.Id == sel?.Id)) _selectedStop = s.Id;
            }
            ly += 30;
        }
        if (Button(new Rect(lw - 30, r.yMax + 12, 50, 28), "^", false, _legTop > 0)) _legTop = Math.Max(0, _legTop - perPage);
        if (Button(new Rect(lw - 30, r.yMax + 44, 50, 28), "v", false, _legTop + perPage < rows.Count)) _legTop += perPage;
        if (e.type == EventType.ScrollWheel && new Rect(lx, r.yMax, lw, H - r.yMax).Contains(e.mousePosition)) _legTop += e.delta.y > 0 ? 2 : -2;

        // Stop details.
        float px = r.xMax + 32, py = 72, pw = W - px - 32;
        Fill(new Rect(px - 12, py - 8, pw + 24, H - 130), new Color(1, 1, 1, 0.04f));
        if (sel != null) DrawStop(sel, px, py, pw);

        // Footer buttons.
        float by = H - 100;
        if (Button(new Rect(px, by, 100, 40), "Band")) { _owned = Cosmetics.Owned(); _charPick.Clear(); _bandForNewTour = false; _screen = Screen.Band; }
        if (Button(new Rect(px + 108, by, 160, 40), "Crew & travel")) _screen = Screen.Shop;
        if (Button(new Rect(px + 276, by, 130, 40), "Tour poster")) { _posterView = null; _screen = Screen.Poster; }
        if (Button(new Rect(px + 414, by, 90, 40), "Home")) _screen = Screen.Home;
        bool confirming = _confirmAbandon && Now < _confirmUntil;
        if (Button(new Rect(px + 512, by, Math.Max(150, pw - 512), 40), confirming ? "Really abandon?" : "Abandon tour"))
        {
            if (confirming) { _session.EndTour(false); _confirmAbandon = false; _screen = Screen.Home; SetStatus("Tour abandoned (kept in your history)."); }
            else { _confirmAbandon = true; _confirmUntil = Now + 4; }
        }
    }

    string _visitedKey;
    HashSet<int> _visitedSet = new();

    void DrawRoute(Rect r, List<(double lon, double lat, bool done)> pts)
    {
        for (int i = 1; i < pts.Count; i++)
        {
            var a = _map.ToScreen(r, pts[i - 1].lon, pts[i - 1].lat); var b = _map.ToScreen(r, pts[i].lon, pts[i].lat);
            if (Math.Abs(a.x - b.x) > r.width / 2) continue;   // don't draw across the date line
            int n = (int)Math.Max(2, Vector2.Distance(a, b) / 7);
            for (int k = 1; k < n; k++) Fill(new Rect(Mathf.Lerp(a.x, b.x, k / (float)n) - 1, Mathf.Lerp(a.y, b.y, k / (float)n) - 1, 3, 3), pts[i].done ? new Color(1f, 0.8f, 0.3f, 0.9f) : new Color(1, 1, 1, 0.3f));
        }
    }

    static string SizeName(VenueSize v) => v switch { VenueSize.Club => "club", VenueSize.Theater => "theater", VenueSize.Arena => "arena", _ => "stadium" };

    /// <summary>Rough height of wrapped text (avoids GUIStyle.CalcHeight, which may be stripped).</summary>
    float WrapHeight(string text, float width, int fontSize = 15)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        float perLine = Math.Max(10, width / (fontSize * 0.5f));
        int lines = text.Split('\n').Sum(l => Math.Max(1, (int)Math.Ceiling(l.Length / perLine)));
        return lines * (fontSize + 5) + 4;
    }

    float Wrap(float x, float y, float w, string text, Color? c = null, GUIStyle st = null)
    {
        float h = WrapHeight(text, w, (st ?? _lblWrap).fontSize);
        Text(new Rect(x, y, w, h), text, st ?? _lblWrap, c);
        return h;
    }

    void DrawStop(TourStop s, float x, float y, float w)
    {
        var t = _session.Tour; int min = _session.MinStars; var plan = _session.Plan; var ctx = _session.Ctx;
        bool open = TourProgress.IsUnlocked(plan, t, s, min);
        float bottom = H - 112;
        Text(new Rect(x, y, w, 34), s.City + (s.Finale ? "  -  TOUR FINALE" : ""), _lblTitle, Color.white); y += 40;
        Text(new Rect(x, y, w, 24), $"{s.CountryName}  -  {s.Region}  -  {s.DistanceKm:N0} km from home", _lblSmall, Color.gray); y += 24;
        Text(new Rect(x, y, w, 24), $"Difficulty {new string('*', 1 + (int)(s.Tier * 4.99))}  -  {s.SongCount} songs  -  planned venue: {SizeName(s.Size)}", _lblSmall, Color.gray); y += 26;
        int chapter = StoryEngine.ChapterOf(plan, s);
        var tags = new List<string> { $"Chapter {chapter}: {_session.Story.ChapterName(chapter)}" };
        if (StoryEngine.IsHeadline(plan, s)) tags.Add(s.Finale ? "finale headline show" : "headline show (+1 song, pick an encore)");
        bool battle = StoryEngine.IsBattle(plan, s);
        if (battle) tags.Add("BATTLE GIG vs " + t.RivalName);
        Text(new Rect(x, y, w, 24), string.Join("  -  ", tags), _lblSmall, new Color(1f, 0.8f, 0.3f)); y += 30;
        if (!open) { Text(new Rect(x, y, w, 60), $"Locked. Clear the previous stop (at least {min} stars on every song) to book this show.", _lblWrap, Color.gray); return; }

        var st = t.Stop(s.Id);
        if (st == null || st.Setlist.Count == 0) { DrawBooking(s, ctx, x, y, w); return; }

        var card = StoryEngine.NextCard(st);
        if (card != null) { DrawCard(s, st, card, x, y, w); return; }

        byte venue = byte.TryParse(st.Venue, out var v) ? v : Launcher.VenueFor(st.Size ?? s.Size, s.Seed);
        string offer = st.Offer == StoryEngine.Risky ? "  -  festival slot" : st.Offer == StoryEngine.Safe ? "  -  safe booking" : "";
        Text(new Rect(x, y, w, 26), $"Venue: {Launcher.VenueName(venue)} ({SizeName(st.Size ?? s.Size)}){offer}  -  {StoryEngine.RegionFans(t, s.Region):N0} fans here  -  {t.Money:N0} money", _lbl); y += 28;
        if (battle)
        {
            int rating = StoryEngine.ShowRating(st), target = StoryEngine.BattleTarget(s);
            string state = st.Battle == "won" ? "WON" : st.Battle == "lost" ? "lost so far - replay songs to turn it around" : "decided when the stop is cleared";
            Text(new Rect(x, y, w, 24), $"Battle: your show rating {rating} vs {t.RivalName}'s {target}  ({state})", _lblSmall, new Color(1f, 0.6f, 0.5f)); y += 26;
        }
        Text(new Rect(x, y, w, 26), "Setlist", _lblBold); y += 28;
        string why = Launcher.CannotLaunch();
        int rehearseCost = StoryEngine.RehearsalCost(s);
        for (int i = 0; i < st.Setlist.Count; i++)
        {
            var id = st.Setlist[i];
            _songsById.TryGetValue(id, out var song);
            st.Results.TryGetValue(id, out var res);
            string tag = st.Encore == id ? "  [ENCORE]" : st.Bonus.Contains(id) ? "  [BONUS]" : "";
            if (st.Rehearsed == id) tag += "  [rehearsed]";
            string title = (song != null ? $"{i + 1}. {song.Artist} - {song.Name}" : $"{i + 1}. (song no longer in your library)") + tag;
            bool canRehearse = st.Rehearsed == null && res == null && !st.Bonus.Contains(id);
            float tw = w - (canRehearse ? 250 : 130);
            Text(new Rect(x, y, tw, 26), title, _lbl, res != null && res.Stars >= min ? new Color(0.5f, 1f, 0.6f) : Color.white);
            if (res != null) Text(new Rect(x + 24, y + 22, tw - 24, 20), $"{new string('*', Math.Min(res.Stars, 7))}  {res.Score:N0} pts  {res.Accuracy * 100:F1}%{(res.FullCombo ? "  FC" : "")}", _lblSmall, new Color(1f, 0.85f, 0.4f));
            if (canRehearse && Button(new Rect(x + w - 240, y, 110, 38), $"Rehearse {rehearseCost:N0}", false, t.Money >= rehearseCost))
            {
                var err = _session.Do(c => StoryEngine.Rehearse(c, s, id));
                SetStatus(err ?? $"Rehearsed {song?.Name ?? "the song"}. Get 4+ stars on it for extra fans and a better review.", err != null);
            }
            if (Button(new Rect(x + w - 120, y, 120, 38), res == null ? "Play" : "Replay", false, song != null && why == null))
                PlaySong(s, st, id, song, venue);
            y += 46;
        }
        if (why != null) { Text(new Rect(x, y, w, 26), why, _lblSmall, new Color(1f, 0.6f, 0.4f)); y += 28; }

        // Encore (headline shows): pick one of the band's best-played songs.
        var encore = StoryEngine.EncoreOptions(ctx, s, id => _songsById.ContainsKey(id));
        if (encore.Count > 0)
        {
            Text(new Rect(x, y, w, 24), "Pick the encore (a bonus song, 1.5x fans):", _lblSmall, new Color(1f, 0.8f, 0.3f)); y += 26;
            float bw = (w - 8 * (encore.Count - 1)) / encore.Count;
            for (int i = 0; i < encore.Count; i++)
            {
                var id = encore[i];
                if (Button(new Rect(x + i * (bw + 8), y, bw, 34), SongTitle(id)))
                {
                    var err = _session.Do(c => StoryEngine.ChooseEncore(c, s, id, x2 => _songsById.ContainsKey(x2)));
                    SetStatus(err ?? $"Encore: {SongTitle(id)}!", err != null);
                }
            }
            y += 42;
        }

        y += 4;
        var mode = t.Events;
        Text(new Rect(x, y + 6, w - 330, 26), "Gig events", _lblBold);
        if (Button(new Rect(x + w - 320, y, 320, 36), mode.Label())) { t.Events = mode.Next(); _session.Persist(); }
        y += 40;
        var active = StoryEngine.ActiveEvents(ctx, st);
        bool anyBooked = StoryEngine.ActiveEventKeys(st).Any();
        if (active.Count == 0) { Text(new Rect(x, y, w, 24), anyBooked ? "None tonight (this stop's events are switched off)." : "None tonight.", _lblSmall, Color.gray); y += 26; }
        foreach (var m in active)
        {
            string src = st.Added.Contains(m.Key) ? ", from a story choice" : "";
            Text(new Rect(x, y, w, 24), $"{m.Name}  ({(m.Kind == ModifierKind.Native ? "game modifier" : "World Tour event")}{src})", _lbl, new Color(1f, 0.6f, 0.5f)); y += 22;
            if (active.Count <= 2) { Text(new Rect(x + 16, y, w - 16, 22), m.Description, _lblSmall, Color.gray); y += 24; } else y += 4;
        }
        y += 6;

        // What happened last: the story report for this stop, the press, or the latest card outcome.
        var rep = _session.LastReport?.StopId == s.Id ? _session.LastReport : null;
        if (rep != null && y < bottom)
        {
            string line = rep.Failed ? $"Missed the star target: {rep.FansDelta:N0} fans." : rep.FansDelta > 0 ? $"Last song: +{rep.FansDelta:N0} fans." : "Last song: no new fans (beat your best to earn more).";
            if (rep.StopCleared) line += $"  Show cleared! Fee {rep.Fee:N0} + merch {rep.Merch:N0} - crew {rep.Upkeep:N0} = +{rep.MoneyEarned:N0} money.";
            if (rep.Battle == "won") line += $"  Battle WON: {rep.RivalSwing:N0} fans swing your way!";
            else if (rep.Battle == "lost") line += $"  Battle lost ({rep.BattleRating} vs {rep.BattleTarget}). Replay to win it back.";
            y += Wrap(x, y, w, line, new Color(0.7f, 1f, 0.7f));
        }
        if (st.LastReview != null && y < bottom)
        {
            var rv = st.LastReview;
            Text(new Rect(x, y, w, 22), $"{rv.Outlet}  {new string('*', rv.Stars)}{new string('-', 5 - rv.Stars)}", _lblSmall, new Color(1f, 0.85f, 0.4f)); y += 22;
            y += Wrap(x, y, w, "\"" + rv.Text + "\"", new Color(0.85f, 0.85f, 0.9f));
        }
        else
        {
            var lastCard = st.Cards.LastOrDefault(c => c.Resolved && !string.IsNullOrEmpty(c.Outcome));
            if (lastCard != null && y < bottom) y += Wrap(x, y, w, lastCard.Outcome, new Color(0.75f, 0.8f, 0.9f));
            if (y < bottom - 40) Text(new Rect(x, y + 4, w, 44), $"Clear the stop with {min}+ stars on every song (bonus songs are optional). Your instrument and difficulty are the ones set in the game.", _lblWrap, Color.gray);
        }
    }

    void DrawBooking(TourStop s, StoryContext ctx, float x, float y, float w)
    {
        var t = _session.Tour;
        if (_library == null) { Text(new Rect(x, y, w, 28), "Reading your song library...", _lbl, Color.gray); return; }
        var playable = Launcher.Playable(_library);
        var size = StoryEngine.BookedSize(t, s);
        string venue = $"Venue: {SizeName(size)}";
        if (size < s.Size && !s.Finale)
            venue += $"  (planned {SizeName(s.Size)}: needs {StoryEngine.FanThreshold[(int)s.Size]:N0} fans here, you have {StoryEngine.EffectiveFans(t, s.Region):N0})";
        Text(new Rect(x, y, w, 26), venue, _lbl); y += 34;
        void DoBook(string offer)
        {
            var err = _session.Book(s, playable, offer);
            SetStatus(err ?? $"Booked {s.City}!", err != null);
        }
        if (StoryEngine.HasOffer(ctx, s))
        {
            Text(new Rect(x, y, w, 26), "Two promoters want you. Pick one:", _lblBold); y += 30;
            if (Button(new Rect(x, y, w, 40), $"Safe gig: a {SizeName(StoryEngine.BookedSize(t, s, StoryEngine.Safe))}, fewer gig events, a smaller fee")) DoBook(StoryEngine.Safe);
            y += 46;
            if (Button(new Rect(x, y, w, 40), $"Festival slot: open air {SizeName(s.Size)}, more gig events, +60% fee and +40% fans")) DoBook(StoryEngine.Risky);
            y += 50;
        }
        else
        {
            if (Button(new Rect(x, y, 260, 44), "Book this show")) DoBook(null);
            y += 52;
        }
        y += Wrap(x, y, w, $"Booking picks {s.SongCount + (StoryEngine.IsHeadline(_session.Plan, s) ? 1 : 0)} songs from your library ({playable.Count} playable) and the night's gig events. " +
                  "Something may happen before the show.", Color.gray) + 10;
        if (t.PendingEffects.Count > 0)
            y += Wrap(x, y, w, "Waiting for this show: " + string.Join(", ", t.PendingEffects.Select(p => p.Kind == "extra" ? "a bonus song" : p.Kind == "add" ? "an extra gig event" : "one less gig event")) + ".", new Color(0.75f, 0.8f, 0.9f)) + 6;
        var tip = StoryEngine.Tip(ctx, s);
        if (tip != null) Wrap(x, y, w, tip, new Color(1f, 0.85f, 0.6f));
    }

    void DrawCard(TourStop s, StopState st, CardDraw d, float x, float y, float w)
    {
        var ctx = _session.Ctx;
        var card = StoryEngine.Card(ctx, d.CardId);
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
        if (card == null)
        {
            // Content removed since the card was drawn: let it pass.
            d.Choice = 0; d.Outcome = ""; _session.Persist();
            return;
        }
        Fill(new Rect(x - 6, y - 4, w + 12, Math.Min(H - 120 - y, 640)), new Color(0.16f, 0.12f, 0.06f, 0.6f));
        Text(new Rect(x, y, w, 22), $"{kind}   ({index + 1}/{st.Cards.Count})", _lblSmall, new Color(1f, 0.8f, 0.3f)); y += 24;
        Text(new Rect(x, y, w, 34), StoryEngine.CardTitle(ctx, s, d), _lblTitle, Color.white); y += 40;
        y += Wrap(x, y, w, StoryEngine.CardText(ctx, s, d), Color.white, _lblWrapBig) + 12;
        foreach (var v in StoryEngine.Choices(ctx, s, d))
        {
            if (Button(new Rect(x, y, w, 42), v.Text, false, v.Enabled))
            {
                var err = _session.Do(c => StoryEngine.Resolve(c, s, index, v.Index));
                SetStatus(err ?? (string.IsNullOrEmpty(d.Outcome) ? "On with the show!" : d.Outcome), err != null);
            }
            y += 44;
            var hints = new List<string>();
            if (v.Cost > 0) hints.Add($"-{v.Cost:N0} money");
            if (v.Money > 0) hints.Add($"+{v.Money:N0} money");
            if (v.Fans != 0) hints.Add($"{(v.Fans > 0 ? "+" : "")}{v.Fans:N0} fans");
            if (v.RivalFans != 0) hints.Add($"rival {(v.RivalFans > 0 ? "+" : "")}{v.RivalFans:N0} fans");
            if (v.ExtraSong) hints.Add("bonus song at the next show");
            if (v.ChangesEvents) hints.Add("changes gig events");
            if (!v.Enabled && v.Reason != null) hints.Insert(0, v.Reason);
            if (hints.Count > 0) { Text(new Rect(x + 12, y, w - 12, 20), string.Join("  -  ", hints), _lblSmall, v.Enabled ? new Color(0.7f, 0.85f, 1f) : new Color(1f, 0.55f, 0.45f)); y += 22; }
            y += 6;
        }
        y += 6;
        Text(new Rect(x, y, w, 22), $"You have {_session.Tour.Money:N0} money and {StoryEngine.RegionFans(_session.Tour, s.Region):N0} fans here. Decide before the show starts.", _lblSmall, Color.gray);
    }

    void PlaySong(TourStop s, StopState st, string id, TourSong song, byte venue)
    {
        var gig = new Gig { StopId = s.Id, SongId = id, SongName = song.ToString() };
        // Booked + story-added - removed events, always filtered by the tour's gig-events option.
        if (Plugin.EnableModifiers.Value) gig.Modifiers.AddRange(StoryEngine.ActiveEvents(_session.Ctx, st));
        foreach (var kv in _session.Tour.Band) if (kv.Value?.CosmeticId != null) gig.Characters[kv.Key] = kv.Value.CosmeticId;
        if (NativeOpen) { LaunchFromNative(gig, venue); return; }
        Close();
        var err = Launcher.Launch(gig, venue);
        if (err != null) { Open(); SetStatus(err, true); }
    }

    string SongTitle(string id)
    {
        if (id == null) return null;
        if (_songsById.TryGetValue(id, out var s)) return s.Name;
        var r = _session?.Tour?.Stops.Values.SelectMany(x => x.Results.Values).FirstOrDefault(x => x.SongId == id && x.SongName != null);
        return r?.SongName ?? "a song";
    }

    // ---------------------------------------------------------------- crew & travel

    void DrawShop()
    {
        var t = _session.Tour;
        if (t == null) { _screen = Screen.Home; return; }
        float x = 64, y = 90, w = Math.Min(1100, W - 640);
        Text(new Rect(x, y, 1000, 40), "Crew & travel", _lblTitle, new Color(1f, 0.8f, 0.3f));
        Text(new Rect(x + 400, y + 6, 700, 30), $"Bank: {t.Money:N0} money", _lblBold); y += 56;
        Text(new Rect(x, y, w, 26), $"Crew (hire once; each takes {Crew.UpkeepShare * 100:F0}% of every gig fee)", _lblBold); y += 32;
        foreach (var c in Crew.All)
        {
            bool have = t.HasCrew(c.Key);
            Text(new Rect(x, y, 260, 26), c.Name, _lbl, have ? new Color(0.5f, 1f, 0.6f) : Color.white);
            Text(new Rect(x + 270, y, w - 470, 26), c.Description, _lblSmall, Color.gray);
            if (have) Text(new Rect(x + w - 190, y, 190, 26), "On the crew", _lblSmall, new Color(0.5f, 1f, 0.6f));
            else if (Button(new Rect(x + w - 190, y - 4, 190, 36), $"Hire ({c.Cost:N0})", false, t.Money >= c.Cost))
            {
                var err = _session.Do(ctx => StoryEngine.Hire(ctx.State, c.Key));
                SetStatus(err ?? $"{c.Name} joins the crew!", err != null);
            }
            y += 44;
        }
        y += 20;
        Text(new Rect(x, y, w, 26), "Travel", _lblBold); y += 32;
        Text(new Rect(x, y, w, 26), $"Now: {Travel.Name(t.Travel)}  -  {Travel.Description(t.Travel)}", _lbl); y += 34;
        if (t.Travel < TravelMode.Plane)
        {
            var next = t.Travel + 1;
            Text(new Rect(x, y, w - 200, 26), $"Upgrade: {Travel.Name(next)}  -  {Travel.Description(next)}", _lblSmall, Color.gray);
            if (Button(new Rect(x + w - 190, y - 4, 190, 36), $"Buy ({Travel.Cost(next):N0})", false, t.Money >= Travel.Cost(next)))
            {
                var err = _session.Do(ctx => StoryEngine.Upgrade(ctx.State));
                SetStatus(err ?? $"New wheels: {Travel.Name(t.Travel)}!", err != null);
            }
            y += 40;
        }
        Text(new Rect(x, y, w, 24), "A better ride means fewer road troubles before shows; the plane also stops you getting stranded on a new continent.", _lblSmall, Color.gray);
        y += 44;
        Text(new Rect(x, y, w, 24), "Rehearsals are booked per song from a stop's setlist (Rehearse button next to Play).", _lblSmall, Color.gray);

        // Fans per region.
        float fx = x + w + 60, fy = 146, fw = W - fx - 64;
        Text(new Rect(fx, fy, fw, 26), $"Fans: {t.TotalFans:N0}", _lblBold); fy += 32;
        int maxFans = Math.Max(1, _session.Plan?.Legs.Max(l => StoryEngine.RegionFans(t, l.Region)) ?? 1);
        foreach (var leg in _session.Plan?.Legs ?? new List<TourLeg>())
        {
            int f = StoryEngine.RegionFans(t, leg.Region);
            Text(new Rect(fx, fy, fw, 22), $"{leg.Region}: {f:N0}", _lblSmall);
            Fill(new Rect(fx, fy + 22, fw * f / maxFans, 6), new Color(1f, 0.8f, 0.3f, 0.8f));
            fy += 36;
        }
        fy += 10;
        Text(new Rect(fx, fy, fw, 22), $"{t.RivalName}: {t.RivalScore:N0} fans", _lblSmall, new Color(1f, 0.6f, 0.5f));

        if (Button(new Rect(x, H - 100, 200, 44), "Back")) _screen = Screen.Tour;
    }

    // ---------------------------------------------------------------- tour poster

    void DrawPoster()
    {
        var t = _session.Tour; var plan = _session.Plan;
        bool live = _posterView == null;
        if (live && (t == null || plan == null)) { _screen = Screen.Home; return; }
        bool complete = live && _session.IsComplete;
        var p = live ? TourPoster.Build(plan, t, _session.MinStars, complete, DateTime.UtcNow) : _posterView;
        _map ??= new MapView(_session.World);
        float x = 48, y = 76;
        string head = live ? (complete ? $"{p.BandName} CONQUERED THE WORLD" : $"{p.BandName}: the tour so far") : $"{p.BandName} WORLD TOUR {p.StartedUtc.ToLocalTime():yyyy}";
        Text(new Rect(x, y, W - 96, 44), head, _lblTitle, new Color(1f, 0.8f, 0.3f)); y += 46;
        string from = _session.World.Get(p.Origin)?.Name ?? p.Origin;
        Text(new Rect(x, y, W - 96, 26), $"From {from}  -  {p.StopsCleared}/{p.StopsTotal} cities  -  {p.Stars} stars  -  {p.Score:N0} points" +
             (p.Fans > 0 || p.Money > 0 ? $"  -  {p.Fans:N0} fans  -  {p.Money:N0} money" : "") + (live ? "" : p.Completed ? "  -  COMPLETED" : "  -  ended early"), _lbl); y += 36;

        // Map and route.
        var r = MapRect(x, y, W * 0.52f, H - y - 150);
        GUI.DrawTexture(r, _map.Texture(-1, -1, _session.World.Get(p.Origin)?.Index ?? -1, live ? _visitedSet : null));
        if (p.Route.Count > 0)
        {
            DrawRoute(r, p.Route.Select(s => (s.Lon, s.Lat, s.Cleared)).ToList());
            foreach (var s in p.Route)
            {
                var q = _map.ToScreen(r, s.Lon, s.Lat);
                Fill(new Rect(q.x - 4, q.y - 4, 8, 8), s.Cleared ? new Color(1f, 0.8f, 0.3f) : new Color(0.55f, 0.55f, 0.6f));
            }
            Wrap(r.x, r.yMax + 8, r.width, string.Join("  >  ", p.Route.Select(s => s.City)), new Color(0.75f, 0.8f, 0.9f));
        }
        else Text(new Rect(r.x, r.yMax + 8, r.width, 24), "(This tour was played before tour posters existed.)", _lblSmall, Color.gray);

        // Right column: rival, best per region, press, achievements.
        float cx = r.xMax + 36, cy = y, cw = W - cx - 48;
        var rival = TourPoster.RivalLine(p);
        if (rival != null) { cy += Wrap(cx, cy, cw, rival, new Color(1f, 0.6f, 0.5f), _lblWrapBig) + 10; }
        if (p.BestPerRegion.Count > 0)
        {
            Text(new Rect(cx, cy, cw, 26), "Best performance per region", _lblBold); cy += 28;
            foreach (var b in p.BestPerRegion) { Text(new Rect(cx, cy, cw, 22), b, _lblSmall); cy += 22; }
            cy += 12;
        }
        if (p.Quotes.Count > 0)
        {
            Text(new Rect(cx, cy, cw, 26), "Press", _lblBold); cy += 28;
            foreach (var q in p.Quotes)
            {
                if (cy > H - 220) break;
                cy += Wrap(cx, cy, cw, $"\"{q.Text}\"", Color.white);
                Text(new Rect(cx + 20, cy, cw - 20, 20), $"- {q.Outlet}, {q.City}  {new string('*', q.Stars)}", _lblSmall, new Color(1f, 0.85f, 0.4f)); cy += 26;
            }
            cy += 8;
        }
        if (p.Achievements.Count > 0 && cy < H - 170)
        {
            Text(new Rect(cx, cy, cw, 26), "Achievements", _lblBold); cy += 28;
            cy += Wrap(cx, cy, cw, string.Join(", ", p.Achievements), new Color(1f, 0.8f, 0.3f));
        }

        float by = H - 100;
        if (complete && Button(new Rect(x, by, 300, 50), "Finish tour"))
        {
            _session.EndTour(true);
            _screen = Screen.Home;
            var got = _session.NewAchievements;
            SetStatus("Tour complete! The poster is in your history." + (got.Count > 0 ? " New achievements: " + string.Join(", ", got.Select(a => a.Name)) : ""));
        }
        if (Button(new Rect(x + (complete ? 320 : 0), by, 200, 50), "Back")) Back();
    }

    // ---------------------------------------------------------------- text prompt (native style fallback)

    /// <summary>A one-line text prompt drawn over the native page when the game's text dialog can't be used.</summary>
    sealed class Prompt
    {
        public string Title, Text;
        public Action<string> Done;
        public bool Focused;
    }

    Prompt _prompt;

    void OpenPrompt(string title, string text, Action<string> done)
    {
        _prompt = new Prompt { Title = title, Text = text ?? "", Done = done };
        InputBlock.OverlayOpen = true;   // the game's menus must not react to typing
    }

    void ClosePrompt(bool ok)
    {
        var p = _prompt;
        _prompt = null;
        InputBlock.OverlayOpen = ClassicOpen;
        try { GUIUtility.keyboardControl = 0; } catch { }
        if (ok && p != null) Native.NativeKit.Post(() => p.Done(p.Text));
    }

    void DrawPrompt(Event e)
    {
        if (_prompt == null) return;
        if (!NativeOpen) { ClosePrompt(false); return; }
        if (e.type == EventType.KeyDown && (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter)) { ClosePrompt(true); e.Use(); return; }
        if (e.type == EventType.KeyDown && e.keyCode == KeyCode.Escape) { ClosePrompt(false); e.Use(); return; }
        var r = new Rect(W / 2 - 320, H / 2 - 100, 640, 200);
        Fill(new Rect(0, 0, W, H), new Color(0, 0, 0, 0.5f));
        Fill(r, new Color(0.05f, 0.06f, 0.1f, 0.97f));
        Text(new Rect(r.x + 24, r.y + 16, r.width - 48, 34), _prompt.Title, _lblTitle, new Color(1f, 0.78f, 0.3f));
        try { GUI.SetNextControlName("worldtour.prompt"); } catch { }
        _prompt.Text = GUI.TextField(new Rect(r.x + 24, r.y + 66, r.width - 48, 36), _prompt.Text ?? "", 40);
        if (!_prompt.Focused) { try { GUI.FocusControl("worldtour.prompt"); } catch { } _prompt.Focused = true; }
        if (Button(new Rect(r.x + 24, r.y + 124, 200, 46), "OK")) { ClosePrompt(true); return; }
        if (Button(new Rect(r.x + 240, r.y + 124, 200, 46), "Cancel")) { ClosePrompt(false); return; }
        Text(new Rect(r.x + 460, r.y + 124, r.width - 484, 46), "Enter / Esc", _lblSmall, Color.gray);
        if (e.type == EventType.KeyDown || e.type == EventType.MouseDown) e.Use();
    }

    // ---------------------------------------------------------------- in-song banner

    void DrawGigBanner()
    {
        var b = GigEffects.Banner;
        if (b == null || !Gig.Active || Time.unscaledTime > GigEffects.BannerUntil) return;
        var r = new Rect(W / 2 - 330, H * 0.16f, 660, 70);
        Fill(r, new Color(0.5f, 0.05f, 0.05f, 0.85f));
        Text(r, b, _lblBanner, Color.white);
    }

    // ---------------------------------------------------------------- helpers

    static string InstrumentName(BandInstrument i) => i switch
    {
        BandInstrument.Guitar => "Guitar", BandInstrument.Bass => "Bass", BandInstrument.Drums => "Drums",
        BandInstrument.Vocals => "Vocals", BandInstrument.Gamepad => "Gamepad", _ => i.ToString(),
    };

    void EnsureResources()
    {
        if (_white == null)
        {
            _white = new Texture2D(1, 1);
            _white.SetPixel(0, 0, Color.white);
            _white.Apply();
            _white.hideFlags = HideFlags.HideAndDontSave;
        }
        if (_lbl == null)
        {
            _lbl = MakeStyle(18, TextAnchor.MiddleLeft, false);
            _lblSmall = MakeStyle(15, TextAnchor.MiddleLeft, false);
            _lblBold = MakeStyle(19, TextAnchor.MiddleLeft, true);
            _lblTitle = MakeStyle(28, TextAnchor.MiddleLeft, true);
            _lblRight = MakeStyle(16, TextAnchor.MiddleRight, false);
            _lblWrap = MakeStyle(15, TextAnchor.UpperLeft, false);
            _lblWrap.wordWrap = true;
            _lblWrapBig = MakeStyle(18, TextAnchor.UpperLeft, false);
            _lblWrapBig.wordWrap = true;
            _lblBanner = MakeStyle(34, TextAnchor.MiddleCenter, true);
        }
    }

    static GUIStyle MakeStyle(int size, TextAnchor anchor, bool bold)
    {
        var s = new GUIStyle(GUI.skin.label);
        s.fontSize = size;
        s.alignment = anchor;
        s.wordWrap = false;
        s.clipping = TextClipping.Clip;
        if (bold) s.fontStyle = FontStyle.Bold;
        s.normal.textColor = Color.white;
        return s;
    }

    void Fill(Rect r, Color c)
    {
        GUI.color = c;
        GUI.DrawTexture(r, _white);
        GUI.color = Color.white;
    }

    void Text(Rect r, string s, GUIStyle st = null, Color? c = null)
    {
        if (c.HasValue) GUI.color = c.Value;
        GUI.Label(r, s ?? "", st ?? _lbl);
        GUI.color = Color.white;
    }

    bool Button(Rect r, string label, bool active = false, bool enabled = true)
    {
        var prevEnabled = GUI.enabled;
        if (!enabled) GUI.enabled = false;
        GUI.backgroundColor = active ? new Color(0.3f, 0.8f, 1f) : Color.white;
        bool clicked = GUI.Button(r, label);
        GUI.backgroundColor = Color.white;
        GUI.enabled = prevEnabled;
        return clicked && enabled;
    }

    void SetStatus(string s, bool error = false)
    {
        _status = s; _statusTime = Now; _statusError = error;
        if (NativeOpen) { try { _page?.Status(s, error); } catch { } }
        if (error) Plugin.L.LogWarning(s); else Plugin.L.LogInfo(s);
    }

    void DrawStatus()
    {
        if (string.IsNullOrEmpty(_status)) return;
        if (Now - _statusTime > 20 && !_statusError) return;
        var r = new Rect(8, H - 36, W - 16, 30);
        Fill(r, new Color(0, 0, 0, 0.7f));
        Text(new Rect(r.x + 8, r.y, r.width - 16, r.height), _status, _lbl, _statusError ? new Color(1f, 0.5f, 0.4f) : new Color(0.7f, 1f, 0.7f));
    }

    void LogOnce(string s)
    {
        if (s == _lastGuiError) return;
        _lastGuiError = s;
        Plugin.L.LogError(s);
    }
}
