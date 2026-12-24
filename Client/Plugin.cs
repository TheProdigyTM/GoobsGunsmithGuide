// Goob's Gunsmith Guide - Copyright (C) 2026 TheProdigalGoob.
// Licensed under the GNU General Public License v3.0 (see LICENSE). Works together with code derived from Quest Tracker by HellMonkey (see README).
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;

namespace GunsmithGuide.Client;

// Goob's Gunsmith Guide - client half.
// The server saves a "GG: ..." weapon build when you accept a weapon quest, but the game only reads your saved builds
// when you log in. This plugin asks the game to re-read them a few times right after you accept a quest, so the build
// shows up in the build screen without a restart or a raid.
[BepInPlugin(Guid, Name, Version)]
[BepInDependency("com.sptushonka.core")]
public sealed class Plugin : BasePlugin
{
    public const string Guid = "com.theprodigalgoob.gunsmithguide.client";
    public const string Name = "Goob's Gunsmith Guide Client";
    public const string Version = "1.1.0";

    internal static ManualLogSource Logger = null!;
    internal static ConfigEntry<bool> Enabled = null!;
    internal static ConfigEntry<bool> VerboseLog = null!;

    public override void Load()
    {
        Logger = Log;
        Enabled = Config.Bind("General", "Enabled", true, "Refresh your saved weapon builds right after you accept a quest, so Gunsmith Guide builds show up without a restart.");
        VerboseLog = Config.Bind("Diagnostics", "VerboseLog", false, "Print detailed hook and refresh lines to the BepInEx log. Leave off unless chasing a problem.");

        Log.LogInfo($"{Name} {Version} loaded.");
        if (!Enabled.Value) return;

        AddComponent<Ticker>();
        Hooks.Install();
    }

    internal static void Verbose(string message)
    {
        if (VerboseLog?.Value == true) Logger.LogInfo(message);
    }
}
