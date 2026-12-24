// Goob's Gunsmith Guide - Copyright (C) 2026 TheProdigalGoob.
// Licensed under the GNU General Public License v3.0 (see LICENSE). Works together with code derived from Quest Tracker by HellMonkey (see README).
using System.Collections.Generic;
using SemanticVersioning;
using SPTarkov.Server.Core.Models.Spt.Mod;

namespace GunsmithGuide
{
    /// <summary>Describes this mod to the SPT server.</summary>
    public record ModMetadata : IModMetadata
    {
        public string ModGuid { get; init; } = "com.theprodigalgoob.gunsmithguide";
        public string Name { get; init; } = "Goob's Gunsmith Guide";
        public string Author { get; init; } = "TheProdigalGoob";
        public List<string>? Contributors { get; init; } = new() { "HellMonkey (Quest Tracker weapon builder)" };
        public Version Version { get; init; } = new(ModInfo.Version);
        public Range SptVersion { get; init; } = new("~5.0.0");
        public List<string>? Incompatibilities { get; init; }
        public Dictionary<string, Range>? ModDependencies { get; init; }
        public string? Url { get; init; } = "https://github.com/TheProdigyTM/GoobsGunsmithGuide";
        public bool HasPrepatcher { get; init; }
        public string License { get; init; } = "GPL-3.0";
    }
}
