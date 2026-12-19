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
internal sealed class TourController
{
    enum Screen { Home, NewTour, Band, Tour, Summary }

    public static bool IsOpen { get; private set; }

    Screen _screen = Screen.Home;
    Session _session;
    MapView _map;
    string _initError;

    float _scale = 1, W = 1920, H = 1080;
    Texture2D _white;
    GUIStyle _lbl, _lblSmall, _lblBold, _lblTitle, _lblRight, _lblWrap, _lblBanner;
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

    // status
    string _status = "";
    double _statusTime;
    bool _statusError;

    public TourController()
    {
        if (Enum.TryParse<KeyCode>(Plugin.Hotkey.Value, true, out var k)) _toggleKey = k;
        else Plugin.L.LogWarning($"Unknown Hotkey '{Plugin.Hotkey.Value}', using F6");
        if (!Enum.TryParse(_toggleKey.ToString(), true, out _toggleInputKey)) _toggleInputKey = UnityEngine.InputSystem.Key.None;
        try
        {
            var world = WorldData.LoadEmbedded();
            _session = new Session(world);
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
        IsOpen = true;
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
        IsOpen = false;
        InputBlock.OverlayOpen = false;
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
        if (timedOut) { SetStatus("The tour song did not start.", true); return; }
        if (gig.Result != null)
        {
            _session?.RecordResult(gig);
            var r = gig.Result;
            SetStatus($"{gig.SongName}: {r.Score:N0} points, {r.Stars} stars, {r.Accuracy * 100:F1}% accuracy" +
                      (r.Stars < _session.MinStars ? $" - you need {_session.MinStars} stars to clear the stop." : ""));
        }
        else SetStatus($"{gig.SongName}: no result (song quit before the end).");
        Gig.RaiseFinished(gig);
        if (Plugin.ReopenAfterGig.Value)
        {
            _selectedStop = gig.StopId;
            Open();
            if (_session?.IsComplete == true) _screen = Screen.Summary;
        }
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

            if (!IsOpen) { DrawGigBanner(); return; }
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
                case Screen.Summary: DrawSummary(); break;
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
            case Screen.Summary: _screen = _session.Tour != null ? Screen.Tour : Screen.Home; break;
            default: Close(); break;
        }
    }

    // ---------------------------------------------------------------- home

    void DrawHome()
    {
        float x = 64, y = 100;
        var t = _session.Tour;
        Text(new Rect(x, y, 1200, 30), "Take your band around the world. Start at home, play setlists city by city, clear stops with stars to open new regions.", _lbl, new Color(0.8f, 0.85f, 0.9f));
        y += 60;
        if (t != null && _session.Plan != null)
        {
            var cleared = _session.Plan.AllStops.Count(s => TourProgress.IsCleared(t, s, _session.MinStars));
            Text(new Rect(x, y, 1000, 30), $"{t.BandName} - from {_session.World.Get(t.Origin)?.Name}: {cleared}/{_session.Plan.StopCount} stops cleared, {t.TotalStars} stars", _lblBold);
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
        Text(new Rect(x, y, 600, 30), "Past tours", _lblBold);
        y += 36;
        if (_session.Save.History.Count == 0) Text(new Rect(x, y, 600, 26), "None yet.", _lblSmall, Color.gray);
        foreach (var h in _session.Save.History.AsEnumerable().Reverse().Take(10))
        {
            Text(new Rect(x, y, 1300, 26), $"{h.EndedUtc.ToLocalTime():yyyy-MM-dd}  {h.BandName} from {_session.World.Get(h.Origin)?.Name ?? h.Origin}: " +
                 $"{(h.Completed ? "COMPLETED" : "ended")} - {h.StopsCleared}/{h.StopsTotal} stops, {h.Stars} stars, {h.Score:N0} points", _lblSmall);
            y += 26;
        }
        y = H - 120;
        Text(new Rect(x, y, W - 128, 50), "World Tour keeps its own progress file and plays your custom songs offline: tour songs never count towards the game's XP, " +
             "scores, unlocks or leaderboards, and nothing is sent online while one plays.", _lblWrap, new Color(0.6f, 0.65f, 0.7f));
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

        Text(new Rect(260, 22, 1200, 34), $"{t.BandName}  -  {_session.Plan.AllStops.Count(s => TourProgress.IsCleared(t, s, min))}/{plan.StopCount} stops  -  {t.TotalStars} stars", _lblBold);

        // Map with the route.
        var r = MapRect(24, 72, W * 0.56f, H - 150);
        var visited = new HashSet<int>(stops.Where(s => TourProgress.IsCleared(t, s, min)).Select(s => _session.World.Get(s.CountryCode)?.Index ?? -1));
        if (_visitedKey != string.Join(",", visited.OrderBy(i => i))) { _visitedKey = string.Join(",", visited.OrderBy(i => i)); _visitedSet = visited; }
        int selCountry = sel == null ? -1 : _session.World.Get(sel.CountryCode)?.Index ?? -1;
        GUI.DrawTexture(r, _map.Texture(-1, selCountry, origin?.Index ?? -1, _visitedSet));
        for (int i = 1; i < stops.Count; i++)
        {
            var a = _map.ToScreen(r, stops[i - 1].Lon, stops[i - 1].Lat); var b = _map.ToScreen(r, stops[i].Lon, stops[i].Lat);
            if (Math.Abs(a.x - b.x) > r.width / 2) continue;   // don't draw across the date line
            bool done = TourProgress.IsCleared(t, stops[i], min) || TourProgress.IsUnlocked(plan, t, stops[i], min);
            int n = (int)Math.Max(2, Vector2.Distance(a, b) / 7);
            for (int k = 1; k < n; k++) Fill(new Rect(Mathf.Lerp(a.x, b.x, k / (float)n) - 1, Mathf.Lerp(a.y, b.y, k / (float)n) - 1, 3, 3), done ? new Color(1f, 0.8f, 0.3f, 0.9f) : new Color(1, 1, 1, 0.3f));
        }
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
                Text(rr, $"Leg {leg.Index + 1}: {leg.Region}{(open ? "" : "  (locked)")}", _lblBold, open ? new Color(1f, 0.8f, 0.3f) : Color.gray);
            }
            else
            {
                var st = t.Stop(s.Id);
                bool cleared = TourProgress.IsCleared(t, s, min), open = TourProgress.IsUnlocked(plan, t, s, min);
                string tag = cleared ? $"cleared, {st.Stars} stars" : open ? (st == null ? "open" : $"{st.Results.Count}/{st.Setlist.Count} played") : "locked";
                if (Button(rr, $"   {s.City}, {s.CountryName}  -  {tag}{(s.Finale ? "  (FINALE)" : "")}", s.Id == sel?.Id)) _selectedStop = s.Id;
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
        if (Button(new Rect(px, by, 150, 40), "Band")) { _owned = Cosmetics.Owned(); _charPick.Clear(); _bandForNewTour = false; _screen = Screen.Band; }
        if (Button(new Rect(px + 160, by, 150, 40), "Summary")) _screen = Screen.Summary;
        if (Button(new Rect(px + 320, by, 150, 40), "Home")) _screen = Screen.Home;
        bool confirming = _confirmAbandon && Now < _confirmUntil;
        if (Button(new Rect(px + 480, by, 190, 40), confirming ? "Really abandon?" : "Abandon tour"))
        {
            if (confirming) { _session.EndTour(false); _confirmAbandon = false; _screen = Screen.Home; SetStatus("Tour abandoned (kept in your history)."); }
            else { _confirmAbandon = true; _confirmUntil = Now + 4; }
        }
    }

    string _visitedKey;
    HashSet<int> _visitedSet = new();

    void DrawStop(TourStop s, float x, float y, float w)
    {
        var t = _session.Tour; int min = _session.MinStars;
        bool open = TourProgress.IsUnlocked(_session.Plan, t, s, min);
        Text(new Rect(x, y, w, 34), s.City + (s.Finale ? "  -  TOUR FINALE" : ""), _lblTitle, Color.white); y += 40;
        Text(new Rect(x, y, w, 24), $"{s.CountryName}  -  {s.Region}  -  {s.DistanceKm:N0} km from home", _lblSmall, Color.gray); y += 26;
        Text(new Rect(x, y, w, 24), $"Difficulty {new string('*', 1 + (int)(s.Tier * 4.99))}  -  {s.SongCount} songs  -  {s.Size}", _lblSmall, Color.gray); y += 34;
        if (!open) { Text(new Rect(x, y, w, 60), $"Locked. Clear the previous stop (at least {min} stars on every song) to book this show.", _lblWrap, Color.gray); return; }

        var st = t.Stop(s.Id);
        if (st == null || st.Setlist.Count == 0)
        {
            if (_library == null) { Text(new Rect(x, y, w, 28), "Reading your song library...", _lbl, Color.gray); return; }
            var playable = Launcher.Playable(_library);
            if (Button(new Rect(x, y, 260, 44), "Book this show"))
            {
                var err = _session.Book(s, playable);
                SetStatus(err ?? $"Booked {s.City}!", err != null);
            }
            Text(new Rect(x, y + 52, w, 50), $"Booking picks {s.SongCount} songs from your library ({playable.Count} playable) and the night's gig events.", _lblWrap, Color.gray);
            return;
        }

        byte venue = byte.TryParse(st.Venue, out var v) ? v : Launcher.VenueFor(s.Size, s.Seed);
        Text(new Rect(x, y, w, 26), "Venue: " + Launcher.VenueName(venue), _lbl); y += 34;
        Text(new Rect(x, y, w, 26), "Setlist", _lblBold); y += 30;
        string why = Launcher.CannotLaunch();
        for (int i = 0; i < st.Setlist.Count; i++)
        {
            var id = st.Setlist[i];
            _songsById.TryGetValue(id, out var song);
            st.Results.TryGetValue(id, out var res);
            string title = song != null ? $"{i + 1}. {song.Artist} - {song.Name}" : $"{i + 1}. (song no longer in your library)";
            Text(new Rect(x, y, w - 130, 26), title, _lbl, res != null && res.Stars >= min ? new Color(0.5f, 1f, 0.6f) : Color.white);
            if (res != null) Text(new Rect(x + 24, y + 24, w - 150, 22), $"{new string('*', Math.Min(res.Stars, 7))}  {res.Score:N0} pts  {res.Accuracy * 100:F1}%{(res.FullCombo ? "  FC" : "")}", _lblSmall, new Color(1f, 0.85f, 0.4f));
            if (Button(new Rect(x + w - 120, y, 120, 40), res == null ? "Play" : "Replay", false, song != null && why == null))
                PlaySong(s, st, id, song, venue);
            y += 50;
        }
        if (why != null) { Text(new Rect(x, y, w, 26), why, _lblSmall, new Color(1f, 0.6f, 0.4f)); y += 28; }
        y += 8;
        var mode = _session.Tour.Events;
        Text(new Rect(x, y + 6, w - 330, 26), "Gig events", _lblBold);
        if (Button(new Rect(x + w - 320, y, 320, 38), mode.Label())) { _session.Tour.Events = mode.Next(); _session.Persist(); }
        y += 44;
        var active = st.Modifiers.Select(ModifierCatalog.Get).Where(m => mode.Allows(m)).ToList();
        if (active.Count == 0) { Text(new Rect(x, y, w, 24), st.Modifiers.Count > 0 ? "None tonight (this stop's events are switched off)." : "None tonight.", _lblSmall, Color.gray); y += 26; }
        foreach (var m in active)
        {
            Text(new Rect(x, y, w, 24), $"{m.Name}  ({(m.Kind == ModifierKind.Native ? "game modifier" : "World Tour event")})", _lbl, new Color(1f, 0.6f, 0.5f)); y += 24;
            Text(new Rect(x + 16, y, w - 16, 22), m.Description, _lblSmall, Color.gray); y += 28;
        }
        y += 6;
        Text(new Rect(x, y, w, 44), $"Clear the stop with {min}+ stars on every song. Your instrument and difficulty are the ones set in the game.", _lblWrap, Color.gray);
    }

    void PlaySong(TourStop s, StopState st, string id, TourSong song, byte venue)
    {
        var gig = new Gig { StopId = s.Id, SongId = id, SongName = song.ToString() };
        if (Plugin.EnableModifiers.Value)
            foreach (var k in st.Modifiers) { var m = ModifierCatalog.Get(k); if (_session.Tour.Events.Allows(m)) gig.Modifiers.Add(m); }
        foreach (var kv in _session.Tour.Band) if (kv.Value?.CosmeticId != null) gig.Characters[kv.Key] = kv.Value.CosmeticId;
        Close();
        var err = Launcher.Launch(gig, venue);
        if (err != null) { Open(); SetStatus(err, true); }
    }

    // ---------------------------------------------------------------- summary

    void DrawSummary()
    {
        var t = _session.Tour; var plan = _session.Plan;
        float x = 64, y = 90;
        if (t == null || plan == null) { _screen = Screen.Home; return; }
        int min = _session.MinStars;
        bool complete = _session.IsComplete;
        Text(new Rect(x, y, 1400, 40), complete ? $"{t.BandName} conquered the world!" : $"{t.BandName} - tour so far", _lblTitle, new Color(1f, 0.8f, 0.3f)); y += 56;
        var results = t.Stops.Values.SelectMany(s => s.Results.Values).ToList();
        Text(new Rect(x, y, 1400, 28), $"Stops cleared: {plan.AllStops.Count(s => TourProgress.IsCleared(t, s, min))}/{plan.StopCount}    Stars: {t.TotalStars}    " +
             $"Total score: {results.Sum(r => r.Score):N0}    Songs played: {results.Count}    Average accuracy: {(results.Count == 0 ? 0 : results.Average(r => r.Accuracy) * 100):F1}%", _lbl); y += 44;
        foreach (var leg in plan.Legs)
        {
            int stars = leg.Stops.Sum(s => t.Stop(s.Id)?.Stars ?? 0);
            int cl = leg.Stops.Count(s => TourProgress.IsCleared(t, s, min));
            Text(new Rect(x, y, 1400, 26), $"Leg {leg.Index + 1}  {leg.Region}: {cl}/{leg.Stops.Count} cleared, {stars} stars  -  {string.Join(", ", leg.Stops.Select(s => s.City))}", _lblSmall); y += 28;
        }
        var best = results.OrderByDescending(r => r.Score).FirstOrDefault();
        if (best != null) { y += 10; Text(new Rect(x, y, 1400, 26), $"Best performance: {best.SongName} - {best.Score:N0} points, {best.Stars} stars", _lbl); y += 34; }
        y += 20;
        if (complete && Button(new Rect(x, y, 300, 50), "Finish tour")) { _session.EndTour(true); _screen = Screen.Home; SetStatus("Tour complete! It's in your history."); }
        if (Button(new Rect(x + (complete ? 320 : 0), y, 200, 50), "Back")) _screen = Screen.Tour;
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
