// Derived from Quest Tracker (SPT-QUEST-TREE) by HellMonkey - https://github.com/Hellmonkeyy/SPT-QUEST-TREE
// Licensed under the GNU General Public License v3.0 (see LICENSE). Original code copyright HellMonkey.
// Modified by TheProdigalGoob in 2026 for SPT 5.0 (Goob's Gunsmith Guide): trimmed to the weapon builder.
using System.Collections.Generic;
using System.Text.Json.Serialization;
using SPTarkov.Server.Core.Models.Utils;

namespace GunsmithGuide
{
    public sealed class WeaponBuildThresholdDto
    {
        /// <summary>The condition's own field name: "ergonomics", "recoil", "weight".</summary>
        public string Field { get; set; } = "";

        /// <summary>"&gt;=", "&lt;=" and so on, as the quest data writes it.</summary>
        public string Compare { get; set; } = "";

        public double Value { get; set; }
    }

    /// <summary>The weapon builds as one profile can assemble them. See ProfileBuilds.</summary>
    public sealed class ProfileBuildsDto
    {
        /// <summary>1: first version. 2 (1.14.0): ItemsJson and Root on each build. An older client ignores them.</summary>
        public int SchemaVersion { get; set; } = 2;

        public string ModVersion { get; set; } = ModInfo.Version;

        /// <summary>False for an out-of-game request. The shape stays valid.</summary>
        public bool HasProfile { get; set; }

        /// <summary>True when Builds is current for this profile's traders and stash. False with an empty
        /// list means the pass has not run yet; false with builds means they are STALE - see Stale - and a
        /// recompute is queued.</summary>
        public bool Ready { get; set; }

        public bool Stale { get; set; }

        public int Level { get; set; }

        /// <summary>Whether this profile may use the flea market, and the level that gates it.</summary>
        public bool FleaAccess { get; set; }

        public int FleaLevel { get; set; }

        public List<ProfileBuildDto> Builds { get; set; } = new();
    }

    public sealed class ProfileBuildDto
    {
        /// <summary>The fitted parts as a TREE, kept for writing a weapon preset and deliberately not
        /// sent to the client.
        ///
        /// ProfilePartDto carries a slot and a template but no parent, so the rows on the wire cannot
        /// be reassembled into the nested item list a saved build needs - a handguard and the sight
        /// mounted on it are two flat rows there. The solver's own output does carry the parent, so
        /// it is held here and the preset is built server-side from it.</summary>
        [JsonIgnore]
        public IReadOnlyList<WeaponSolver.FittedPart>? Tree { get; set; }

        /// <summary>Joins to WeaponBuildDto.Key on the quest payload.</summary>
        public string Key { get; set; } = "";

        public string QuestName { get; set; } = "";

        public string WeaponTemplate { get; set; } = "";

        public string WeaponName { get; set; } = "";

        /// <summary>"ok" - the shared build, every part obtainable; "repaired" - searched again within what
        /// this profile can get, and passed the verifier; "blocked" - no build within reach, see Unmet and
        /// Why; "unsolved" - no shared build exists to start from.</summary>
        public string Status { get; set; } = "";

        /// <summary>For ok and repaired, the build. For a build blocked by trader level, the build that
        /// trader progress would unlock, with the gated parts marked absent and their gate named.</summary>
        public List<ProfilePartDto> Parts { get; set; } = new();

        /// <summary>Roubles at this profile's trader prices for every buyable part. Barters are counted, not
        /// priced; flea parts are estimated separately because that price moves.</summary>
        public long Cash { get; set; }

        public int Barters { get; set; }

        public long FleaEstimate { get; set; }

        /// <summary>Blocked only: the thresholds the closest obtainable attempt missed, with the margin.</summary>
        public List<string> Unmet { get; set; } = new();

        /// <summary>Blocked only. Starts with "trader level" (naming the parts, traders and levels that would
        /// unlock it), "flea market" (the level that unlocks it) or "not sold".</summary>
        public string Why { get; set; } = "";

        /// <summary>Repaired only: the independent verifier passed this build. Never true otherwise.</summary>
        public bool Verified { get; set; }

        /// <summary>Search nodes spent on this profile for this requirement. Zero for a build served as it
        /// was.</summary>
        public int Nodes { get; set; }

        /// <summary>The build as the game's flat item list, serialised by SPT's own JsonUtil - never
        /// by WireJson, whose options lack the MongoId converters and would ship every id as an
        /// empty object (the 1.12.2 fault). Empty when there is no build or it could not be
        /// flattened. The client assembles a Weapon from it and asks Inventory.IsWeaponFitsCondition,
        /// which on SPT is the entire hand-in gate; since 1.14.0 (schema 2).</summary>
        public string ItemsJson { get; set; } = "";

        /// <summary>The weapon's item id inside ItemsJson, which WeaponBuild's constructor needs.</summary>
        public string Root { get; set; } = "";
    }

    public sealed class ProfilePartDto
    {
        public string Slot { get; set; } = "";

        public string Template { get; set; } = "";

        public string Name { get; set; } = "";

        /// <summary>"fitted" (on the default preset), "inplace" (already fitted to a copy of the quest's
        /// weapon this profile owns), "owned" (loose in the stash), "buyable" (a trader sells it for cash,
        /// see Price), "barter" (a trader offers it for goods - no price exists), "flea" (listable and the
        /// profile has access - Price is the server's flea price, an estimate), "absent".</summary>
        public string Tier { get; set; } = "";

        /// <summary>Where a copy the profile holds is FITTED, when it is not loose: "fitted to your
        /// &lt;weapon&gt;" or "fitted to your equipped &lt;weapon&gt;". Set alongside a priced tier, never instead of one - a
        /// part on a gun in use is priced as a purchase, because stripping a working weapon is the
        /// player's call and never the mod's assumption. Empty when there is no such copy.</summary>
        public string Where { get; set; } = "";

        /// <summary>True for a part the quest itself names. Its tier says whether the player can get it, but
        /// no search can avoid it - the quest demands it - so a build is not "blocked" by it.</summary>
        public bool Named { get; set; }

        /// <summary>Roubles for buyable and flea; zero for fitted and owned; null for barter and absent. A
        /// null is "no price exists", never "free".</summary>
        public long? Price { get; set; }

        /// <summary>Absent parts only: the trader and loyalty level that would sell it, if any does.</summary>
        public string Gate { get; set; } = "";

        /// <summary>Barter parts only: what the trader asks in exchange, like "Damaged hard drive to Mechanic".</summary>
        public string Barter { get; set; } = "";
    }

    /// <summary>The requirement a weapon-build quest states, in the terms the game compares against.
    ///
    /// Present only for WeaponAssembly conditions. 56 quests on the reference install carry one - 32
    /// vanilla across 29 quests, the rest from mods - and until now every one of them rendered as
    /// "Handover the custom M4A1  0/1", which says nothing at all.</summary>
    public sealed class WeaponBuildDto
    {
        /// <summary>Identifies this requirement across payloads: the same hash the build history is keyed
        /// on, so the per-profile answer on /questtree/builds can be joined to this row. Two quests
        /// stating the same requirement share it, which is correct - they share the answer too.</summary>
        public string Key { get; set; } = "";

        /// <summary>The base weapon. Every vanilla condition names exactly one, which is measured
        /// rather than assumed.</summary>
        public string WeaponTemplate { get; set; } = "";

        public string WeaponName { get; set; } = "";

        /// <summary>Thresholds actually in force, already filtered. Keyed by the condition's own
        /// field name so the client needs no enum to stay in step with modded data.</summary>
        public List<WeaponBuildThresholdDto> Thresholds { get; set; } = new();

        /// <summary>Specific mods the build must contain, resolved to names. 23 of the 32 vanilla
        /// conditions have these, which is a majority rather than an edge case.</summary>
        public List<string> RequiredItemNames { get; set; } = new();

        /// <summary>Categories one fitted part must come from - "Comb. tact. device" and the like.
        /// 16 of 32.</summary>
        public List<string> RequiredCategoryNames { get; set; } = new();

        /// <summary>The same requirements as TEMPLATE IDS, parallel to the name lists above.
        ///
        /// The names are for reading and the ids are for working with, and until now only the names
        /// survived: the parse resolved each id straight into a locale string and dropped it. That
        /// is fine for a display and useless for anything that has to reason about the parts, which
        /// is why a build generator could not be written against this DTO.</summary>
        public List<string> RequiredItemIds { get; set; } = new();

        public List<string> RequiredCategoryIds { get; set; } = new();

        /// <summary>A slot the build must leave EMPTY - the condition's EmptyTacticalSlot. Never
        /// read before, and Gunsmith quests use it.</summary>
        public double? EmptyTacticalSlots { get; set; }

        /// <summary>Threshold fields the condition named but whose value was zero, and which are
        /// therefore not in Thresholds.
        ///
        /// Kept because "dropped as unconstrained noise" and "genuinely constrained to zero" look
        /// identical once the row is gone, and a solver has to be able to tell them apart.</summary>
        public List<string> ZeroThresholdFields { get; set; } = new();    }

}
