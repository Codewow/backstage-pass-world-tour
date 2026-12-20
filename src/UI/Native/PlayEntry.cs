using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using RebirthClient.Common.Localization;
using RebirthClient.Common.Menu;
using TMPro;
using UnityEngine;
using MainMenuT = RebirthClient.Menu.MainMenu.MainMenu;

namespace BackstagePass.WorldTour.UI.Native;

/// <summary>
/// Hooks on the game's Home Screen (MainMenu) shared by the Play-menu entry and the native World Tour page.
/// All hooks take only __instance, a class argument or ref bool __result (no structs, generics or __args).
///  - postfix MainMenu.OnEnable: remember the menu, add the "World Tour" entry to the Play submenu.
///  - prefix MainMenu.OnDisable: the page is closed when the Home Screen goes away (song launch, other pages).
///  - prefix MainMenu.SetActiveSubMenu: while the page is open, the game's own submenu switches are blocked (one
///    step back in World Tour when they come from a back press); World Tour's own calls pass (Redirecting).
///  - prefix MainMenu.ShowPreview: no stale preview while our entry is selected or the page is open.
///  - prefix SubmittableNavigatable.Submit: presses on our clones (controller, keyboard and mouse all end up here)
///    run our handler; the original (whose events were emptied anyway) is skipped.
/// The Backstage Pass Mod Manager hooks the same MainMenu methods under its own Harmony id. Both sides only act on
/// their own objects/state and pass everything else through, so they don't interfere.
/// </summary>
internal static class MenuHooks
{
    public static bool Failed { get; private set; }
    /// <summary>The Home Screen that was enabled last (null when gone).</summary>
    public static MainMenuT Menu { get; private set; }
    public static readonly Dictionary<IntPtr, Action> Handlers = new();
    /// <summary>True while World Tour itself switches the game's submenus.</summary>
    public static bool Redirecting;

    /// <summary>Set by the native page.</summary>
    public static Func<bool> PageOpen = () => false;
    public static Action BackRequested = () => { };
    public static Action MenuDisabled = () => { };
    public static Action<MainMenuT> MenuEnabled = _ => { };

    public static void Apply(Harmony h)
    {
        try
        {
            var mm = typeof(MainMenuT);
            Patch(h, AccessTools.Method(mm, nameof(MainMenuT.OnEnable)), postfix: nameof(OnEnablePostfix));
            Patch(h, AccessTools.Method(mm, nameof(MainMenuT.OnDisable)), prefix: nameof(OnDisablePrefix));
            Patch(h, AccessTools.Method(mm, nameof(MainMenuT.SetActiveSubMenu)), prefix: nameof(SetActiveSubMenuPrefix));
            Patch(h, AccessTools.Method(mm, nameof(MainMenuT.ShowPreview)), prefix: nameof(ShowPreviewPrefix));
            Patch(h, AccessTools.Method(typeof(SubmittableNavigatable), nameof(SubmittableNavigatable.Submit)), prefix: nameof(SubmitPrefix));
            Plugin.L.LogInfo("Home Screen hooks installed (Play > World Tour)");
        }
        catch (Exception e) { Fail("installing the Home Screen hooks", e); }
    }

    static void Patch(Harmony h, System.Reflection.MethodBase m, string prefix = null, string postfix = null)
    {
        if (m == null) throw new MissingMethodException("Home Screen hook target not found");
        h.Patch(m, prefix: prefix == null ? null : new HarmonyMethod(typeof(MenuHooks), prefix),
                   postfix: postfix == null ? null : new HarmonyMethod(typeof(MenuHooks), postfix));
    }

    public static void Fail(string what, Exception e)
    {
        if (!Failed) Plugin.L.LogError($"World Tour Home Screen integration disabled ({what} failed); {Plugin.Hotkey.Value} and the classic overlay keep working. {e}");
        Failed = true;
        Handlers.Clear();
        try { PlayEntry.Remove(); } catch { }
        try { Disabled(); } catch { }
    }

    /// <summary>Called once when the integration is disabled (the page tears itself down).</summary>
    public static Action Disabled = () => { };

    static void OnEnablePostfix(Il2CppObjectBase __instance)
    {
        if (Failed || __instance == null) return;
        try
        {
            Menu = __instance.Cast<MainMenuT>();
            _enabledAt = Time.unscaledTime;
            if (Plugin.PlayMenuEntry.Value) PlayEntry.Inject(Menu);
            MenuEnabled(Menu);
        }
        catch (Exception e) { Fail("adding the Play menu entry", e); }
    }

    static void OnDisablePrefix()
    {
        if (Failed) return;
        try { if (PageOpen()) MenuDisabled(); }
        catch (Exception e) { Fail("leaving the Home Screen", e); }
    }

    static bool SetActiveSubMenuPrefix()
    {
        if (Redirecting || Failed) return true;
        try
        {
            if (!PageOpen()) return true;
            // The game switching lists under the page: blocked. If it came from a back press, it is one step back.
            if (NativeKit.BackPressed()) NativeKit.Post(BackRequested);
            return false;
        }
        catch (Exception e) { Fail("handling a submenu change", e); return true; }
    }

    static bool ShowPreviewPrefix(CanvasGroup __0)
    {
        if (Failed) return true;
        try
        {
            if (PageOpen()) return false;
            if (PlayEntry.Selected && !PlayEntry.IsOurPreview(__0)) return false;
        }
        catch { }
        return true;
    }

    static bool SubmitPrefix(Il2CppObjectBase __instance, ref bool __result)
    {
        if (Failed || __instance == null || Handlers.Count == 0) return true;
        try
        {
            if (!Handlers.TryGetValue(__instance.Pointer, out var act)) return true;
            __result = true;
            NativeKit.Post(act);
            return false;
        }
        catch (Exception e) { Fail("handling a menu press", e); return true; }
    }

    static float _enabledAt = -100;

    /// <summary>The Home Screen is shown and has finished starting up (its Start() switches lists itself).</summary>
    public static bool MenuReady
    {
        get
        {
            if (!MenuVisible || Time.unscaledTime - _enabledAt < 0.4f) return false;
            try { return Menu._started; } catch { return true; }
        }
    }

    /// <summary>True while the Home Screen is on screen and usable.</summary>
    public static bool MenuVisible
    {
        get
        {
            try { return !Failed && NativeKit.Alive(Menu) && Menu.isActiveAndEnabled; }
            catch { return false; }
        }
    }

    /// <summary>The game's four Home Screen lists.</summary>
    public static IEnumerable<CanvasGroup> GameLists(MainMenuT m)
    {
        if (m == null) yield break;
        CanvasGroup a = null, b = null, c = null, d = null;
        try { a = m._mainSubMenu; b = m._playSubMenu; c = m._campaignSubMenu; d = m._trainingSubMenu; } catch { }
        foreach (var g in new[] { a, b, c, d }) if (g != null) yield return g;
    }
}

/// <summary>
/// The "World Tour" entry in Home Screen > Play, right below the game's own Tour entry: a clone of that entry with
/// its events emptied, plus a clone of its preview card (art replaced by the World Tour map, our description).
/// </summary>
internal static class PlayEntry
{
    const string EntryName = NativeKit.Prefix + "PlayEntry";
    const string PreviewName = NativeKit.Prefix + "PlayPreview";

    static GameObject _button;
    static SubmittableNavigatable _nav;
    static CanvasGroup _preview;
    static TMP_Text _previewText;
    static UnityEngine.UI.Image _previewArt;
    static Sprite _sprite;
    static bool _wasSelected;
    static CanvasGroup _hidden;

    /// <summary>Opens World Tour (set by the controller).</summary>
    public static Action Open = () => { };
    /// <summary>Description shown in the preview card (set by the controller).</summary>
    public static Func<string> Description = () => "";
    /// <summary>Map picture for the preview card (set by the controller; may return null).</summary>
    public static Func<Texture2D> PreviewMap = () => null;

    public static bool Selected
    {
        get
        {
            try { return NativeKit.Alive(_nav) && _nav.Selected && _button.activeInHierarchy; }
            catch { return false; }
        }
    }

    public static bool IsOurPreview(CanvasGroup cg)
    {
        try { return cg != null && NativeKit.Alive(_preview) && cg.Pointer == _preview.Pointer; } catch { return false; }
    }

    public static SubmittableNavigatable Entry => NativeKit.Alive(_nav) ? _nav : null;

    public static void Remove()
    {
        try { if (NativeKit.Alive(_button)) UnityEngine.Object.Destroy(_button); } catch { }
        try { if (NativeKit.Alive(_preview)) UnityEngine.Object.Destroy(_preview.gameObject); } catch { }
        _button = null; _nav = null; _preview = null; _previewText = null; _previewArt = null;
    }

    public static void Inject(MainMenuT menu)
    {
        var play = menu._playSubMenu ?? throw new InvalidOperationException("MainMenu._playSubMenu is null");
        if (NativeKit.Alive(_button) && _button.transform.IsChildOf(play.transform)) return;   // still there
        var existing = play.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == EntryName);
        if (existing != null) UnityEngine.Object.Destroy(existing.gameObject);

        var buttons = play.GetComponentsInChildren<SubmittableNavigatable>(true)
            .Where(b => b != null && b.gameObject.activeSelf && !b.gameObject.name.StartsWith(NativeKit.Prefix, StringComparison.Ordinal)).ToList();
        if (buttons.Count == 0) throw new InvalidOperationException("no buttons in the Play submenu");

        // The game's Tour entry: its press opens the campaign (tour) submenu.
        string how = "submit action";
        var tour = buttons.FirstOrDefault(b => NativeKit.PersistentCalls(b.gameObject).Any(c => c.method != null && c.method.IndexOf("Campaign", StringComparison.OrdinalIgnoreCase) >= 0));
        if (tour == null)
        {
            how = "label key";
            tour = buttons.FirstOrDefault(b => { var k = NativeKit.LocalizationKey(b.gameObject) ?? ""; return k.IndexOf("tour", StringComparison.OrdinalIgnoreCase) >= 0 || k.IndexOf("campaign", StringComparison.OrdinalIgnoreCase) >= 0; });
        }
        if (tour == null) { how = "fallback (last entry)"; tour = buttons[buttons.Count - 1]; }

        _button = NativeKit.CloneClean(tour.gameObject, EntryName);
        foreach (var gate in _button.GetComponentsInChildren<Component>(true).Where(c => c != null && c.GetIl2CppType().Name == "PartyButtonLoginGate").ToList())
            UnityEngine.Object.DestroyImmediate(gate);
        NativeKit.SetLabel(_button, "World Tour");
        NativeKit.Place(_button, tour.transform.parent, tour.transform.GetSiblingIndex() + 1);
        _nav = _button.GetComponent<SubmittableNavigatable>() ?? throw new InvalidOperationException("entry clone has no navigatable");
        try { _nav.SetLocked(false); } catch { }
        MenuHooks.Handlers[_nav.Pointer] = () => { NativeKit.Sound(); Open(); };
        NativeKit.RefreshNav(_button);

        // Its preview card: the CanvasGroup the Tour entry shows when selected.
        _preview = null;
        try
        {
            var src = NativeKit.PersistentCalls(tour.gameObject)
                .Where(c => c.method == "ShowPreview" && c.arg != null).Select(c => c.arg.TryCast<CanvasGroup>()).FirstOrDefault(cg => cg != null);
            if (src == null) src = FirstPreview(menu);
            if (src != null) BuildPreview(menu, src);
        }
        catch (Exception e) { Plugin.L.LogWarning("Play menu: no World Tour preview card (" + e.Message + "); the stale preview is hidden instead"); _preview = null; }
        Plugin.L.LogInfo($"Play menu: added 'World Tour' below '{tour.name}' (found by {how}){(_preview != null ? ", with a preview card" : "")}");
    }

    static CanvasGroup FirstPreview(MainMenuT menu)
    {
        try { var all = menu._allPreviews; return all != null && all.Length > 0 ? all[0] : null; } catch { return null; }
    }

    static void BuildPreview(MainMenuT menu, CanvasGroup src)
    {
        var parent = src.transform.parent;
        var old = parent.Find(PreviewName);
        if (old != null) UnityEngine.Object.Destroy(old.gameObject);
        var go = NativeKit.CloneClean(src.gameObject, PreviewName);
        try
        {
            // Texts: a title-like key gets "World Tour", the rest our description.
            var texts = go.GetComponentsInChildren<TMP_Text>(true).ToList();
            TMP_Text title = null, desc = null;
            foreach (var t in texts)
            {
                var lt = t.GetComponent<LocalizeText>();
                string key = "";
                try { key = lt?._localizationKey ?? ""; } catch { }
                if (lt != null) lt.enabled = false;
                bool titleKey = key.IndexOf("title", StringComparison.OrdinalIgnoreCase) >= 0 || key.IndexOf("header", StringComparison.OrdinalIgnoreCase) >= 0 || key.IndexOf("name", StringComparison.OrdinalIgnoreCase) >= 0;
                if (titleKey && title == null) title = t;
                else if (desc == null || (t.text?.Length ?? 0) > (desc.text?.Length ?? 0)) desc = t;
            }
            if (desc == null && texts.Count > 0) desc = texts[texts.Count - 1];
            if (title == null && texts.Count > 1) title = texts.FirstOrDefault(t => desc == null || t.Pointer != desc.Pointer);
            foreach (var t in texts)
            {
                if (desc != null && t.Pointer == desc.Pointer) continue;
                if (title != null && t.Pointer == title.Pointer) { SetText(t, "World Tour"); continue; }
                SetText(t, "");
            }
            _previewText = desc;

            // Art: the largest picture below the card's root becomes the World Tour map.
            var rootRt = go.GetComponent<RectTransform>();
            float area = rootRt == null ? 0 : Math.Abs(rootRt.rect.width * rootRt.rect.height);
            _previewArt = go.GetComponentsInChildren<UnityEngine.UI.Image>(true)
                .Where(i => i != null && i.gameObject.Pointer != go.Pointer && i.sprite != null)
                .OrderByDescending(i => Math.Abs(i.rectTransform.rect.width * i.rectTransform.rect.height))
                .FirstOrDefault(i => area <= 0 || Math.Abs(i.rectTransform.rect.width * i.rectTransform.rect.height) >= area * 0.15f);

            NativeKit.Place(go, parent, src.transform.GetSiblingIndex() + 1, active: false);
            _preview = go.GetComponent<CanvasGroup>() ?? throw new InvalidOperationException("preview clone has no CanvasGroup");
            _preview.alpha = 0f;
            // Listed with the game's previews, so the game hides it with the others.
            var all = menu._allPreviews;
            if (all != null && !all.Any(p => p != null && p.Pointer == _preview.Pointer))
            {
                var n = new Il2CppReferenceArray<CanvasGroup>(all.Length + 1);
                for (int i = 0; i < all.Length; i++) n[i] = all[i];
                n[all.Length] = _preview;
                menu._allPreviews = n;
            }
        }
        catch { UnityEngine.Object.Destroy(go); throw; }
    }

    static void SetText(TMP_Text t, string s)
    {
        var lt = t.GetComponent<LocalizeText>();
        if (lt != null) { lt.SetTextDirectly(s); lt.enabled = false; }
        t.text = s;
    }

    /// <summary>Per frame: show our preview card when the entry becomes selected.</summary>
    public static void Update()
    {
        if (MenuHooks.Failed || !NativeKit.Alive(_button)) return;
        try
        {
            bool sel = Selected && !MenuHooks.PageOpen();
            if (sel && !_wasSelected) ShowPreview();
            if (!sel && _wasSelected && _hidden != null)
            {
                // We faded the previous card out by hand: put it back (the game skips ShowPreview for the current card).
                try { var cur = MenuHooks.Menu?._currentPreview; if (cur != null && cur.Pointer == _hidden.Pointer) _hidden.alpha = 1f; } catch { }
                _hidden = null;
            }
            _wasSelected = sel;
        }
        catch (Exception e) { MenuHooks.Fail("showing the World Tour preview", e); }
    }

    static void ShowPreview()
    {
        var menu = MenuHooks.Menu;
        if (menu == null) return;
        if (NativeKit.Alive(_preview))
        {
            try { if (_previewText != null) _previewText.text = Description(); } catch { }
            try
            {
                var tex = PreviewMap();
                if (tex != null && _previewArt != null)
                {
                    if (_sprite == null || _sprite.texture == null || _sprite.texture.Pointer != tex.Pointer)
                    {
                        _sprite = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), new Vector2(0.5f, 0.5f));
                        _sprite.hideFlags = HideFlags.HideAndDontSave;
                    }
                    _previewArt.sprite = _sprite;
                    _previewArt.preserveAspect = true;
                    _previewArt.color = Color.white;
                }
            }
            catch (Exception e) { Plugin.L.LogWarning("Preview map: " + e.Message); _previewArt = null; }
            bool already = false;
            try { already = IsOurPreview(menu._currentPreview); } catch { }
            menu.ShowPreview(_preview);
            if (already) { _preview.gameObject.SetActive(true); _preview.alpha = 1f; }   // the game skips its current card
        }
        else
        {
            // No card of our own: at least don't leave the previous entry's art up.
            try { var cur = menu._currentPreview; if (cur != null) { cur.alpha = 0f; _hidden = cur; } } catch { }
        }
    }
}
