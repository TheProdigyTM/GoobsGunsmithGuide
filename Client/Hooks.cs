// Goob's Gunsmith Guide - Copyright (C) 2026 TheProdigalGoob.
// Licensed under the GNU General Public License v3.0 (see LICENSE). Works together with code derived from Quest Tracker by HellMonkey (see README).
using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;

namespace GunsmithGuide.Client;

// Two small hooks, both found by name so a different game build just logs a warning instead of breaking:
//   1. EftClientBackendSession.RequestBuilds()  -> remember the session (the game calls this at login)
//   2. QuestController.AcceptQuest(Quest, bool) -> a quest was accepted: schedule the refreshes
internal static class Hooks
{
    private static long _lastAccept;
    private const BindingFlags F = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    public static void Install()
    {
        var harmony = new Harmony(Plugin.Guid);
        var types = AccessTools.AllTypes().ToList();
        int session = 0, accept = 0;

        foreach (var t in types.Where(t => t.Name == "EftClientBackendSession"))
        {
            foreach (var m in t.GetMethods(F).Where(m => m.Name == "RequestBuilds" && m.GetParameters().Length == 0))
            {
                try
                {
                    harmony.Patch(m, postfix: new HarmonyMethod(typeof(Hooks).GetMethod(nameof(SessionPostfix), BindingFlags.Static | BindingFlags.Public)));
                    session++;
                    Plugin.Verbose($"[hook] session target: {m.DeclaringType?.FullName}.{m.Name}");
                }
                catch (Exception ex) { Plugin.Logger.LogWarning($"[hook] could not patch {m.Name}: {ex.Message}"); }
            }
        }

        foreach (var t in types.Where(t => t.Name == "QuestController" || t.Name == "QuestControllerClient" || t.Name == "QuestControllerClientBackend"))
        {
            foreach (var m in t.GetMethods(F).Where(m => m.Name == "AcceptQuest" && !m.IsStatic))
            {
                var ps = m.GetParameters();
                if (ps.Length < 1 || ps[0].ParameterType.Name != "Quest") continue;
                try
                {
                    harmony.Patch(m, postfix: new HarmonyMethod(typeof(Hooks).GetMethod(nameof(AcceptPostfix), BindingFlags.Static | BindingFlags.Public)));
                    accept++;
                    Plugin.Verbose($"[hook] accept target: {m.DeclaringType?.FullName}.{m.Name}({string.Join(",", ps.Select(p => p.ParameterType.Name))})");
                }
                catch (Exception ex) { Plugin.Logger.LogWarning($"[hook] could not patch {t.Name}.{m.Name}: {ex.Message}"); }
            }
        }

        Plugin.Logger.LogInfo($"[hook] session hooks: {session}, quest-accept hooks: {accept}");
        if (session == 0) Plugin.Logger.LogWarning("[hook] could not find EftClientBackendSession.RequestBuilds - builds will not refresh live (they still appear after a restart).");
        if (accept == 0) Plugin.Logger.LogWarning("[hook] could not find QuestController.AcceptQuest - builds will not refresh live (they still appear after a restart).");
    }

    public static void SessionPostfix(object __instance)
    {
        try { Refresher.RememberSession(__instance); }
        catch (Exception ex) { Plugin.Logger.LogWarning($"[session] {ex.Message}"); }
    }

    public static void AcceptPostfix(object __instance, object[] __args)
    {
        try
        {
            // several overloads may fire for one accept: only react once per couple of seconds
            var now = Environment.TickCount64;
            if (now - _lastAccept < 2000) return;
            _lastAccept = now;
            var quest = __args != null && __args.Length > 0 ? __args[0] : null;
            Refresher.Schedule("quest accepted: " + (Describe(quest) ?? "?"));
        }
        catch (Exception ex) { Plugin.Logger.LogWarning($"[accept] {ex.Message}"); }
    }

    private static string? Describe(object? quest)
    {
        if (quest == null) return null;
        try
        {
            var t = quest.GetType();
            var template = (t.GetProperty("Template")?.GetValue(quest)) ?? t.GetField("Template")?.GetValue(quest);
            if (template != null)
            {
                var tt = template.GetType();
                var name = (tt.GetProperty("Name")?.GetValue(template)) ?? tt.GetField("Name")?.GetValue(template);
                if (name != null) return name.ToString();
            }
            return (t.GetProperty("Id")?.GetValue(quest) ?? t.GetField("Id")?.GetValue(quest))?.ToString();
        }
        catch { return null; }
    }
}
