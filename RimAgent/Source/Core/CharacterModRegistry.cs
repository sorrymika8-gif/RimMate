using System;
using System.Collections.Generic;
using RimAgent.Domain;
using UnityEngine;
using Verse;

namespace RimAgent
{
    /// <summary>
    /// XML Def declared by character mods (which hard-depend on rimagent.core) to register
    /// their persona system prompt, default colonist race/name binding, and inspect-card portrait.
    /// </summary>
    public class AgentCharacterDef : Def
    {
        public string characterId = "";
        public string displayName = "";
        public string raceDefName = "";
        public string pawnKindDefName = "";
        public string defaultPawnName = "";
        public string preferredAgentId = "";
        public string preferredHarnessKind = "";
        public List<string> mentionAliases = new List<string>();
        public string chatColor = "#7DD3FC";
        public string portraitTexPath = "";
        public string portraitAuthor = "";
        public int priority = 100;
        /// <summary>
        /// Opt-in policy controlled by each character mod: when true, pawns of this character keep
        /// RimAgent multipliers even while unbound; defaults to false (multipliers revert to 1x when unbound/switched away).
        /// </summary>
        public bool keepMultipliersWhenUnbound = false;
        public string systemPrompt = "";
    }
}

namespace RimAgent.Core
{
    public static class CharacterModRegistry
    {
        private static readonly object Sync = new object();
        private static readonly List<AgentCharacterDef> Registered = new List<AgentCharacterDef>();
        private static readonly Dictionary<string, Texture2D> PortraitCache = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
        private static volatile HashSet<string> RaceDefNamesSnapshot = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static volatile HashSet<string> RetainUnboundRaceDefNamesSnapshot = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static volatile HashSet<string> RetainUnboundPawnKindDefNamesSnapshot = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public static bool IsCharacterRaceFast(string raceDefName)
        {
            if (string.IsNullOrEmpty(raceDefName)) return false;
            return RaceDefNamesSnapshot.Contains(raceDefName);
        }

        /// <summary>
        /// Lock-free hot-path check: returns true only if the pawn's character mod explicitly opted into
        /// keeping RimAgent multipliers while unbound (AgentCharacterDef.keepMultipliersWhenUnbound == true).
        /// </summary>
        public static bool KeepsMultipliersWhenUnboundFast(Pawn pawn)
        {
            if (pawn == null) return false;
            HashSet<string> races = RetainUnboundRaceDefNamesSnapshot;
            if (races.Count > 0 && pawn.def != null && races.Contains(pawn.def.defName))
                return true;
            HashSet<string> kinds = RetainUnboundPawnKindDefNamesSnapshot;
            if (kinds.Count > 0 && pawn.kindDef != null && kinds.Contains(pawn.kindDef.defName))
                return true;
            return false;
        }

        /// <summary>
        /// Allows a character mod (e.g. from its own Mod Settings) to toggle whether its character retains
        /// RimAgent multipliers when unbound, safely refreshing caches and rescaling injuries on drop.
        /// </summary>
        public static bool SetKeepMultipliersWhenUnbound(string characterId, bool keep)
        {
            AgentCharacterDef def = FindByCharacterId(characterId);
            if (def == null) return false;

            var prevHealthByPawn = new List<KeyValuePair<Pawn, float>>();
            if (Current.ProgramState == ProgramState.Playing)
            {
                foreach (Pawn p in AgentPawnStats.EnumeratePlayerPawns())
                {
                    if (p == null) continue;
                    if (FindByPawn(p) == def)
                    {
                        prevHealthByPawn.Add(new KeyValuePair<Pawn, float>(p, AgentPawnStats.GetHealthScaleMultiplier(p)));
                    }
                }
            }

            lock (Sync)
            {
                def.keepMultipliersWhenUnbound = keep;
                RebuildRaceSnapshotLocked();
            }

            for (int i = 0; i < prevHealthByPawn.Count; i++)
            {
                Pawn p = prevHealthByPawn[i].Key;
                float prevMult = prevHealthByPawn[i].Value;
                if (!keep)
                    AgentPawnStats.HandlePawnUnbound(p, prevMult);
                else
                    AgentPawnStats.ClearStatCachesForPawn(p);
            }

            if (prevHealthByPawn.Count == 0)
                AgentPawnStats.ClearAllStatCaches();

            return true;
        }

        /// <summary>
        /// Rebuilds lock-free snapshots after a character mod mutates its AgentCharacterDef fields directly.
        /// </summary>
        public static void RefreshRuntimePolicies()
        {
            lock (Sync)
            {
                RebuildRaceSnapshotLocked();
            }
            AgentPawnStats.ClearAllStatCaches();
        }

        private static void RebuildRaceSnapshotLocked()
        {
            var nextRaces = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var nextRetainRaces = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var nextRetainKinds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < Registered.Count; i++)
            {
                AgentCharacterDef d = Registered[i];
                if (d == null) continue;
                string race = !string.IsNullOrWhiteSpace(d.raceDefName) ? d.raceDefName.Trim() : "";
                string kind = !string.IsNullOrWhiteSpace(d.pawnKindDefName) ? d.pawnKindDefName.Trim() : "";
                if (race.Length > 0)
                    nextRaces.Add(race);
                if (d.keepMultipliersWhenUnbound)
                {
                    if (race.Length > 0) nextRetainRaces.Add(race);
                    if (kind.Length > 0) nextRetainKinds.Add(kind);
                }
            }
            RaceDefNamesSnapshot = nextRaces;
            RetainUnboundRaceDefNamesSnapshot = nextRetainRaces;
            RetainUnboundPawnKindDefNamesSnapshot = nextRetainKinds;
        }

        public static IReadOnlyList<AgentCharacterDef> All
        {
            get
            {
                lock (Sync)
                {
                    return new List<AgentCharacterDef>(Registered);
                }
            }
        }

        public static bool HasAny
        {
            get
            {
                lock (Sync)
                {
                    return Registered.Count > 0;
                }
            }
        }

        public static void InitializeFromDefs()
        {
            lock (Sync)
            {
                Registered.Clear();
                PortraitCache.Clear();

                List<AgentCharacterDef> defs = DefDatabase<AgentCharacterDef>.AllDefsListForReading;
                if (defs != null)
                {
                    foreach (AgentCharacterDef d in defs)
                    {
                        if (d == null) continue;
                        AddOrReplaceLocked(d);
                    }
                }
                SortLocked();
                RebuildRaceSnapshotLocked();
            }

            EnsureUnifiedRaceStats();

            IReadOnlyList<AgentCharacterDef> snapshot = All;
            if (snapshot.Count > 0)
            {
                var names = new List<string>();
                foreach (AgentCharacterDef d in snapshot)
                    names.Add((d.characterId ?? d.defName) + "(" + (d.raceDefName ?? "?") + ")");
                AgentLog.Info("Loaded " + snapshot.Count + " character mod(s) & system prompts: " + string.Join(", ", names));
            }
            else
            {
                AgentLog.Info("No AgentCharacterDef character mods active.");
            }
        }

        public static void Register(AgentCharacterDef def)
        {
            if (def == null) return;
            lock (Sync)
            {
                AddOrReplaceLocked(def);
                SortLocked();
                RebuildRaceSnapshotLocked();
            }
            EnsureUnifiedRaceStats();
        }

        private static void EnsureUnifiedRaceStats()
        {
            foreach (AgentCharacterDef d in All)
            {
                if (d == null || string.IsNullOrWhiteSpace(d.raceDefName)) continue;
                ThingDef raceDef = DefDatabase<ThingDef>.GetNamedSilentFail(d.raceDefName.Trim());
                if (raceDef == null || raceDef.race == null) continue;
                // Keep base race health scale at 1.0; runtime health multiplier is governed dynamically
                // by RimAgent Mod Settings (AgentPawnStats) so players can tune it freely without double-scaling.
                raceDef.race.baseHealthScale = 1.0f;
                if (raceDef.race.lifeExpectancy < 999999f)
                    raceDef.race.lifeExpectancy = 999999f;
            }
        }

        private static void AddOrReplaceLocked(AgentCharacterDef def)
        {
            string key = NormalizeKey(def);
            for (int i = 0; i < Registered.Count; i++)
            {
                if (string.Equals(NormalizeKey(Registered[i]), key, StringComparison.OrdinalIgnoreCase))
                {
                    Registered[i] = def;
                    return;
                }
            }
            Registered.Add(def);
        }

        private static void SortLocked()
        {
            Registered.Sort((a, b) =>
            {
                int cmp = a.priority.CompareTo(b.priority);
                if (cmp != 0) return cmp;
                return string.Compare(a.defName ?? "", b.defName ?? "", StringComparison.OrdinalIgnoreCase);
            });
        }

        private static string NormalizeKey(AgentCharacterDef d)
        {
            if (!string.IsNullOrWhiteSpace(d.characterId)) return d.characterId.Trim();
            if (!string.IsNullOrWhiteSpace(d.raceDefName)) return d.raceDefName.Trim();
            return d.defName ?? "";
        }

        public static AgentCharacterDef FindByCharacterId(string characterId)
        {
            if (string.IsNullOrWhiteSpace(characterId)) return null;
            string clean = characterId.Trim();
            lock (Sync)
            {
                foreach (AgentCharacterDef d in Registered)
                {
                    if (string.Equals(d.characterId, clean, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(d.defName, clean, StringComparison.OrdinalIgnoreCase))
                        return d;
                }
            }
            return null;
        }

        public static AgentCharacterDef FindByRace(string raceDefName)
        {
            if (string.IsNullOrWhiteSpace(raceDefName)) return null;
            string clean = raceDefName.Trim();
            lock (Sync)
            {
                foreach (AgentCharacterDef d in Registered)
                {
                    if (string.Equals(d.raceDefName, clean, StringComparison.OrdinalIgnoreCase))
                        return d;
                }
            }
            return null;
        }

        public static AgentCharacterDef FindByPawn(Pawn pawn)
        {
            if (pawn == null) return null;
            string race = pawn.def != null ? pawn.def.defName : null;
            string kind = pawn.kindDef != null ? pawn.kindDef.defName : null;
            lock (Sync)
            {
                foreach (AgentCharacterDef d in Registered)
                {
                    if (!string.IsNullOrEmpty(race) && string.Equals(d.raceDefName, race, StringComparison.OrdinalIgnoreCase))
                        return d;
                    if (!string.IsNullOrEmpty(kind) && string.Equals(d.pawnKindDefName, kind, StringComparison.OrdinalIgnoreCase))
                        return d;
                }
            }
            return null;
        }

        public static string ResolveTargetAgentId(AgentCharacterDef def)
        {
            if (def == null) return "";
            if (!string.IsNullOrWhiteSpace(def.preferredAgentId)) return def.preferredAgentId.Trim();
            if (!string.IsNullOrWhiteSpace(def.characterId)) return def.characterId.Trim();
            return def.defName ?? "";
        }

        public static AgentCharacterDef ResolveForAgent(string agentId)
        {
            if (string.IsNullOrWhiteSpace(agentId)) return null;
            string aid = agentId.Trim();
            lock (Sync)
            {
                // A desktop app can host multiple agents. Only a unique, explicit ID
                // can assign a pawn to an additional slot.
                AgentCharacterDef match = null;
                foreach (AgentCharacterDef d in Registered)
                {
                    if (!string.Equals(d.characterId?.Trim(), aid, StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(ResolveTargetAgentId(d), aid, StringComparison.OrdinalIgnoreCase)) continue;
                    if (match != null) return null;
                    match = d;
                }
                return match;
            }
        }

        /// <summary>
        /// Called by character mods immediately after spawning their character pawn (e.g. arrival drop pod)
        /// so RimAgent binds it right away without waiting for periodic ticks.
        /// </summary>
        public static void NotifyCharacterPawnSpawned(Pawn pawn)
        {
            if (pawn == null) return;
            ColonySession col = RuntimeHost.ActiveColony;
            if (col == null) return;
            col.Agents.TryAutoBindCharacterPawn(pawn, col);
        }

        /// <summary>
        /// Returns the portrait Texture2D for the given pawn if it belongs to a registered character mod.
        /// Must be called on the Unity main thread.
        /// </summary>
        public static Texture2D GetPortraitTexture(Pawn pawn, out AgentCharacterDef characterDef)
        {
            characterDef = FindByPawn(pawn);
            if (characterDef == null || string.IsNullOrWhiteSpace(characterDef.portraitTexPath))
                return null;

            string path = characterDef.portraitTexPath.Trim();
            if (PortraitCache.TryGetValue(path, out Texture2D cached))
                return cached;

            Texture2D tex = ContentFinder<Texture2D>.Get(path, reportFailure: false);
            PortraitCache[path] = tex;
            return tex;
        }

        public static string BuildSkillSystemPromptSection(string agentId = null, string harnessKind = null)
        {
            // Installed skills outlive a game, a binding and even the character pack.
            string id = string.IsNullOrWhiteSpace(agentId) ? "default" : agentId.Trim();
            return "\n<!-- RIMAGENT_CHARACTER_PROMPTS_BEGIN -->\n" +
                   "## 当前小人的人设\n\n本接入使用 agentId=`" + id + "`。进入或恢复游戏、收到 persona_changed、agent_auto_bound 或切换绑定后，" +
                   "可通过 rimagent_get_colony 查询 myAgent.pawn 与 myAgent.systemPrompt。只扮演当前小人，人设为空或解绑时放下旧人设。\n" +
                   "<!-- RIMAGENT_CHARACTER_PROMPTS_END -->\n";
        }

        public static object SerializeDef(AgentCharacterDef d) => SerializeDef(d, includePrompt: true);

        internal static object SerializeDef(AgentCharacterDef d, bool includePrompt)
        {
            if (d == null) return null;
            return new
            {
                defName = d.defName,
                characterId = d.characterId,
                displayName = d.displayName,
                raceDefName = d.raceDefName,
                pawnKindDefName = d.pawnKindDefName,
                defaultPawnName = d.defaultPawnName,
                preferredAgentId = d.preferredAgentId,
                effectiveAgentId = ResolveTargetAgentId(d),
                preferredHarnessKind = d.preferredHarnessKind,
                chatColor = d.chatColor,
                portraitTexPath = d.portraitTexPath,
                portraitAuthor = d.portraitAuthor,
                priority = d.priority,
                keepMultipliersWhenUnbound = d.keepMultipliersWhenUnbound,
                systemPrompt = includePrompt ? (d.systemPrompt ?? "").Trim() : null,
            };
        }
    }
}
