using System;
using UnityEngine;

namespace BackstagePass.WorldTour.UI;

/// <summary>
/// Minimal IL2CPP-injected MonoBehaviour. All logic lives in the plain C# <see cref="TourController"/>
/// so the injected type only exposes Unity messages.
/// </summary>
public class TourHost : MonoBehaviour
{
    public TourHost(IntPtr ptr) : base(ptr) { }

    static TourController _controller;

    void Awake()
    {
        _controller ??= new TourController();
        try { useGUILayout = false; } catch { }
    }

    void Update() => _controller?.Update();

    void OnGUI() => _controller?.OnGUI();
}
