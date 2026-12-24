// Goob's Gunsmith Guide - Copyright (C) 2026 TheProdigalGoob.
// Licensed under the GNU General Public License v3.0 (see LICENSE). Works together with code derived from Quest Tracker by HellMonkey (see README).
using System;
using UnityEngine;

namespace GunsmithGuide.Client;

// A tiny Unity component whose only job is to call Refresher.Tick() once per frame on the main thread
// (game objects must only be touched from the main thread).
public sealed class Ticker : MonoBehaviour
{
    public Ticker(IntPtr ptr) : base(ptr) { }

    private void Update()
    {
        try { Refresher.Tick(); }
        catch (Exception ex) { Plugin.Logger.LogWarning($"[tick] {ex.Message}"); }
    }
}
