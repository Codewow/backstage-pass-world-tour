using System;
using System.Collections.Generic;
using System.Linq;
using BackstagePass.WorldTour.Model;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using RebirthClient.Common.Localization;
using RebirthClient.Common.Menu;
using RebirthClient.Common.Menu.Dialogs;
using RebirthClient.Common.Menu.Settings;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;
using MainMenuT = RebirthClient.Menu.MainMenu.MainMenu;

namespace BackstagePass.WorldTour.UI.Native;

/// <summary>
/// The World Tour page on the game's Home Screen, built from the game's own objects:
///  - the list: a clone of MainMenu._trainingSubMenu (CanvasGroup + HierarchicalNavGroup) emptied down to one
///    inactive button template; rows are clones of that button, choices are clones of a settings CarouselField row
///    (or, without one, buttons that cycle). Navigation, sounds and mouse handling are the game's.
///  - the info panel next to it: a panel styled like the game's preview cards, with TextMeshPro text in the game's
///    font and a RawImage for the World Tour map.
/// Long lists show a window of rows around the selection. Back = the NavGroup's red action (B / Esc / red fret),
/// with Esc and gamepad B polled as a fallback. Everything here throws on failure; the controller then tears the
/// page down and falls back to the classic overlay.
/// </summary>
internal sealed class NativePage
{
    public sealed class Row
    {
        public string Key, Label;
        public GameObject Go;
        public SubmittableNavigatable Nav;
        public Action Press, Selected, LockedPress;
        public bool Locked, Inited;
        // choices
        public bool IsChoice;
        public CarouselField Carousel;
        public List<string> Values;
        public int Value;
        public Func<int, int, int> Change;   // (old value, step) -> new value
    }

    const float TopFrac = 0.86f, BottomFrac = 0.15f;

    MainMenuT _menu;
    IntPtr _menuPtr;
    GameObject _root, _buttonTpl, _carouselTpl, _info;
    CanvasGroup _cg, _infoCg;
    NavGroup _group;
    Transform _list;
    RectTransform _infoRt, _mapRt;
    TextMeshProUGUI _title, _header, _body, _status;
    RawImage _map;
    bool _frameLogged;
    TMP_Text _titleText;
    string _gameTitle;
    bool _carouselSearched, _carouselFailed;

    readonly List<Row> _rows = new();
    int _top, _visible = 8;
    bool _measured, _geomDone, _returnToPlay, _frozen, _dialogWasOpen;
    Row _lastSelected, _pendingSelect;
    int _pendingTries;
    float _lastBack = -10, _dialogClosedAt = -10, _openedAt, _statusAt, _editingUntil;
    string _menuTitle = "World Tour", _statusText = "";
    bool _statusError;

    public bool IsOpen { get; private set; }
    /// <summary>One step back (set by the controller).</summary>
    public Action Back = () => { };
    /// <summary>A click on the map, as 0..1 from the top-left (set by the controller).</summary>
    public Action<Vector2> MapClicked = _ => { };
    /// <summary>The Home Screen went away while the page was open.</summary>
    public Action Gone = () => { };
    /// <summary>While true, the page ignores its fallback input polling (a text prompt is up).</summary>
    public bool Suspended;

    public MainMenuT Menu => _menu;

    // ------------------------------------------------------------------ build / destroy

    void Build(MainMenuT menu)
    {
        Destroy();
        _menu = menu;
        _menuPtr = menu.Pointer;
        var training = menu._trainingSubMenu ?? throw new InvalidOperationException("MainMenu._trainingSubMenu is null");
        var parent = training.transform.parent;

        // The list: the training submenu, cloned under the inactive holder (no Awake/OnEnable yet), events emptied.
        _root = NativeKit.CloneClean(training.gameObject, NativeKit.Prefix + "Page");
        _cg = _root.GetComponent<CanvasGroup>() ?? throw new InvalidOperationException("submenu clone has no CanvasGroup");
        _group = _root.GetComponent<NavGroup>() ?? _root.GetComponentInChildren<NavGroup>(true) ?? throw new InvalidOperationException("submenu clone has no NavGroup");
        var items = _root.GetComponentsInChildren<SubmittableNavigatable>(true).ToList();
        if (items.Count == 0) throw new InvalidOperationException("no buttons in the training submenu");
        _buttonTpl = items[0].gameObject;
        _list = _buttonTpl.transform.parent ?? throw new InvalidOperationException("button has no parent");
        _buttonTpl.name = NativeKit.Prefix + "ButtonTemplate";
        _buttonTpl.SetActive(false);
        foreach (var it in items.Skip(1)) UnityEngine.Object.DestroyImmediate(it.gameObject);
        foreach (var gate in _buttonTpl.GetComponentsInChildren<Component>(true).Where(c => c != null && c.GetIl2CppType().Name == "PartyButtonLoginGate").ToList())
            UnityEngine.Object.DestroyImmediate(gate);

        // Back: the group's red action, keeping the template's navbar label.
        try
        {
            string key = null;
            try { key = _group._onRedKey; } catch { }
            _group.AddOnRedListenerAndKey(DelegateSupport.ConvertDelegate<UnityAction>(new Action(RequestBack)), string.IsNullOrEmpty(key) ? "Back" : key);
        }
        catch (Exception e) { Plugin.L.LogWarning("World Tour page: back action not attached to the menu (" + e.Message + "); Esc / B still work"); }

        NativeKit.Place(_root, parent, training.transform.GetSiblingIndex() + 1, active: false);
        BuildInfo(menu, parent);
        _carouselSearched = false;
        Plugin.L.LogInfo($"World Tour page built (list from '{training.name}', button '{items[0].name}')");
    }

    void BuildInfo(MainMenuT menu, Transform parent)
    {
        _info = new GameObject(NativeKit.Prefix + "Info");
        _infoRt = _info.AddComponent<RectTransform>();
        _info.transform.SetParent(parent, false);
        _info.transform.SetSiblingIndex(_root.transform.GetSiblingIndex() + 1);
        try { _info.AddComponent<LayoutElement>().ignoreLayout = true; } catch { }   // in case the menu's parent lays out its children
        _infoCg = _info.AddComponent<CanvasGroup>();
        _infoCg.interactable = false;
        _infoCg.blocksRaycasts = false;
        var bg = _info.AddComponent<Image>();
        bg.raycastTarget = false;
        bg.color = new Color(0.02f, 0.03f, 0.06f, 0.78f);
        try
        {
            // The game's preview card background, if it has one.
            var cards = menu._allPreviews;
            Image style = null;
            if (cards != null)
                foreach (var c in cards)
                {
                    if (c == null || c.name.StartsWith(NativeKit.Prefix, StringComparison.Ordinal)) continue;
                    style = c.GetComponent<Image>() ?? c.GetComponentsInChildren<Image>(true).FirstOrDefault(i => i.type == Image.Type.Sliced && i.sprite != null);
                    if (style != null && style.sprite != null) break;
                    style = null;
                }
            if (style != null)
            {
                bg.sprite = style.sprite;
                bg.type = style.type;
                var c = style.color;
                bg.color = new Color(c.r, c.g, c.b, Math.Max(0.75f, c.a));
            }
        }
        catch { }

        var font = _buttonTpl.GetComponentInChildren<TMP_Text>(true);
        _title = Text("Title", font, FontStyles.Bold);
        _header = Text("Header", font, FontStyles.Normal);
        _body = Text("Body", font, FontStyles.Normal);
        _status = Text("Status", font, FontStyles.Normal);
        _header.color = new Color(1f, 0.8f, 0.3f);
        _header.enableWordWrapping = false;
        _status.enableWordWrapping = false;

        var mapGo = new GameObject(NativeKit.Prefix + "Map");
        _mapRt = mapGo.AddComponent<RectTransform>();
        mapGo.transform.SetParent(_info.transform, false);
        _map = mapGo.AddComponent<RawImage>();
        _map.raycastTarget = false;
        mapGo.SetActive(false);
        _info.SetActive(false);
    }

    TextMeshProUGUI Text(string name, TMP_Text font, FontStyles style)
    {
        var go = new GameObject(NativeKit.Prefix + name);
        go.AddComponent<RectTransform>();
        go.transform.SetParent(_info.transform, false);
        var t = go.AddComponent<TextMeshProUGUI>();
        if (font != null)
        {
            t.font = font.font;
            t.fontSharedMaterial = font.fontSharedMaterial;
        }
        t.fontStyle = style;
        t.color = Color.white;
        t.richText = true;
        t.enableWordWrapping = true;
        t.overflowMode = TextOverflowModes.Ellipsis;
        t.alignment = TextAlignmentOptions.TopLeft;
        t.raycastTarget = false;
        t.text = "";
        return t;
    }

    /// <summary>A settings carousel row to copy (bound to a game setting = a plain row), or null.</summary>
    GameObject CarouselTemplate()
    {
        if (_carouselSearched) return _carouselTpl;
        _carouselSearched = true;
        if (!Plugin.NativeCarousels.Value) return null;
        try
        {
            var all = Resources.FindObjectsOfTypeAll(Il2CppType.Of<CarouselField>());
            CarouselField pick = null;
            foreach (var o in all)
            {
                var f = o?.TryCast<CarouselField>();
                if (f == null || f.gameObject.name.StartsWith("BackstagePass", StringComparison.Ordinal)) continue;
                if (f._valueText == null) continue;
                if (pick == null || (f.GetComponent<SettingField>() != null && pick.GetComponent<SettingField>() == null)) pick = f;
            }
            if (pick == null) { Plugin.L.LogInfo("World Tour page: no carousel row found; choices are buttons"); return null; }
            // The row: the field's largest ancestor that holds no other navigatable.
            var t = pick.transform;
            while (t.parent != null && t.parent.GetComponentsInChildren<Navigatable>(true).Length == 1) t = t.parent;
            var go = NativeKit.CloneClean(t.gameObject, NativeKit.Prefix + "CarouselTemplate");
            foreach (var sf in go.GetComponentsInChildren<SettingField>(true).ToList()) UnityEngine.Object.DestroyImmediate(sf);
            if (go.GetComponentInChildren<CarouselField>(true) == null) { UnityEngine.Object.DestroyImmediate(go); return null; }
            _carouselTpl = go;
            Plugin.L.LogInfo($"World Tour page: choices use the game's carousel row '{t.name}'");
        }
        catch (Exception e) { Plugin.L.LogWarning("World Tour page: carousel rows unavailable (" + e.Message + "); choices are buttons"); _carouselTpl = null; }
        return _carouselTpl;
    }

    public void Destroy()
    {
        try { Close(false); } catch { }
        ClearRows();
        foreach (var go in new[] { _root, _info, _carouselTpl })
            try { if (NativeKit.Alive(go)) UnityEngine.Object.Destroy(go); } catch { }
        _root = _info = _carouselTpl = _buttonTpl = null;
        _menu = null; _menuPtr = IntPtr.Zero;
        _measured = _geomDone = false;
    }

    // ------------------------------------------------------------------ open / close

    public void Open(MainMenuT menu)
    {
        if (menu == null || !menu.isActiveAndEnabled) throw new InvalidOperationException("the Home Screen is not shown");
        if (!NativeKit.Alive(_root) || !NativeKit.Alive(_info) || _menuPtr != menu.Pointer) Build(menu);
        int cur = 0;
        try { cur = (int)MainMenuT._currentSubMenu; } catch { }
        _returnToPlay = cur == (int)MainMenuT.SubMenu.Play;

        // Leave the current list the game's way, then swap the training list for ours.
        MenuHooks.Redirecting = true;
        try { menu.SetActiveSubMenu(MainMenuT.SubMenu.Training, true); }
        finally { MenuHooks.Redirecting = false; }
        try { menu._trainingSubMenu.gameObject.SetActive(false); } catch { }
        HideGame();

        _root.SetActive(true);
        _cg.alpha = 1f; _cg.interactable = true; _cg.blocksRaycasts = true;
        _info.SetActive(true);
        _infoCg.alpha = 1f;
        try { _titleText = menu._subMenuTitle?.GetComponent<TMP_Text>(); } catch { _titleText = null; }
        try { _gameTitle = _titleText?.text; } catch { _gameTitle = null; }
        IsOpen = true;
        _frozen = false;
        _openedAt = Time.unscaledTime;
        _measured = _geomDone = false;
        PlaceInfo(null);
    }

    /// <summary>Closes the page; with <paramref name="toGame"/> the game's list (Play or main) is shown again.</summary>
    public void Close(bool toGame = true)
    {
        if (!IsOpen) return;
        IsOpen = false;
        try { if (NativeKit.Alive(_root)) _root.SetActive(false); } catch { }
        try { if (NativeKit.Alive(_info)) _info.SetActive(false); } catch { }
        ClearRows();
        var m = _menu;
        if (!toGame || !NativeKit.Alive(m) || !m.isActiveAndEnabled) return;
        foreach (var g in MenuHooks.GameLists(m)) NativeKit.Unhide(g);
        // The game's switch fades the current list (training, which Open deactivated) out before fading the
        // target in, and skips the switch when it thinks the target is already current. Either way the target can
        // stay at the alpha HideGame gave it: an empty list under our title. Re-enable the training list (still
        // invisible) and force the switch.
        try { m._trainingSubMenu.gameObject.SetActive(true); } catch { }
        var target = _returnToPlay ? MainMenuT.SubMenu.Play : MainMenuT.SubMenu.Main;
        MenuHooks.Redirecting = true;
        try
        {
            try { m.SetActiveSubMenu(target, true); }
            catch (Exception e)
            {
                Plugin.L.LogWarning("World Tour page: forced submenu switch failed (" + e.Message + "); using the game's Show call");
                if (_returnToPlay) m.ShowPlaySubMenu(); else m.ShowMainSubMenu();
            }
        }
        finally { MenuHooks.Redirecting = false; }
        bool toPlay = _returnToPlay;
        string ourTitle = _menuTitle, gameTitle = _gameTitle;
        NativeKit.PostAfter(0.75f, () => EnsureGameListShown(m, toPlay, ourTitle, gameTitle));
        // The preview card that was up before is still the menu's current one (the game won't fade it in again).
        try { var cur = m._currentPreview; if (cur != null) { cur.gameObject.SetActive(true); cur.alpha = 1f; } } catch { }
        if (_returnToPlay)
            NativeKit.Post(() =>
            {
                var e = PlayEntry.Entry;
                try { if (e != null && e.isActiveAndEnabled) e.NavGroup?.SelectNavigatable(e, true, SelectionOrigin.Programmatically); } catch { }
            });
    }

    /// <summary>After closing: if the game's list didn't come back (still transparent, or our title is still up),
    /// show it directly.</summary>
    void EnsureGameListShown(MainMenuT m, bool toPlay, string ourTitle, string gameTitle)
    {
        if (IsOpen || !NativeKit.Alive(m) || !m.isActiveAndEnabled) return;
        CanvasGroup list = null;
        try { list = toPlay ? m._playSubMenu : m._mainSubMenu; } catch { }
        if (list == null) return;
        bool hidden = !list.gameObject.activeInHierarchy || list.alpha < 0.05f;
        string title = null;
        try { title = m._subMenuTitle?.GetComponent<TMP_Text>()?.text; } catch { }
        bool ourTitleUp = title != null && title == ourTitle && !string.IsNullOrEmpty(gameTitle) && gameTitle != ourTitle;
        if (!hidden && !ourTitleUp) return;
        Plugin.L.LogWarning($"World Tour page: the game's {(toPlay ? "Play" : "main")} list didn't come back after closing (hidden={hidden}, title='{title}'); showing it");
        foreach (var g in MenuHooks.GameLists(m))
            try { if (g != list) { g.alpha = 0f; g.interactable = false; g.blocksRaycasts = false; } } catch { }
        try { list.gameObject.SetActive(true); list.alpha = 1f; list.interactable = true; list.blocksRaycasts = true; } catch { }
        try { MainMenuT._currentSubMenu = toPlay ? MainMenuT.SubMenu.Play : MainMenuT.SubMenu.Main; } catch { }
        if (ourTitleUp) try { m._subMenuTitle?.SetTextDirectly(gameTitle); } catch { }
        if (toPlay)
        {
            var e = PlayEntry.Entry;
            try { if (e != null && e.isActiveAndEnabled) e.NavGroup?.SelectNavigatable(e, true, SelectionOrigin.Programmatically); } catch { }
        }
    }

    /// <summary>The Home Screen was disabled (a song is loading, or another page took over).</summary>
    public void MenuGone()
    {
        IsOpen = false;
        try { if (NativeKit.Alive(_root)) _root.SetActive(false); } catch { }
        try { if (NativeKit.Alive(_info)) _info.SetActive(false); } catch { }
        ClearRows();
    }

    /// <summary>After a song launch: the page stays up but stops reacting until the scene changes.</summary>
    public void Freeze(bool frozen)
    {
        _frozen = frozen;
        try { if (_cg != null) { _cg.interactable = !frozen; _cg.blocksRaycasts = !frozen; } } catch { }
    }

    void HideGame()
    {
        foreach (var g in MenuHooks.GameLists(_menu)) NativeKit.Hide(g);
        try
        {
            var all = _menu._allPreviews;
            if (all != null) foreach (var p in all) if (p != null && p.alpha != 0f) p.alpha = 0f;
        }
        catch { }
    }

    public void SetMenuTitle(string title)
    {
        _menuTitle = title ?? "World Tour";
        ApplyTitle();
    }

    void ApplyTitle()
    {
        try
        {
            if (_titleText != null && _titleText.text == _menuTitle) return;
            _menu?._subMenuTitle?.SetTextDirectly(_menuTitle);
        }
        catch { }
    }

    // ------------------------------------------------------------------ rows

    void ClearRows()
    {
        foreach (var r in _rows)
        {
            try { if (r.Nav != null) MenuHooks.Handlers.Remove(r.Nav.Pointer); } catch { }
            try { if (NativeKit.Alive(r.Go)) { r.Go.SetActive(false); UnityEngine.Object.Destroy(r.Go); } } catch { }
        }
        _rows.Clear();
        _lastSelected = _pendingSelect = null;
    }

    public void Begin(string menuTitle)
    {
        if (!IsOpen) throw new InvalidOperationException("page not open");
        ClearRows();
        SetMenuTitle(menuTitle);
        _top = 0;
    }

    public Row Button(string key, string label, Action press, Action selected = null, bool locked = false, Action lockedPress = null)
    {
        var go = UnityEngine.Object.Instantiate(_buttonTpl, _list);
        go.name = NativeKit.Prefix + "Row_" + key;
        var nav = go.GetComponent<SubmittableNavigatable>() ?? go.GetComponentInChildren<SubmittableNavigatable>(true) ?? throw new InvalidOperationException("row has no navigatable");
        var row = new Row { Key = key, Label = label, Go = go, Nav = nav, Press = press, Selected = selected, Locked = locked, LockedPress = lockedPress };
        NativeKit.SetLabel(go, label);
        MenuHooks.Handlers[nav.Pointer] = () => Invoke(row);
        _rows.Add(row);
        return row;
    }

    /// <summary>A choice between <paramref name="values"/>; left/right (or a press) asks <paramref name="change"/> for the new value.</summary>
    public Row Choice(string key, string label, List<string> values, int value, Func<int, int, int> change, Action selected = null)
    {
        if (values == null || values.Count == 0) values = new List<string> { "-" };
        value = Math.Clamp(value, 0, values.Count - 1);
        var tpl = _carouselFailed ? null : CarouselTemplate();
        if (tpl != null)
        {
            GameObject go = null;
            try
            {
                go = UnityEngine.Object.Instantiate(tpl, _list);
                go.name = NativeKit.Prefix + "Choice_" + key;
                var f = go.GetComponentInChildren<CarouselField>(true) ?? throw new InvalidOperationException("carousel clone has no field");
                SetRowLabel(go, label, f._valueText);
                f._disableLocalization = true;
                f._localizationPrefix = null;
                // No press handler: the game's own Submit starts editing (left/right then change the value, which
                // Update picks up); the clone's events are empty, so nothing else happens.
                var row = new Row { Key = key, Label = label, Go = go, Nav = f, Selected = selected, IsChoice = true, Carousel = f, Values = values, Value = value, Change = change };
                _rows.Add(row);
                return row;
            }
            catch (Exception e)
            {
                Plugin.L.LogWarning("World Tour page: carousel row failed (" + e.Message + "); choices are buttons from now on");
                _carouselFailed = true;
                try { if (go != null) UnityEngine.Object.DestroyImmediate(go); } catch { }
            }
        }
        var b = Button(key, ChoiceText(label, values, value), null, selected);
        b.IsChoice = true; b.Values = values; b.Value = value; b.Change = change; b.Label = label;
        b.Press = () => Step(b, 1);
        return b;
    }

    static string ChoiceText(string label, List<string> values, int value) => $"{label}:  < {values[Math.Clamp(value, 0, values.Count - 1)]} >";

    /// <summary>Label of a cloned settings row (its name text, not the value text).</summary>
    static void SetRowLabel(GameObject go, string text, TMP_Text valueText)
    {
        TMP_Text target = null;
        var loc = go.GetComponentInChildren<SettingFieldLocalizer>(true);
        if (loc != null) { target = loc._nameText; UnityEngine.Object.DestroyImmediate(loc); }
        foreach (var lt in go.GetComponentsInChildren<LocalizeText>(true))
        {
            var tt = lt.GetComponent<TMP_Text>();
            if (valueText != null && tt != null && tt.Pointer == valueText.Pointer) { lt.enabled = false; continue; }
            if (target == null || (tt != null && tt.Pointer == target.Pointer))
            {
                lt.SetTextDirectly(text);
                lt.enabled = false;
                if (target == null) target = tt;
            }
            else lt.enabled = false;
        }
        target ??= go.GetComponentsInChildren<TMP_Text>(true).FirstOrDefault(t => valueText == null || t.Pointer != valueText.Pointer);
        if (target == null) throw new InvalidOperationException("no label text in the carousel row");
        target.text = text;
    }

    /// <summary>Places the rows (a window around <paramref name="selectKey"/>, or the first row) and selects it.</summary>
    public void End(string selectKey = null)
    {
        int target = selectKey == null ? -1 : _rows.FindIndex(r => r.Key == selectKey);
        if (target < 0) target = _rows.FindIndex(r => !r.Locked);
        if (target < 0) target = 0;
        _top = ListWindow.Top(_rows.Count, _visible, 0, target);
        ApplyWindow(force: true);
        _pendingSelect = _rows.Count > target ? _rows[target] : null;
        _pendingTries = 0;
        TrySelect();
        if (_pendingSelect == null && _rows.Count > target) Selected(_rows[target]);
    }

    void ApplyWindow(bool force = false)
    {
        bool changed = false;
        for (int i = 0; i < _rows.Count; i++)
        {
            var r = _rows[i];
            bool show = i >= _top && i < _top + _visible;
            if (r.Go.activeSelf != show || force)
            {
                if (r.Go.activeSelf != show) { r.Go.SetActive(show); changed = true; }
                if (show) InitRow(r);
            }
        }
        if (changed || force) NativeKit.RefreshNav(_rows.Count > 0 ? _rows[0].Go : _root);
    }

    /// <summary>Things that need the row active (carousel values, lock state).</summary>
    void InitRow(Row r)
    {
        if (r.Inited) { try { r.Nav.SetLocked(r.Locked); } catch { } return; }
        r.Inited = true;
        if (r.Carousel != null)
        {
            r.Carousel.SetValueKeysWithoutNotify(NativeKit.List(r.Values));
            r.Carousel.SetValueWithoutNotify(r.Value);
            try
            {
                // Same width as the list's buttons.
                var bt = _buttonTpl.GetComponent<RectTransform>();
                var rt = r.Go.GetComponent<RectTransform>();
                if (bt != null && rt != null && bt.rect.width > 10) rt.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, bt.rect.width);
            }
            catch { }
        }
        try { r.Nav.SetLocked(r.Locked); } catch { }
    }

    void TrySelect()
    {
        var r = _pendingSelect;
        if (r == null) return;
        try
        {
            if (!r.Go.activeInHierarchy) return;
            _group.SelectNavigatable(r.Nav, true, SelectionOrigin.Programmatically);
            if (r.Nav.Selected) { _pendingSelect = null; Selected(r); }
        }
        catch { }
        if (++_pendingTries > 30 && _pendingSelect != null) { _pendingSelect = null; Selected(r); }
    }

    void Selected(Row r)
    {
        _lastSelected = r;
        r?.Selected?.Invoke();
    }

    void Invoke(Row row)
    {
        if (!IsOpen || _frozen) return;
        if (row.Locked)
        {
            NativeKit.Sound(error: true);
            row.LockedPress?.Invoke();
            return;
        }
        if (!row.IsChoice) NativeKit.Sound();
        row.Press?.Invoke();
    }

    void Step(Row row, int step)
    {
        int old = row.Value;
        int now = row.Change == null ? ListWindow.Wrap(old + step, row.Values.Count) : row.Change(old, step);
        now = Math.Clamp(now, 0, row.Values.Count - 1);
        if (now == old && row.Carousel == null) NativeKit.Sound(error: true);
        SetValue(row, now);
        row.Selected?.Invoke();
    }

    void SetValue(Row row, int value)
    {
        row.Value = value;
        if (row.Carousel != null)
        {
            if (row.Inited && row.Carousel.Value != value) row.Carousel.SetValueWithoutNotify(value);
        }
        else NativeKit.SetLabel(row.Go, ChoiceText(row.Label, row.Values, value));
    }

    Row Find(string key) => _rows.FirstOrDefault(r => r.Key == key);

    public void SetChoice(string key, int value)
    {
        var r = Find(key);
        if (r?.IsChoice == true) SetValue(r, Math.Clamp(value, 0, r.Values.Count - 1));
    }

    public void SetLabel(string key, string label)
    {
        var r = Find(key);
        if (r == null || r.IsChoice) return;
        r.Label = label;
        NativeKit.SetLabel(r.Go, label);
    }

    public void SetLocked(string key, bool locked)
    {
        var r = Find(key);
        if (r == null) return;
        r.Locked = locked;
        try { if (r.Go.activeInHierarchy) r.Nav.SetLocked(locked); } catch { }
    }

    public void Select(string key)
    {
        int i = _rows.FindIndex(r => r.Key == key);
        if (i < 0) return;
        _top = ListWindow.Top(_rows.Count, _visible, _top, i);
        ApplyWindow();
        _pendingSelect = _rows[i];
        _pendingTries = 0;
        TrySelect();
    }

    public string SelectedKey => _lastSelected?.Key;

    // ------------------------------------------------------------------ info panel

    public void Info(string title, string header, string body, Texture2D map)
    {
        if (_title == null) return;
        _title.text = title ?? "";
        _header.text = header ?? "";
        _body.text = body ?? "";
        bool show = map != null;
        if (show && (_map.texture == null || _map.texture.Pointer != map.Pointer)) _map.texture = map;
        if (_map.gameObject.activeSelf != show) { _map.gameObject.SetActive(show); LayoutInfo(); }
    }

    public void Status(string text, bool error)
    {
        _statusText = text ?? "";
        _statusError = error;
        _statusAt = Time.unscaledTime;
        if (_status == null) return;
        _status.text = _statusText;
        _status.color = error ? new Color(1f, 0.55f, 0.45f) : new Color(0.6f, 1f, 0.7f);
    }

    Camera CanvasCamera()
    {
        var canvas = _root != null ? _root.GetComponentInParent<Canvas>() : null;
        if (canvas == null) return null;
        canvas = canvas.rootCanvas;
        return canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
    }

    static Il2CppStructArray<Vector3> Corners(RectTransform rt)
    {
        var c = new Il2CppStructArray<Vector3>(4);
        rt.GetWorldCorners(c);
        return c;
    }

    Vector2 ToScreen(Vector3 world, Camera cam) => cam == null ? new Vector2(world.x, world.y) : RectTransformUtility.WorldToScreenPoint(cam, world);

    /// <summary>Puts the info panel to the right of the list (screen fractions, converted into the menu's space).</summary>
    void PlaceInfo(RectTransform firstRow)
    {
        var parent = _info.transform.parent?.TryCast<RectTransform>();
        if (parent == null) return;
        var cam = CanvasCamera();
        float sw = Screen.width, sh = Screen.height;
        float left = sw * 0.40f;
        if (firstRow != null)
        {
            var c = Corners(firstRow);
            float right = Math.Max(ToScreen(c[2], cam).x, ToScreen(c[3], cam).x);
            if (right > 0) left = Math.Clamp(right + sw * 0.03f, sw * 0.30f, sw * 0.52f);
        }
        // Stay inside the menu's own frame (the parent panel), not the whole screen: the area to its right is
        // background art and player cards.
        float rightEdge = sw * 0.97f, bottom = sh * BottomFrac, top = sh * TopFrac;
        try
        {
            var pc = Corners(parent);
            float px0 = float.MaxValue, px1 = float.MinValue, py0 = float.MaxValue, py1 = float.MinValue;
            for (int i = 0; i < 4; i++) { var q = ToScreen(pc[i], cam); px0 = Math.Min(px0, q.x); px1 = Math.Max(px1, q.x); py0 = Math.Min(py0, q.y); py1 = Math.Max(py1, q.y); }
            if (px1 - left > sw * 0.18f && px1 < sw * 0.99f) rightEdge = px1 - sw * 0.012f;
            if (py1 - py0 > sh * 0.3f) { bottom = Math.Max(bottom, py0 + sh * 0.01f); top = Math.Min(top, py1 - sh * 0.01f); }
            // Best reference: the game's own preview cards, which fill the menu's right-hand area.
            try
            {
                float best = 0, bx0 = 0, bx1 = 0, by0 = 0, by1 = 0;
                var previews = _menu?._allPreviews;
                if (previews != null)
                    foreach (var cg in previews)
                    {
                        var prt = cg == null ? null : cg.transform.TryCast<RectTransform>();
                        if (prt == null) continue;
                        var qc = Corners(prt);
                        float x0 = float.MaxValue, x1 = float.MinValue, y0 = float.MaxValue, y1 = float.MinValue;
                        for (int i = 0; i < 4; i++) { var q = ToScreen(qc[i], cam); x0 = Math.Min(x0, q.x); x1 = Math.Max(x1, q.x); y0 = Math.Min(y0, q.y); y1 = Math.Max(y1, q.y); }
                        float area = (x1 - x0) * (y1 - y0);
                        if (x1 - x0 > sw * 0.15f && y1 - y0 > sh * 0.25f && x1 <= sw * 1.01f && area > best) { best = area; bx0 = x0; bx1 = x1; by0 = y0; by1 = y1; }
                    }
                if (best > 0)
                {
                    left = Math.Max(left, bx0); rightEdge = bx1 - sw * 0.01f; bottom = by0 + sh * 0.01f; top = by1 - sh * 0.01f;
                    if (rightEdge - left < sw * 0.18f) left = Math.Max(bx0, rightEdge - sw * 0.3f);
                    if (!_frameLogged) Plugin.L.LogInfo($"World Tour page: using the preview card area x {bx0:F0}-{bx1:F0}, y {by0:F0}-{by1:F0}");
                }
            }
            catch { }
            if (!_frameLogged) { _frameLogged = true; Plugin.L.LogInfo($"World Tour page: menu frame x {px0:F0}-{px1:F0}, y {py0:F0}-{py1:F0} (screen {sw}x{sh}); info panel x {left:F0}-{rightEdge:F0}"); }
        }
        catch { }
        RectTransformUtility.ScreenPointToLocalPointInRectangle(parent, new Vector2(left, bottom), cam, out var a);
        RectTransformUtility.ScreenPointToLocalPointInRectangle(parent, new Vector2(rightEdge, top), cam, out var b);
        _infoRt.anchorMin = _infoRt.anchorMax = parent.pivot;
        _infoRt.pivot = Vector2.zero;
        _infoRt.anchoredPosition = a;
        _infoRt.sizeDelta = new Vector2(Math.Max(100, b.x - a.x), Math.Max(100, b.y - a.y));
        LayoutInfo();
    }

    static void Put(RectTransform rt, float x, float y, float w, float h)
    {
        rt.anchorMin = rt.anchorMax = Vector2.zero;
        rt.pivot = Vector2.zero;
        rt.anchoredPosition = new Vector2(x, y);
        rt.sizeDelta = new Vector2(Math.Max(1, w), Math.Max(1, h));
    }

    void LayoutInfo()
    {
        float W = _infoRt.sizeDelta.x, H = _infoRt.sizeDelta.y;
        if (W <= 0 || H <= 0) return;
        float p = Math.Max(10, W * 0.035f), y = H - p;
        float titleH = H * 0.075f, headH = H * 0.05f, statusH = H * 0.05f;
        Put(_title.rectTransform, p, y - titleH, W - 2 * p, titleH); y -= titleH + H * 0.008f;
        Put(_header.rectTransform, p, y - headH, W - 2 * p, headH); y -= headH + H * 0.015f;
        if (_map.gameObject.activeSelf)
        {
            float mw = W - 2 * p, mh = mw * MapView.TexH / MapView.TexW;
            if (mh > H * 0.48f) { mh = H * 0.48f; mw = mh * MapView.TexW / MapView.TexH; }
            Put(_mapRt, (W - mw) / 2, y - mh, mw, mh);
            y -= mh + H * 0.02f;
        }
        Put(_status.rectTransform, p, p * 0.6f, W - 2 * p, statusH);
        float bodyBottom = p * 0.6f + statusH + H * 0.01f;
        Put(_body.rectTransform, p, bodyBottom, W - 2 * p, y - bodyBottom);
        _title.enableAutoSizing = true; _title.fontSizeMax = titleH * 0.8f; _title.fontSizeMin = titleH * 0.4f;
        _header.enableAutoSizing = true; _header.fontSizeMax = headH * 0.68f; _header.fontSizeMin = headH * 0.4f;
        _status.enableAutoSizing = true; _status.fontSizeMax = statusH * 0.6f; _status.fontSizeMin = statusH * 0.35f;
        _body.enableAutoSizing = true; _body.fontSizeMax = H * 0.034f; _body.fontSizeMin = H * 0.017f;
    }

    // ------------------------------------------------------------------ dialogs (the game's own)

    public bool DialogOpen
    {
        get { try { return _menu?._dialogManager?.IsDialogOpen == true; } catch { return false; } }
    }

    /// <summary>The game's text entry dialog. Returns false when it can't be shown.</summary>
    public bool AskText(string header, string description, string current, Action<string> done)
    {
        var dm = _menu?._dialogManager;
        if (dm == null) return false;
        var ok = DelegateSupport.ConvertDelegate<Il2CppSystem.Action<TextEntryDialog>>(new Action<TextEntryDialog>(d =>
        {
            string s = null;
            try { s = d.InputField?.text; } catch { }
            try { d.Dismiss(); } catch { }
            NativeKit.Post(() => done(s));
        }));
        var cancel = DelegateSupport.ConvertDelegate<Il2CppSystem.Action<TextEntryDialog>>(new Action<TextEntryDialog>(d => { try { d.Dismiss(); } catch { } }));
        var dlg = dm.SpawnTextEntryDialog(header, description, current ?? "", "OK", ok, "Cancel", cancel);
        if (dlg == null) return false;
        try { if (dlg.InputField != null) { dlg.InputField.text = current ?? ""; dlg.InputField.characterLimit = 40; } } catch { }
        return true;
    }

    /// <summary>The game's two-button dialog. Returns false when it can't be shown.</summary>
    public bool Confirm(string header, string description, string yes, string no, Action onYes)
    {
        var dm = _menu?._dialogManager;
        if (dm == null) return false;
        var y = DelegateSupport.ConvertDelegate<Il2CppSystem.Action<Dialog>>(new Action<Dialog>(d => { try { d.Dismiss(); } catch { } NativeKit.Post(onYes); }));
        var n = DelegateSupport.ConvertDelegate<Il2CppSystem.Action<Dialog>>(new Action<Dialog>(d => { try { d.Dismiss(); } catch { } }));
        return dm.SpawnTwoButtonDialog(header, description, yes, y, no, n) != null;
    }

    // ------------------------------------------------------------------ per frame

    public void RequestBack()
    {
        float now = Time.unscaledTime;
        if (!IsOpen || _frozen || now - _lastBack < 0.25f || now - _openedAt < 0.2f) return;
        if (now < _editingUntil || EditingNow()) return;   // B / Esc stopped a carousel edit, not the page
        _lastBack = now;
        NativeKit.Post(() => { if (IsOpen) Back(); });
    }

    /// <summary>Per frame while open. Throws on failure (the controller falls back to the classic overlay).</summary>
    public void Update()
    {
        if (!IsOpen) return;
        if (!NativeKit.Alive(_root) || !NativeKit.Alive(_menu) || !_menu.isActiveAndEnabled) { MenuGone(); Gone(); return; }
        HideGame();
        if (_cg.alpha != 1f) _cg.alpha = 1f;
        ApplyTitle();
        float now = Time.unscaledTime;

        bool dialog = DialogOpen;
        if (dialog) _dialogWasOpen = true;
        else if (_dialogWasOpen)
        {
            _dialogWasOpen = false;
            _dialogClosedAt = now;
            if (_lastSelected != null && NativeKit.Alive(_lastSelected.Go)) { _pendingSelect = _lastSelected; _pendingTries = 0; }
        }
        if (_pendingSelect != null) TrySelect();

        // Measure once the rows are laid out: info panel position and how many rows fit.
        var firstActive = _rows.FirstOrDefault(r => r.Go.activeInHierarchy)?.Go.GetComponent<RectTransform>();
        if (!_geomDone && firstActive != null && firstActive.rect.height > 1 && now - _openedAt > 0.05f) { PlaceInfo(firstActive); _geomDone = true; }
        if (!_measured && now - _openedAt > 0.1f) Measure();

        // Selection: keep it inside the window, tell the screen.
        int sel = -1;
        for (int i = 0; i < _rows.Count; i++)
        {
            var r = _rows[i];
            if (r.Go.activeSelf && r.Nav.Selected) { sel = i; break; }
        }
        if (sel >= 0)
        {
            int top = ListWindow.Top(_rows.Count, _visible, _top, sel);
            if (top != _top) { _top = top; ApplyWindow(); }
            if (!ReferenceEquals(_rows[sel], _lastSelected)) Selected(_rows[sel]);
        }

        // Carousel choices: the game changed the value (left/right, its arrows).
        foreach (var r in _rows.ToList())
        {
            if (r.Carousel == null || !r.Inited || !_rows.Contains(r) || !NativeKit.Alive(r.Go) || !r.Go.activeInHierarchy) continue;
            int v = r.Carousel.Value;
            if (v != r.Value) Step(r, ListWindow.StepOf(r.Value, v, r.Values.Count));
        }

        if (EditingNow()) _editingUntil = now + 0.25f;
        if (_frozen || Suspended || dialog || now - _dialogClosedAt < 0.3f) return;

        // Button choices: left/right while selected.
        var cur = sel >= 0 ? _rows[sel] : null;
        if (cur != null && cur.IsChoice && cur.Carousel == null)
        {
            int h = NativeKit.Horizontal();
            if (h != 0) { NativeKit.Sound(); Step(cur, h); }
        }

        if (now - _openedAt > 0.3f && NativeKit.BackPressed()) RequestBack();

        if (_map.gameObject.activeInHierarchy && NativeKit.MouseClicked(out var pos))
        {
            if (RectTransformUtility.ScreenPointToLocalPointInRectangle(_mapRt, pos, CanvasCamera(), out var lp))
            {
                var rr = _mapRt.rect;
                float u = (lp.x - rr.x) / rr.width, v = 1f - (lp.y - rr.y) / rr.height;
                if (u >= 0 && u <= 1 && v >= 0 && v <= 1) MapClicked(new Vector2(u, v));
            }
        }

        if (_status != null && !_statusError && _statusText.Length > 0 && now - _statusAt > 15f) { _statusText = ""; _status.text = ""; }
        if (EditingNow()) _editingUntil = now + 0.25f;
    }

    bool EditingNow()
    {
        foreach (var r in _rows)
        {
            try { if (r.Carousel != null && r.Inited && r.Go.activeInHierarchy && r.Nav.Editing) return true; } catch { }
        }
        return false;
    }

    /// <summary>How many rows fit between the list's first row and the bottom of the screen.</summary>
    void Measure()
    {
        var active = _rows.Where(r => r.Go.activeInHierarchy).Select(r => r.Go.GetComponent<RectTransform>()).Where(rt => rt != null && rt.rect.height > 1).ToList();
        if (active.Count == 0) return;
        _measured = true;
        int fixedRows = Plugin.ListRows.Value;
        int old = _visible;
        if (fixedRows > 0) _visible = fixedRows;
        else
        {
            var cam = CanvasCamera();
            var c0 = Corners(active[0]);
            float top = Math.Max(ToScreen(c0[1], cam).y, ToScreen(c0[2], cam).y);
            float h = Math.Abs(ToScreen(c0[1], cam).y - ToScreen(c0[0], cam).y);
            float pitch = h * 1.12f;
            if (active.Count >= 2)
            {
                var c1 = Corners(active[1]);
                float d = Math.Abs(ToScreen(c0[0], cam).y - ToScreen(c1[0], cam).y);
                if (d > 1) pitch = d;
            }
            if (pitch < 4) return;
            float avail = Math.Min(top, Screen.height * TopFrac) - Screen.height * BottomFrac;
            _visible = Math.Clamp((int)Math.Floor(avail / pitch), 4, 24);
        }
        if (_visible != old)
        {
            int sel = _rows.FindIndex(r => ReferenceEquals(r, _lastSelected));
            _top = ListWindow.Top(_rows.Count, _visible, _top, Math.Max(0, sel));
            ApplyWindow();
            Plugin.L.LogInfo($"World Tour page: {_visible} rows fit");
        }
    }
}
