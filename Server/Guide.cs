// Goob's Gunsmith Guide - Copyright (C) 2026 TheProdigalGoob.
// Licensed under the GNU General Public License v3.0 (see LICENSE). Works together with code derived from Quest Tracker by HellMonkey (see README).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using HarmonyLib;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Reflection.Patching;
using SPTarkov.Server.Core.Controllers;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Extensions;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Eft.Quests;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Services.Locales;
using SPTarkov.Server.Core.Utils.Json;

namespace GunsmithGuide
{
    /// <summary>
    /// Goob's Gunsmith Guide: when a player accepts a weapon-building quest, the server works out a cheap
    /// build that meets it, using only parts that player can actually get, and saves it into their weapon
    /// builds. They open the game's build screen, pick it, buy the parts the game lists as missing, and
    /// assemble.
    ///
    /// The solver, the independent verifier, the stat model, the part graph, the price and availability
    /// logic and the preset writer are HellMonkey's, from Quest Tracker (GPL-3.0). This file is the small
    /// piece that connects them to "a quest was accepted": it finds the weapon requirements in the quest
    /// database, solves them once in the background after the server starts, and saves the right ones when
    /// a quest is accepted.
    /// </summary>
    [Injectable(InjectionType.Singleton, TypePriority = OnLoadOrder.PostLoad + 1)]
    public sealed class Guide(
        ISptLogger<Guide> logger,
        TemplateTable templateTable,
        LocaleService localeService,
        WeaponGraph weaponGraph,
        WeaponSolver weaponSolver,
        WeaponBuildVerifier weaponBuildVerifier,
        WeaponBuildCache weaponBuildCache,
        PartPrices partPrices,
        ProfileBuilds profileBuilds,
        WeaponPresetWriter presetWriter) : IOnLoad
    {
        internal static Guide? Instance;
        internal static GuideConfig Config = new();

        private const string WeaponAssemblyType = "WeaponAssembly";

        /// <summary>One weapon requirement, tied to the quest that states it.</summary>
        private sealed record Req(string QuestId, string QuestName, WeaponBuildDto Build);

        private readonly object _lock = new();
        private readonly Dictionary<string, List<Req>> _byQuest = new();
        private readonly Dictionary<string, WeaponSolver.Result> _solved = new();
        private readonly SemaphoreSlim _saveLock = new(1, 1);
        private volatile bool _ready;
        private int _seed;

        private static readonly JsonSerializerOptions ReadOpts = new()
        {
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            PropertyNameCaseInsensitive = true
        };

        public Task OnLoadAsync(CancellationToken cancellationToken)
        {
            var folder = System.IO.Path.Combine(AppContext.BaseDirectory, "user", "mods", "GoobsGunsmithGuide");
            var cfgDir = System.IO.Path.Combine(folder, "config");
            var cfgPath = System.IO.Path.Combine(cfgDir, "config.json");

            try
            {
                Directory.CreateDirectory(cfgDir);

                if (!File.Exists(cfgPath))
                {
                    File.WriteAllText(cfgPath,
                        JsonSerializer.Serialize(new GuideConfig(), new JsonSerializerOptions { WriteIndented = true }));
                    logger.Info("Gunsmith Guide: wrote a default config/config.json.");
                }
                else
                {
                    Config = JsonSerializer.Deserialize<GuideConfig>(File.ReadAllText(cfgPath), ReadOpts) ?? Config;
                }
            }
            catch (Exception ex)
            {
                logger.Warning($"Gunsmith Guide: could not read config.json, using defaults ({ex.Message}).");
            }

            if (!Config.Enabled)
            {
                logger.Info("Gunsmith Guide: switched off in config.json.");
                return Task.CompletedTask;
            }

            Instance = this;

            try
            {
                new QuestAcceptPatch().Enable();
            }
            catch (Exception ex)
            {
                logger.Error($"Gunsmith Guide: could not hook quest acceptance, builds will not be saved by themselves: {ex.Message}");
            }

            // Off the startup path: solving a cold history can take a while, and the server should not wait
            // for it. Every step is caught - an unobserved exception on a background task must never be the
            // thing that takes the server down.
            _ = Task.Run(() =>
            {
                try
                {
                    Boot();
                }
                catch (Exception ex)
                {
                    logger.Error($"Gunsmith Guide: could not prepare the weapon builds: {ex}");
                }
            }, cancellationToken);

            return Task.CompletedTask;
        }

        // ---------------------------------------------------------------- boot

        private void Boot()
        {
            _seed = weaponBuildCache.Advance();

            var locale = localeService.GetLocaleDb();
            var quests = templateTable.Quests;

            if (quests == null)
            {
                logger.Error("Gunsmith Guide: the quest table is empty, nothing to prepare.");
                return;
            }

            var requirements = new List<Req>();
            var weapons = new HashSet<MongoId>();
            var traderOf = new Dictionary<string, string>();
            var lookAlikes = new List<string>();

            foreach (var quest in quests.Values)
            {
                if (quest == null) continue;

                var id = quest.Id.ToString();
                var name = Names.Quest(id, quest.Name, locale);
                var traderId = quest.TraderId.ToString();
                traderOf[id] = locale.TryGetValue(traderId + " Nickname", out var nick) && !string.IsNullOrWhiteSpace(nick) ? nick : traderId;

                // A build-style condition with a type we do not read: say so in the log, so it can be reported.
                var finishConds = quest.Conditions?.AvailableForFinish;
                if (finishConds != null) foreach (var c in finishConds)
                {
                    var type = c?.ConditionType;
                    if (string.IsNullOrEmpty(type) || string.Equals(type, WeaponAssemblyType, StringComparison.OrdinalIgnoreCase)) continue;
                    if (type!.IndexOf("Weapon", StringComparison.OrdinalIgnoreCase) >= 0 || type.IndexOf("Assembl", StringComparison.OrdinalIgnoreCase) >= 0 || type.IndexOf("Build", StringComparison.OrdinalIgnoreCase) >= 0)
                        lookAlikes.Add($"'{name}' ({traderOf[id]}) uses condition type '{type}'");
                }

                foreach (var build in MapWeaponBuilds(quest, locale))
                {
                    requirements.Add(new Req(id, name, build));

                    if (build.WeaponTemplate.TryParseMongoId(out var weapon)) weapons.Add(weapon);
                }
            }

            if (requirements.Count == 0)
            {
                logger.Info("Gunsmith Guide: no weapon-building quests found on this install.");
                return;
            }

            // The slot graphs are walked once, here, where a log line is read. A cyclic modded slot graph is
            // not catchable at runtime.
            weaponGraph.Survey(weapons);

            var handoff = new List<ProfileBuilds.Requirement>(requirements.Count);
            var solved = 0;
            var outcomes = new List<(Req Req, bool Found, string Why)>(requirements.Count);

            // The startup solve runs once, off any request thread, so it may take longer than a live one. The hardest
            // quest (the Vector) needs a long search, and a slower machine would otherwise run out of time and report
            // "no build" for a quest that has one.
            WeaponSolver.TimeCeiling = TimeSpan.FromSeconds(10);

            foreach (var req in requirements)
            {
                var build = req.Build;

                if (!build.WeaponTemplate.TryParseMongoId(out var weapon) || string.IsNullOrEmpty(build.Key)) continue;

                var thresholds = build.Thresholds.Select(t => (t.Field, t.Compare, t.Value)).ToList();
                var mustInclude = ParseIds(build.RequiredItemIds);
                var mustIncludeCategories = ParseIds(build.RequiredCategoryIds);

                var result = Solve(weapon, thresholds, mustInclude, mustIncludeCategories);

                if (result.Found) solved++;
                outcomes.Add((req, result.Found, result.Found ? "" : WhyNot(result)));

                handoff.Add(new ProfileBuilds.Requirement
                {
                    Quest = req.QuestName,
                    Key = build.Key,
                    Build = build,
                    Baseline = result.Found ? result.Parts : null
                });

                lock (_lock)
                {
                    if (!_byQuest.TryGetValue(req.QuestId, out var list)) _byQuest[req.QuestId] = list = new List<Req>();
                    list.Add(req);
                }
            }

            WeaponSolver.TimeCeiling = WeaponSolver.DefaultTimeCeiling;

            weaponBuildCache.Flush();

            // One line per quest we picked up, so it is easy to see (and report) what was found or missed.
            if (Config.LogQuestList)
            {
                foreach (var group in outcomes.GroupBy(o => o.Req.QuestId))
                {
                    var first = group.First().Req;
                    var weaponsText = string.Join("; ", group.Select(o => o.Req.Build.WeaponName + (o.Found ? "" : $" -> NO BUILD FOUND ({o.Why})")));
                    logger.Info($"Gunsmith Guide:   found '{first.QuestName}' from {traderOf.GetValueOrDefault(first.QuestId, "?")} [{first.QuestId}]: {weaponsText}");
                }
            }

            if (lookAlikes.Count > 0)
                logger.Warning("Gunsmith Guide: these quests have a build-style condition this mod does not read, so they are skipped: " + string.Join(" | ", lookAlikes));

            // Every known profile is prepared in the background by one low-priority worker.
            profileBuilds.Refresh(handoff);

            _ready = true;

            logger.Info(
                $"Gunsmith Guide: ready. {solved} of {requirements.Count} weapon requirement(s) have a build " +
                $"(across {_byQuest.Count} quest(s)). Builds are saved when a player accepts the quest.");
        }

        private static List<MongoId> ParseIds(IEnumerable<string> ids)
        {
            var list = new List<MongoId>();

            foreach (var id in ids)
                if (id.TryParseMongoId(out var parsed)) list.Add(parsed);

            return list;
        }

        // ---------------------------------------------------------------- reading the quests

        private List<WeaponBuildDto> MapWeaponBuilds(Quest quest, Dictionary<string, string> locale)
        {
            var builds = new List<WeaponBuildDto>();

            var conditions = quest.Conditions?.AvailableForFinish;
            if (conditions == null) return builds;

            foreach (var condition in conditions)
            {
                if (condition == null) continue;
                if (!string.Equals(condition.ConditionType, WeaponAssemblyType, StringComparison.OrdinalIgnoreCase))
                    continue;

                var weapon = TargetIds(condition.Target).FirstOrDefault(t => !string.IsNullOrWhiteSpace(t));
                if (string.IsNullOrWhiteSpace(weapon)) continue;

                var build = new WeaponBuildDto
                {
                    WeaponTemplate = weapon!,
                    WeaponName = Names.Item(weapon!, locale),
                    EmptyTacticalSlots = condition.EmptyTacticalSlot?.Value
                };

                AddThreshold(build, "ergonomics", condition.Ergonomics);
                AddThreshold(build, "recoil", condition.Recoil);
                AddThreshold(build, "weight", condition.Weight);
                AddThreshold(build, "magazine capacity", condition.MagazineCapacity);
                AddThreshold(build, "effective distance", condition.EffectiveDistance);
                AddThreshold(build, "durability", condition.Durability);
                AddThreshold(build, "height", condition.Height);
                AddThreshold(build, "width", condition.Width);
                AddThreshold(build, "base accuracy", condition.BaseAccuracy);
                AddThreshold(build, "muzzle velocity", condition.MuzzleVelocity);

                foreach (var item in condition.ContainsItems ?? new List<string>())
                {
                    if (string.IsNullOrWhiteSpace(item)) continue;

                    build.RequiredItemIds.Add(item);
                    build.RequiredItemNames.Add(Names.Item(item, locale));
                }

                foreach (var category in condition.HasItemFromCategory ?? new List<string>())
                {
                    if (string.IsNullOrWhiteSpace(category)) continue;

                    build.RequiredCategoryIds.Add(category);
                    build.RequiredCategoryNames.Add(Names.Item(category, locale));
                }

                if (weapon!.TryParseMongoId(out var keyWeapon))
                {
                    var keyThresholds = build.Thresholds.Select(t => (t.Field, t.Compare, t.Value)).ToList();
                    build.Key = WeaponBuildCache.KeyFor(
                        keyWeapon, keyThresholds, ParseIds(build.RequiredItemIds), ParseIds(build.RequiredCategoryIds));
                }

                builds.Add(build);
            }

            return builds;
        }

        /// <summary>Adds a threshold unless it is the unconstrained default (zero).</summary>
        private static void AddThreshold(WeaponBuildDto build, string field, ValueCompare? compare)
        {
            var value = compare?.Value ?? 0d;

            if (value == 0d)
            {
                if (compare != null) build.ZeroThresholdFields.Add(field);
                return;
            }

            build.Thresholds.Add(new WeaponBuildThresholdDto
            {
                Field = field,
                Compare = compare!.CompareMethod ?? ">=",
                Value = value
            });
        }

        private static IEnumerable<string> TargetIds(ListOrT<string>? target)
        {
            if (target == null) yield break;

            if (target.IsList)
            {
                foreach (var value in target.List ?? Enumerable.Empty<string>())
                    yield return value;

                yield break;
            }

            if (target.Item != null) yield return target.Item;
        }

        // ---------------------------------------------------------------- solving (from Quest Tracker)

        private WeaponSolver.Pricing Shared =>
            _shared ??= new WeaponSolver.Pricing
            {
                Price = partPrices.Shared,
                PerPurchase = partPrices.PerPurchase
            };

        private WeaponSolver.Pricing? _shared;

        private static bool Cheaper(long cost, int parts, long wasCost, int wasParts) =>
            cost < wasCost || (cost == wasCost && parts < wasParts);

        /// <summary>The independent check every build passes before it is remembered or used. If the solver
        /// and the verifier disagree, the verifier is right.</summary>
        private bool Sound(
            MongoId weapon,
            IReadOnlyList<WeaponSolver.FittedPart> parts,
            List<(string Field, string Compare, double Value)> thresholds,
            List<MongoId> mustInclude,
            List<MongoId> mustIncludeCategories,
            string what)
        {
            var audited = weaponBuildVerifier.Verify(weapon, parts, thresholds, mustInclude, mustIncludeCategories);

            if (audited.Verified) return true;

            // Not a fault: a cache made on another install can name parts that fit there and not here. The check is
            // doing its job, the build is dropped and a fresh one is solved.
            logger.Info(
                $"Gunsmith Guide: dropped {what} for '{weapon}' because it does not fit this install " +
                $"[{string.Join("; ", audited.Failures.Take(3))}]. A fresh build is solved instead.");

            return false;
        }

        /// <summary>The shared build for one requirement: the remembered one if it still checks out,
        /// otherwise a fresh search. Ported from Quest Tracker's boot solve, without the training mode.</summary>
        private WeaponSolver.Result Solve(
            MongoId weapon,
            List<(string Field, string Compare, double Value)> thresholds,
            List<MongoId> mustInclude,
            List<MongoId> mustIncludeCategories)
        {
            var key = WeaponBuildCache.KeyFor(weapon, thresholds, mustInclude, mustIncludeCategories);

            lock (_solved)
                if (_solved.TryGetValue(key, out var already)) return already;

            var remembered = weaponBuildCache.Get(key);
            var incumbent = remembered == null ? null : Restore(remembered);
            var rejected = false;

            if (incumbent != null
                && !Sound(weapon, incumbent, thresholds, mustInclude, mustIncludeCategories, "a remembered build"))
            {
                incumbent = null;
                rejected = true;
            }

            WeaponSolver.Result? standing = null;

            if (incumbent != null)
            {
                standing = weaponSolver.Describe(weapon, thresholds, mustInclude, mustIncludeCategories, incumbent, Shared);

                if (standing.Found)
                {
                    weaponBuildCache.Note(key, standing.Binding);
                    weaponBuildCache.Changed(key, standing.Changes, standing.Cost, Shared.PerPurchase);

                    lock (_solved) _solved[key] = standing;
                    return standing;
                }

                incumbent = null;
                standing = null;
                rejected = true;
            }

            var result = weaponSolver.Solve(
                weapon, thresholds, mustInclude, mustIncludeCategories,
                allowed: null, knownGood: incumbent, seed: _seed,
                binding: remembered?.Binding, pricing: Shared);

            if (result.Found
                && (remembered == null || rejected || standing == null
                    || Cheaper(result.Cost, result.Parts.Count, standing.Cost, remembered.Parts.Count))
                && Sound(weapon, result.Parts, thresholds, mustInclude, mustIncludeCategories, "a freshly solved build"))
            {
                weaponBuildCache.Put(key, result.Parts, result.Floor, result.Binding, result.Changes, result.Cost,
                    Shared.PerPurchase);
            }
            else if (remembered != null)
            {
                weaponBuildCache.Held(key);
                weaponBuildCache.Note(key, result.Binding);
            }

            lock (_solved) _solved[key] = result;

            return result;
        }

        /// <summary>The reason shown next to a quest that got no build at startup.</summary>
        private static string WhyNot(WeaponSolver.Result result)
        {
            if (result.HitCeiling)
                return "the search ran out of time before it finished, which is not the same as no build existing";

            var missed = result.Unmet.Take(2).ToList();

            return missed.Count > 0 ? "closest attempt missed: " + string.Join("; ", missed) : "no reason recorded";
        }

        private List<WeaponSolver.FittedPart>? Restore(WeaponBuildCache.CachedBuild remembered)
        {
            var parts = new List<WeaponSolver.FittedPart>(remembered.Parts.Count);

            foreach (var part in remembered.Parts)
            {
                if (!part.Template.TryParseMongoId(out var template)) return null;

                // An old remembered build can name a part this install no longer has (a different game version or
                // a removed mod). Drop it quietly here; it gets solved again from scratch.
                if (templateTable.Items == null || !templateTable.Items.ContainsKey(template)) return null;

                parts.Add(new WeaponSolver.FittedPart
                {
                    SlotName = part.Slot,
                    Template = template,
                    Depth = part.Depth,
                    Parent = part.Parent
                });
            }

            return parts.Count > 0 ? parts : null;
        }

        // ---------------------------------------------------------------- quest accepted

        /// <summary>Called by the patch right after the server has accepted a quest for a player.</summary>
        internal void OnQuestAccepted(MongoId sessionId, string questId)
        {
            if (!Config.SaveOnAccept || string.IsNullOrEmpty(questId)) return;

            List<Req>? reqs;
            lock (_lock) _byQuest.TryGetValue(questId, out reqs);

            // Not a weapon quest, or the boot pass has not reached it yet: nothing to do.
            if (reqs == null || reqs.Count == 0) return;

            // Queue a fresh pass for this player, so the build is worked out against what they can get now.
            profileBuilds.Prepare(sessionId);

            _ = Task.Run(async () =>
            {
                try
                {
                    await SaveWhenReady(sessionId, reqs).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    logger.Warning($"Gunsmith Guide: could not save the build(s) for quest {questId}: {ex.Message}");
                }
            });
        }

        private async Task SaveWhenReady(MongoId sessionId, List<Req> reqs)
        {
            // The per-profile worker runs at the lowest priority, so give it time rather than racing it.
            for (var wait = 0; wait < 90 && !_ready; wait++) await Task.Delay(1000).ConfigureAwait(false);

            foreach (var req in reqs)
            {
                ProfileBuildDto? answer = null;

                for (var attempt = 0; attempt < 60; attempt++)
                {
                    answer = profileBuilds.Find(sessionId, req.Build.Key);
                    if (answer != null) break;
                    await Task.Delay(1000).ConfigureAwait(false);
                }

                if (answer == null)
                {
                    Say($"Gunsmith Guide: gave up waiting for the build for '{req.QuestName}' - " +
                        "it will be tried again next time the quest is accepted.");
                    continue;
                }

                if (answer.Tree == null || answer.Tree.Count == 0 || answer.Status is not ("ok" or "repaired"))
                {
                    Say($"Gunsmith Guide: no saveable build for '{req.QuestName}' - " +
                        (string.IsNullOrEmpty(answer.Why) ? $"status {answer.Status}." : answer.Why));
                    continue;
                }

                if (!answer.WeaponTemplate.TryParseMongoId(out var weapon)) continue;

                // One save at a time: each one edits the player's profile.
                await _saveLock.WaitAsync().ConfigureAwait(false);

                try
                {
                    var outcome = await presetWriter
                        .Save(sessionId, answer.QuestName, answer.WeaponName, weapon, answer.Tree)
                        .ConfigureAwait(false);

                    if (outcome.Saved)
                        Say($"Gunsmith Guide: saved the build '{outcome.Name}' for {sessionId}.");
                    else
                        Say($"Gunsmith Guide: did not save the build for '{req.QuestName}' - {outcome.Reason}.");
                }
                finally
                {
                    _saveLock.Release();
                }
            }
        }

        private void Say(string line)
        {
            if (Config.LogSaves) logger.Info(line);
        }
    }

    /// <summary>Runs just after the server has accepted a quest.</summary>
    public sealed class QuestAcceptPatch : AbstractPatch
    {
        protected override MethodBase? GetTargetMethod() =>
            AccessTools.Method(typeof(QuestController), nameof(QuestController.AcceptQuest));

        [PatchPostfix]
        public static void Postfix(AcceptQuestRequestData acceptedQuest, MongoId sessionID)
        {
            try
            {
                Guide.Instance?.OnQuestAccepted(sessionID, acceptedQuest?.QuestId.ToString() ?? "");
            }
            catch
            {
                // Never let a helper break accepting a quest.
            }
        }
    }
}
