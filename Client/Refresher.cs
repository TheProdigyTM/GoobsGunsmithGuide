// Goob's Gunsmith Guide - Copyright (C) 2026 TheProdigalGoob.
// Licensed under the GNU General Public License v3.0 (see LICENSE). Works together with code derived from Quest Tracker by HellMonkey (see README).
using System;
using System.Collections.Generic;
using System.Reflection;

namespace GunsmithGuide.Client;

// Remembers the game's backend session and, after a quest is accepted, calls its RequestBuilds() a few times
// (the server needs a moment to solve and save the build). Each call re-reads the saved builds from the server.
internal static class Refresher
{
    // seconds after the accept at which we ask again; the server normally saves within a couple of seconds
    private static readonly double[] Delays = { 2, 4, 7, 11, 16, 24, 36, 55 };

    private static object? _session;
    private static MethodInfo? _request;
    private static readonly List<long> Due = new();
    private static int _calls;

    public static bool HasSession => _session != null && _request != null;

    public static void RememberSession(object session)
    {
        if (session == null) return;
        _session = session;
        _request = session.GetType().GetMethod("RequestBuilds", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null);
        Plugin.Verbose($"[session] captured {session.GetType().FullName}, RequestBuilds found: {_request != null}");
    }

    public static void Schedule(string why)
    {
        if (!HasSession)
        {
            Plugin.Logger.LogWarning("[refresh] the game's session was not captured yet, so builds cannot be refreshed this time. Restart the game once and it will work from then on. (" + why + ")");
            return;
        }
        var now = Environment.TickCount64;
        Due.Clear();
        foreach (var d in Delays) Due.Add(now + (long)(d * 1000));
        _calls = 0;
        Plugin.Verbose($"[refresh] scheduled {Delays.Length} refreshes ({why})");
    }

    // called every frame from the main thread
    public static void Tick()
    {
        if (Due.Count == 0) return;
        if (Environment.TickCount64 < Due[0]) return;
        Due.RemoveAt(0);
        if (!HasSession) { Due.Clear(); return; }
        try
        {
            _request!.Invoke(_session, null);
            _calls++;
            Plugin.Verbose($"[refresh] asked the game to re-read your builds (#{_calls})");
        }
        catch (Exception ex)
        {
            Plugin.Logger.LogWarning($"[refresh] failed: {(ex.InnerException ?? ex).Message}");
            Due.Clear();
        }
    }
}
