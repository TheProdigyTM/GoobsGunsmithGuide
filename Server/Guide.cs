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
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Extensions;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Eft.Quests;
using SPTarkov.Server.Core.Models.Spt.Dialog;
using SPTarkov.Server.Core.Services.Commerce;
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
        WeaponPresetWriter presetWriter,
        MailSendService mailSendService,
        ProfileHelper profileHelper) : IOnLoad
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

        /// <summary>Player and quest pairs already told, this boot, why there is no build - so accepting the
        /// same quest twice does not mail them twice.</summary>
        private readonly HashSet<string> _told = new();
        private volatile bool _ready;

        /// <summary>What the guide remembers about each player + quest + weapon: whether it ever saved the
        /// build, and how many times it put one back after the player deleted it. Kept in
        /// cache\restore-state.json so it survives restarts.</summary>
        private sealed class RestoreState
        {
            public bool Saved { get; set; }
            public int Restores { get; set; }
        }

        private readonly Dictionary<string, RestoreState> _state = new();
        private string _statePath = "";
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

            _statePath = System.IO.Path.Combine(folder, "cache", "restore-state.json");

            try
            {
                if (File.Exists(_statePath))
                {
                    var loaded = JsonSerializer.Deserialize<Dictionary<string, RestoreState>>(File.ReadAllText(_statePath), ReadOpts);
                    if (loaded != null) lock (_lock) foreach (var (key, value) in loaded) _state[key] = value;
                }
            }
            catch (Exception ex)
            {
                logger.Warning($"Gunsmith Guide: could not read restore-state.json, starting fresh ({ex.Message}).");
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

            // The menu hooks: game start, and the build screen's list request. Each in its own try, so one that
            // fails to attach never takes the others (or the server) with it.
            try
            {
                new GameStartPatch().Enable();
                logger.Info("Gunsmith Guide: login check hooked.");
            }
            catch (Exception ex)
            {
                logger.Warning($"Gunsmith Guide: could not hook game start, the login check is off: {ex.Message}");
            }

            try
            {
                new BuildsListPatch().Enable();
                logger.Info("Gunsmith Guide: build-screen check hooked.");
            }
            catch (Exception ex)
            {
                logger.Warning($"Gunsmith Guide: could not hook the build list, the build-screen check is off: {ex.Message}");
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
                    TellPlayer(sessionId, req, answer.Why);
                    continue;
                }

                await TrySave(sessionId, req, answer).ConfigureAwait(false);
            }
        }

        /// <summary>Saves one finished build into the player's weapon builds. True when it was saved.</summary>
        private async Task<bool> TrySave(MongoId sessionId, Req req, ProfileBuildDto answer)
        {
            if (!answer.WeaponTemplate.TryParseMongoId(out var weapon)) return false;

            // One save at a time: each one edits the player's profile.
            await _saveLock.WaitAsync().ConfigureAwait(false);

            try
            {
                var outcome = await presetWriter
                    .Save(sessionId, answer.QuestName, answer.WeaponName, weapon, answer.Tree!)
                    .ConfigureAwait(false);

                if (outcome.Saved)
                {
                    Say($"Gunsmith Guide: saved the build '{outcome.Name}' for {sessionId}.");
                    MarkSaved(sessionId, req);
                    MailBarters(sessionId, req, answer);
                }
                else
                    Say($"Gunsmith Guide: did not save the build for '{req.QuestName}' - {outcome.Reason}.");

                return outcome.Saved;
            }
            finally
            {
                _saveLock.Release();
            }
        }

        // ---------------------------------------------------------------- login check

        private static string StateKey(MongoId sessionId, Req req) => sessionId + "|" + req.QuestId + "|" + req.Build.Key;

        private void MarkSaved(MongoId sessionId, Req req)
        {
            lock (_lock)
            {
                var key = StateKey(sessionId, req);
                if (!_state.TryGetValue(key, out var st)) _state[key] = st = new RestoreState();
                st.Saved = true;
            }

            PersistState();
        }

        private void PersistState()
        {
            try
            {
                string json;
                lock (_lock) json = JsonSerializer.Serialize(_state, new JsonSerializerOptions { WriteIndented = true });
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(_statePath)!);
                File.WriteAllText(_statePath, json);
            }
            catch (Exception ex)
            {
                logger.Warning($"Gunsmith Guide: could not write restore-state.json ({ex.Message}).");
            }
        }

        private readonly Dictionary<string, long> _lastCheck = new();

        /// <summary>Called when a player logs in or opens the build screen - both menu moments, never inside a
        /// raid, and there is no timer anywhere. Makes sure each weapon quest they have active still has its
        /// build in their saved builds. At most once a minute per player.</summary>
        internal void OnMenu(MongoId sessionId)
        {
            if (!Config.Enabled || !Config.RestoreOnLogin) return;

            lock (_lock)
            {
                var now = Environment.TickCount64;
                var key = sessionId.ToString();

                if (_lastCheck.TryGetValue(key, out var last) && now - last < 60_000) return;

                _lastCheck[key] = now;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    await RestoreMissing(sessionId).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    logger.Warning($"Gunsmith Guide: menu check failed: {ex.Message}");
                }
            });
        }

        private async Task RestoreMissing(MongoId sessionId)
        {
            for (var wait = 0; wait < 120 && !_ready; wait++) await Task.Delay(1000).ConfigureAwait(false);
            if (!_ready) return;

            var quests = profileHelper.GetPmcProfile(sessionId)?.Quests;
            if (quests == null) return;

            var active = new HashSet<string>(
                quests.Where(q => q != null && q.Status == QuestStatusEnum.Started).Select(q => q.QId.ToString()));

            var todo = new List<Req>();
            lock (_lock)
                foreach (var id in active)
                    if (_byQuest.TryGetValue(id, out var reqs)) todo.AddRange(reqs);

            if (todo.Count == 0) return;

            var asked = false;

            foreach (var req in todo)
            {
                var key = StateKey(sessionId, req);

                if (presetWriter.Has(sessionId, req.QuestName, req.Build.WeaponName))
                {
                    // Still there. Remember that it has been saved, so a later delete is recognised as one.
                    bool known;
                    lock (_lock) known = _state.TryGetValue(key, out var seen) && seen.Saved;
                    if (!known) MarkSaved(sessionId, req);
                    continue;
                }

                bool deleted;
                int restores;
                lock (_lock)
                {
                    deleted = _state.TryGetValue(key, out var st) && st.Saved;
                    restores = st?.Restores ?? 0;
                }

                if (deleted && restores >= Config.RestoreLimit)
                {
                    Say($"Gunsmith Guide: '{req.QuestName}' build is gone and has already been put back {restores} time(s) for {sessionId}; leaving it.");
                    continue;
                }

                if (!asked)
                {
                    profileBuilds.Prepare(sessionId);
                    asked = true;
                }

                ProfileBuildDto? answer = null;

                for (var attempt = 0; attempt < 60; attempt++)
                {
                    answer = profileBuilds.Find(sessionId, req.Build.Key);
                    if (answer != null) break;
                    await Task.Delay(1000).ConfigureAwait(false);
                }

                if (answer?.Tree == null || answer.Tree.Count == 0 || answer.Status is not ("ok" or "repaired"))
                {
                    // Nothing buildable yet: same message and retry as when the quest is accepted.
                    if (answer != null)
                    {
                        Say($"Gunsmith Guide: no saveable build for '{req.QuestName}' at login - " +
                            (string.IsNullOrEmpty(answer.Why) ? $"status {answer.Status}." : answer.Why));
                        TellPlayer(sessionId, req, answer.Why);
                    }

                    continue;
                }

                if (!await TrySave(sessionId, req, answer).ConfigureAwait(false)) continue;

                bool wasTold;
                lock (_lock) wasTold = _told.Remove(sessionId + "|" + req.QuestId);
                if (wasTold) TellReady(sessionId, req);

                if (deleted)
                {
                    lock (_lock) _state[key].Restores++;
                    PersistState();
                    Say($"Gunsmith Guide: put back the deleted build for '{req.QuestName}' for {sessionId} ({restores + 1} of {Config.RestoreLimit}).");
                }
                else
                {
                    Say($"Gunsmith Guide: made the missing build for '{req.QuestName}' for {sessionId} at login.");
                }
            }
        }

        // ---------------------------------------------------------------- ready mail

        private readonly HashSet<string> _toldBarter = new();

        /// <summary>A saved build can include parts a trader only trades for goods. The assemble window's Buy
        /// Parts can't do trades, so say which parts and what to trade. Once per player and quest per boot.</summary>
        private void MailBarters(MongoId sessionId, Req req, ProfileBuildDto answer)
        {
            if (!Config.MailWhenNoBuild) return;

            try
            {
                var lines = answer.Parts?
                    .Where(p => p.Tier == "barter" && !string.IsNullOrEmpty(p.Barter))
                    .Select(p => $"- {p.Name}: trade {p.Barter}")
                    .Distinct()
                    .ToList();

                if (lines == null || lines.Count == 0) return;

                lock (_lock)
                {
                    if (!_toldBarter.Add(sessionId + "|" + req.QuestId)) return;
                }

                var text = $"Gunsmith Guide: I saved your build for '{req.QuestName}'. Heads up: a trader only trades " +
                           "some of its parts for items, not roubles, and the Buy Parts button can't do trades. " +
                           "You'll need to get these yourself:\n\n" + string.Join("\n", lines);

                mailSendService.SendSystemMessageToPlayer(sessionId, text.Replace("#", "No. "), null,
                    (long)TimeSpan.FromDays(7).TotalSeconds, new List<ProfileChangeEvent>());
            }
            catch (Exception ex)
            {
                logger.Warning($"Gunsmith Guide: could not mail the player about trade parts for '{req.QuestName}': {ex.Message}");
            }
        }

        private void TellReady(MongoId sessionId, Req req)
        {
            if (!Config.MailWhenNoBuild) return;

            try
            {
                mailSendService.SendSystemMessageToPlayer(sessionId,
                    $"Gunsmith Guide: your build for '{req.QuestName}' is ready. Open the build screen and search GG.",
                    null, (long)TimeSpan.FromDays(7).TotalSeconds, new List<ProfileChangeEvent>());
            }
            catch (Exception ex)
            {
                logger.Warning($"Gunsmith Guide: could not mail the player about '{req.QuestName}': {ex.Message}");
            }
        }

        /// <summary>Mails the player, in plain words, why there is no build for this quest yet and what would
        /// unlock it. Once per player and quest per boot. A failed mail is a log line, never a problem.</summary>
        private void TellPlayer(MongoId sessionId, Req req, string? why)
        {
            if (!Config.MailWhenNoBuild) return;

            try
            {
                lock (_lock)
                {
                    if (!_told.Add(sessionId + "|" + req.QuestId)) return;
                }

                var reason = (why ?? "").Trim();

                if (reason.StartsWith("trader level - ", StringComparison.Ordinal))
                    reason = "You can't get these parts yet: " + reason.Substring("trader level - ".Length) + ".";
                else if (reason.StartsWith("flea market - ", StringComparison.Ordinal))
                    reason = "This build needs the flea market: " + reason.Substring("flea market - ".Length) + ".";
                else if (reason.StartsWith("not sold - ", StringComparison.Ordinal))
                    reason = "Some part of this build isn't sold by any trader you can use. " + reason.Substring("not sold - ".Length) + ".";
                else if (reason.Length == 0)
                    reason = "I couldn't work out a build from the parts you can get right now.";

                var text = $"Gunsmith Guide: I can't build '{req.QuestName}' for you yet.\n\n{reason}\n\n" +
                           "I only suggest parts you can actually buy or trade for right now. Once you've sorted that out, " +
                           "I'll check again every few minutes and mail you when the build is ready.";

                mailSendService.SendSystemMessageToPlayer(sessionId, text.Replace("#", "No. "), null,
                    (long)TimeSpan.FromDays(7).TotalSeconds, new List<ProfileChangeEvent>());
            }
            catch (Exception ex)
            {
                logger.Warning($"Gunsmith Guide: could not mail the player about '{req.QuestName}': {ex.Message}");
            }
        }

        private void Say(string line)
        {
            if (Config.LogSaves) logger.Info(line);
        }
    }

    /// <summary>Runs just after a player starts the game session (client/game/start).</summary>
    public sealed class GameStartPatch : AbstractPatch
    {
        protected override MethodBase? GetTargetMethod() =>
            AccessTools.Method(typeof(GameController), nameof(GameController.GameStart));

        [PatchPostfix]
        public static void Postfix(MongoId sessionId)
        {
            try
            {
                Guide.Instance?.OnMenu(sessionId);
            }
            catch
            {
                // Never let a helper break logging in.
            }
        }
    }

    /// <summary>Runs just after the server hands a player their saved builds (client/builds/list), which is when
    /// they open the build screen. Parameters are read by position so a different parameter name can't break it.</summary>
    public sealed class BuildsListPatch : AbstractPatch
    {
        protected override MethodBase? GetTargetMethod() =>
            AccessTools.Method(typeof(SPTarkov.Server.Core.Callbacks.BuildsCallbacks), nameof(SPTarkov.Server.Core.Callbacks.BuildsCallbacks.GetBuilds));

        [PatchPostfix]
        public static void Postfix(object[] __args)
        {
            try
            {
                foreach (var arg in __args)
                    if (arg is MongoId session)
                    {
                        Guide.Instance?.OnMenu(session);
                        break;
                    }
            }
            catch
            {
                // Never let a helper break opening the build screen.
            }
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
