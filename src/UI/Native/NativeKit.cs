using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Il2CppInterop.Runtime;
using RebirthClient.Common.Localization;
using RebirthClient.Common.Menu;
using TMPro;
using UnityEngine;
using UnityEngine.Events;

namespace BackstagePass.WorldTour.UI.Native;

/// <summary>
/// Helpers for building World Tour's UI out of the game's own menu objects. A clone is made under an inactive
/// holder (so none of its Awake/OnEnable run), stripped of every serialized and runtime UnityEvent listener (so it
/// can't call into the game's menus), and only then moved into place.
/// </summary>
internal static class NativeKit
{
    public const string Prefix = "BackstagePass.WorldTour.";

    static GameObject _holder;
    static readonly Queue<Action> Pending = new();

    /// <summary>An inactive, never-shown parent for fresh clones.</summary>
    public static Transform Holder
    {
        get
        {
            if (!Alive(_holder))
            {
                _holder = new GameObject(Prefix + "CloneHolder");
                _holder.SetActive(false);
                UnityEngine.Object.DontDestroyOnLoad(_holder);
                _holder.hideFlags = HideFlags.HideAndDontSave;
            }
            return _holder.transform;
        }
    }

    /// <summary>Runs an action on the next frame (from TourController.Update), outside the game's input handling.</summary>
    public static void Post(Action a) { lock (Pending) Pending.Enqueue(a); }

    static readonly List<(float at, Action a)> Timed = new();

    /// <summary>Runs an action once, <paramref name="seconds"/> (unscaled) from now, from TourController.Update.</summary>
    public static void PostAfter(float seconds, Action a) { lock (Timed) Timed.Add((Time.unscaledTime + seconds, a)); }

    public static void RunPosted()
    {
        List<Action> due = null;
        lock (Timed)
            for (int i = Timed.Count - 1; i >= 0; i--)
                if (Time.unscaledTime >= Timed[i].at) { (due ??= new()).Add(Timed[i].a); Timed.RemoveAt(i); }
        if (due != null) foreach (var a in due) Post(a);
        while (true)
        {
            Action a;
            lock (Pending) { if (Pending.Count == 0) return; a = Pending.Dequeue(); }
            try { a(); } catch (Exception e) { Plugin.L.LogError("World Tour menu action failed: " + e); }
        }
    }

    public static bool Alive(UnityEngine.Object o)
    {
        try { return o != null && o; } catch { return false; }
    }

    /// <summary>Clones <paramref name="template"/> inactive (under the holder) and empties all its UnityEvents.</summary>
    public static GameObject CloneClean(GameObject template, string name)
    {
        var go = UnityEngine.Object.Instantiate(template, Holder);
        go.name = name;
        try
        {
            ScrubEvents(go);
            return go;
        }
        catch
        {
            UnityEngine.Object.DestroyImmediate(go);
            throw;
        }
    }

    /// <summary>Moves a prepared clone into the menu (this is when its Awake/OnEnable run, if the menu is active).</summary>
    public static void Place(GameObject go, Transform parent, int siblingIndex, bool active = true)
    {
        go.transform.SetParent(parent, false);
        if (siblingIndex >= 0) go.transform.SetSiblingIndex(Math.Min(siblingIndex, parent.childCount - 1));
        else go.transform.SetAsLastSibling();
        go.SetActive(active);
    }

    // ------------------------------------------------------------------ UnityEvents

    /// <summary>Every UnityEvent held by a component (found through IL2CPP field metadata, so it covers any type).</summary>
    public static IEnumerable<UnityEventBase> EventsOf(Component c)
    {
        var baseClass = Il2CppClassPointerStore<UnityEventBase>.NativeClassPtr;
        if (baseClass == IntPtr.Zero) throw new InvalidOperationException("UnityEventBase class not found");
        var list = new List<UnityEventBase>();
        if (c == null) return list;
        IntPtr obj = c.Pointer;
        for (IntPtr k = IL2CPP.il2cpp_object_get_class(obj); k != IntPtr.Zero; k = IL2CPP.il2cpp_class_get_parent(k))
        {
            IntPtr iter = IntPtr.Zero, f;
            while ((f = IL2CPP.il2cpp_class_get_fields(k, ref iter)) != IntPtr.Zero)
            {
                if ((IL2CPP.il2cpp_field_get_flags(f) & 0x10) != 0) continue;   // static
                var t = IL2CPP.il2cpp_field_get_type(f);
                if (t == IntPtr.Zero) continue;
                var fk = IL2CPP.il2cpp_class_from_type(t);
                if (fk == IntPtr.Zero || !DerivesFrom(fk, baseClass)) continue;
                int off = (int)IL2CPP.il2cpp_field_get_offset(f);
                if (off <= 0) continue;
                IntPtr ev = Marshal.ReadIntPtr(obj + off);
                if (ev == IntPtr.Zero) continue;
                list.Add(new UnityEvent(ev));
            }
        }
        return list;
    }

    static bool DerivesFrom(IntPtr k, IntPtr b)
    {
        for (int depth = 0; k != IntPtr.Zero && depth < 32; depth++, k = IL2CPP.il2cpp_class_get_parent(k))
            if (k == b) return true;
        return false;
    }

    /// <summary>Empties every UnityEvent (persistent calls from the prefab and runtime listeners) in the object tree.</summary>
    public static void ScrubEvents(GameObject go)
    {
        foreach (var c in go.GetComponentsInChildren<Component>(true))
            foreach (var ev in EventsOf(c))
            {
                ev.RemoveAllListeners();
                if (ev.GetPersistentEventCount() > 0)
                {
                    ev.m_PersistentCalls.m_Calls.Clear();
                    ev.m_CallsDirty = true;
                }
                if (ev.GetPersistentEventCount() != 0) throw new InvalidOperationException("persistent menu event could not be cleared");
            }
    }

    /// <summary>The persistent (prefab) calls of the components on one object: method name and object argument.</summary>
    public static List<(string method, UnityEngine.Object arg)> PersistentCalls(GameObject go)
    {
        var list = new List<(string, UnityEngine.Object)>();
        foreach (var c in go.GetComponents<Component>())
            foreach (var ev in EventsOf(c))
            {
                var calls = ev.m_PersistentCalls?.m_Calls;
                if (calls == null) continue;
                for (int i = 0; i < calls.Count; i++)
                {
                    var pc = calls[i];
                    if (pc == null) continue;
                    UnityEngine.Object arg = null;
                    try { arg = pc.arguments?.unityObjectArgument; } catch { }
                    list.Add((pc.methodName, arg));
                }
            }
        return list;
    }

    // ------------------------------------------------------------------ labels and navigation

    /// <summary>Sets a cloned entry's text, bypassing localization (the LocalizeText is disabled so its Start() can't
    /// re-apply the template's key). Falls back to the first TMP text.</summary>
    public static void SetLabel(GameObject go, string text)
    {
        var loc = go.GetComponentInChildren<LocalizeText>(true);
        if (loc != null)
        {
            loc.SetTextDirectly(text);
            loc.enabled = false;
            var tt = loc.GetComponent<TMP_Text>();
            if (tt != null) tt.text = text;
            return;
        }
        var t = go.GetComponentInChildren<TMP_Text>(true) ?? throw new InvalidOperationException($"no label text in {go.name}");
        t.text = text;
    }

    public static string LocalizationKey(GameObject go)
    {
        try { return go.GetComponentInChildren<LocalizeText>(true)?._localizationKey; } catch { return null; }
    }

    public static void RefreshNav(GameObject child)
    {
        try { child.GetComponentInParent<HierarchicalNavGroup>(true)?.SetHierarchyDirty(); } catch { }
    }

    public static void Sound(bool error = false)
    {
        try
        {
            var s = MenuSoundEffects.FindOrWarn();
            if (s == null) return;
            if (error) s.PlayErrorSound(); else s.PlaySubmitSound();
        }
        catch { }
    }

    /// <summary>Forces a menu list hidden (the game's fade tweens can otherwise leave it drawn under ours).</summary>
    public static void Hide(CanvasGroup cg)
    {
        try
        {
            if (cg == null) return;
            if (cg.alpha != 0f) cg.alpha = 0f;
            if (cg.interactable) cg.interactable = false;
            if (cg.blocksRaycasts) cg.blocksRaycasts = false;
        }
        catch { }
    }

    public static void Unhide(CanvasGroup cg)
    {
        try { if (cg != null) { cg.interactable = true; cg.blocksRaycasts = true; } } catch { }
    }

    /// <summary>True when nothing above the object (CanvasGroups) hides it.</summary>
    public static bool Visible(GameObject go)
    {
        if (!Alive(go) || !go.activeInHierarchy) return false;
        foreach (var cg in go.GetComponentsInParent<CanvasGroup>(true))
            if (cg != null && cg.isActiveAndEnabled && cg.alpha < 0.05f) return false;
        return true;
    }

    // ------------------------------------------------------------------ input (fallback polling)

    static bool _stickLeft, _stickRight;

    /// <summary>Escape / gamepad B this frame.</summary>
    public static bool BackPressed()
    {
        try
        {
            var kb = UnityEngine.InputSystem.Keyboard.current;
            var gp = UnityEngine.InputSystem.Gamepad.current;
            return (kb != null && kb.escapeKey.wasPressedThisFrame) || (gp != null && gp.buttonEast.wasPressedThisFrame);
        }
        catch { return false; }
    }

    /// <summary>-1/+1 for left/right this frame (arrow keys, d-pad, left stick), else 0.</summary>
    public static int Horizontal()
    {
        try
        {
            int d = 0;
            var kb = UnityEngine.InputSystem.Keyboard.current;
            if (kb != null) { if (kb.leftArrowKey.wasPressedThisFrame) d = -1; else if (kb.rightArrowKey.wasPressedThisFrame) d = 1; }
            var gp = UnityEngine.InputSystem.Gamepad.current;
            if (gp != null && d == 0)
            {
                if (gp.dpad.left.wasPressedThisFrame) d = -1;
                else if (gp.dpad.right.wasPressedThisFrame) d = 1;
                float x = gp.leftStick.ReadValue().x;
                bool l = x < -0.6f, r = x > 0.6f;
                if (d == 0 && l && !_stickLeft) d = -1;
                if (d == 0 && r && !_stickRight) d = 1;
                _stickLeft = l; _stickRight = r;
            }
            return d;
        }
        catch { return 0; }
    }

    /// <summary>-1 (north) / +1 (south) from the shoulder buttons or Page Up/Down this frame, else 0.</summary>
    public static int Shoulder()
    {
        try
        {
            var kb = UnityEngine.InputSystem.Keyboard.current;
            if (kb != null) { if (kb.pageUpKey.wasPressedThisFrame) return -1; if (kb.pageDownKey.wasPressedThisFrame) return 1; }
            var gp = UnityEngine.InputSystem.Gamepad.current;
            if (gp != null) { if (gp.leftShoulder.wasPressedThisFrame) return -1; if (gp.rightShoulder.wasPressedThisFrame) return 1; }
        }
        catch { }
        return 0;
    }

    public static bool MouseClicked(out Vector2 pos)
    {
        pos = default;
        try
        {
            var m = UnityEngine.InputSystem.Mouse.current;
            if (m == null || !m.leftButton.wasPressedThisFrame) return false;
            pos = m.position.ReadValue();
            return true;
        }
        catch { return false; }
    }

    /// <summary>Data text (song names, band names, story files) shown literally inside rich text.</summary>
    public static string Esc(string s) => string.IsNullOrEmpty(s) || s.IndexOf('<') < 0 ? s ?? "" : "<noparse>" + s.Replace("</noparse>", "") + "</noparse>";

    public static Il2CppSystem.Collections.Generic.IReadOnlyList<string> List(IEnumerable<string> items)
    {
        var l = new Il2CppSystem.Collections.Generic.List<string>();
        foreach (var s in items) l.Add(s);
        return new Il2CppSystem.Collections.Generic.IReadOnlyList<string>(l.Pointer);
    }
}
