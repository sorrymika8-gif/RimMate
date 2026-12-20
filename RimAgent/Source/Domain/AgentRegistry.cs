using System.Linq;
using System;
using System.Collections.Generic;
using RimAgent.Core;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace RimAgent.Domain
{
    internal sealed class AgentRegistry
    {
        private readonly object sync = new object();
        private readonly ColonyConfigData colonyConfig;
        private readonly Dictionary<string, AgentClient> clients = new Dictionary<string, AgentClient>(StringComparer.OrdinalIgnoreCase);
        private volatile HashSet<string> boundPawnIdsSnapshot = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public AgentRegistry(ColonyConfigData config)
        {
            colonyConfig = config;
            if (colonyConfig.Agents != null)
            {
                foreach (AgentProfile p in colonyConfig.Agents)
                {
                    if (p == null || string.IsNullOrWhiteSpace(p.AgentId)) continue;
                    clients[p.AgentId] = new AgentClient(p);
                }
            }
            RebuildBoundPawnCache();
        }

        public bool IsPawnBoundFast(string pawnThingId)
        {
            if (string.IsNullOrEmpty(pawnThingId)) return false;
            return boundPawnIdsSnapshot.Contains(pawnThingId);
        }

        private void RebuildBoundPawnCache()
        {
            var next = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            lock (sync)
            {
                foreach (AgentClient c in clients.Values)
                {
                    string tid = c?.Profile?.PawnThingId;
                    if (!string.IsNullOrWhiteSpace(tid))
                        next.Add(tid.Trim());
                }
            }
            boundPawnIdsSnapshot = next;
        }

        public AgentClient Get(string agentId)
        {
            if (string.IsNullOrWhiteSpace(agentId)) agentId = "default";
            lock (sync)
            {
                clients.TryGetValue(agentId, out AgentClient c);
                return c;
            }
        }

        public AgentClient GetOrCreate(string agentId)
        {
            if (string.IsNullOrWhiteSpace(agentId)) agentId = "default";
            lock (sync)
            {
                if (clients.TryGetValue(agentId, out AgentClient existing))
                    return existing;

                var profile = new AgentProfile
                {
                    AgentId = agentId,
                    DisplayName = agentId == "default" ? "Agent" : agentId,
                };
                colonyConfig.Agents.Add(profile);
                AgentConfig.Save();

                var created = new AgentClient(profile);
                clients[agentId] = created;
                return created;
            }
        }

        public AgentClient Bind(string agentId, string pawnIdOrName, string displayName = null, string chatColor = null, bool isManual = true)
        {
            if (string.IsNullOrWhiteSpace(agentId)) agentId = "default";
            Pawn matched = PawnResolver.FindByIdOrName(pawnIdOrName);
            if (matched == null)
                throw new InvalidOperationException("No colonist found anywhere in world/maps/corpses matching: " + pawnIdOrName);

            return BindPawnDirect(agentId, matched, displayName, chatColor, isManual);
        }

        public AgentClient BindPawnDirect(string agentId, Pawn matched, string displayName = null, string chatColor = null, bool isManual = true)
        {
            if (string.IsNullOrWhiteSpace(agentId)) agentId = "default";
            if (matched == null)
                throw new InvalidOperationException("Cannot bind null pawn");
            if (!PawnResolver.IsPlayerColonist(matched))
                throw new InvalidOperationException("safety_block: only player colonists can be bound");

            AgentClient client = GetOrCreate(agentId);
            string prevPawnId = client.Profile.PawnThingId ?? "";
            Pawn prevPawn = !string.IsNullOrEmpty(prevPawnId) && !string.Equals(prevPawnId, matched.ThingID, StringComparison.Ordinal)
                ? PawnResolver.FindById(prevPawnId)
                : null;
            float prevPawnHealthMult = prevPawn != null ? AgentPawnStats.GetHealthScaleMultiplier(prevPawn) : 1f;
            AgentCharacterDef charDef = CharacterModRegistry.FindByPawn(matched);
            bool inheritedName = UsesPawnName(client.Profile);

            client.Profile.PawnThingId = matched.ThingID;
            client.Profile.FallbackName = matched.LabelShort ?? "";
            if (isManual) client.Profile.UserBoundManually = true;

            if (charDef != null)
            {
                ApplyCharacterMetaToProfile(client.Profile, charDef, overwriteDisplayName: inheritedName);
            }
            else
            {
                client.Profile.CharacterId = "";
                client.Profile.PreferredRaceDefName = "";
                if (inheritedName) client.Profile.DisplayName = matched.LabelShort ?? agentId;
            }

            if (!string.IsNullOrWhiteSpace(displayName))
                client.Profile.DisplayName = displayName.Trim();
            else if (string.IsNullOrWhiteSpace(client.Profile.DisplayName) || client.Profile.DisplayName == "Agent" || client.Profile.DisplayName == agentId)
                client.Profile.DisplayName = matched.LabelShort ?? agentId;

            if (!string.IsNullOrWhiteSpace(chatColor))
                client.Profile.ChatColor = chatColor.Trim();

            RebuildBoundPawnCache();
            AgentConfig.Save();

            AgentPawnStats.ClearStatCachesForPawn(matched);
            if (prevPawn != null)
                AgentPawnStats.HandlePawnUnbound(prevPawn, prevPawnHealthMult);

            bool pawnChanged = !string.Equals(prevPawnId, matched.ThingID, StringComparison.Ordinal);
            if (pawnChanged) client.ResetObservers();
            if (isManual && pawnChanged) PawnPersona.Notify(agentId);
            if (isManual && pawnChanged && Current.ProgramState == ProgramState.Playing && !AgentConfig.TestMode)
            {
                try
                {
                    string pawnLabel = matched.LabelShort ?? matched.ThingID;
                    string verb = string.IsNullOrEmpty(prevPawnId) ? "已绑定控制" : "已切换控制";
                    Messages.Message("[RimAgent] " + agentId + " " + verb + "：" + pawnLabel, new LookTargets(matched), MessageTypeDefOf.NeutralEvent, historical: false);
                }
                catch { }
            }

            return client;
        }

        public bool Unbind(string agentId)
        {
            if (string.IsNullOrWhiteSpace(agentId)) agentId = "default";
            Pawn prevPawn = null;
            float prevMult = 1f;
            lock (sync)
            {
                if (!clients.TryGetValue(agentId, out AgentClient client)) return false;
                string prevId = client.Profile.PawnThingId;
                if (!string.IsNullOrEmpty(prevId))
                {
                    prevPawn = PawnResolver.FindById(prevId);
                    if (prevPawn != null) prevMult = AgentPawnStats.GetHealthScaleMultiplier(prevPawn);
                }
                if (UsesPawnName(client.Profile)) client.Profile.DisplayName = client.AgentId;
                client.Profile.PawnThingId = "";
                client.Profile.FallbackName = "";
                client.Profile.CharacterId = "";
                client.Profile.PreferredRaceDefName = "";
                client.Profile.UserBoundManually = true;
                client.ResetObservers();
            }
            RebuildBoundPawnCache();
            AgentConfig.Save();
            if (prevPawn != null)
                AgentPawnStats.HandlePawnUnbound(prevPawn, prevMult);
            PawnPersona.Notify(agentId);
            return true;
        }

        private static bool UsesPawnName(AgentProfile profile) =>
            profile.DisplayName == profile.FallbackName ||
            profile.DisplayName == CharacterModRegistry.FindByCharacterId(profile.CharacterId)?.displayName;

        private static void ApplyCharacterMetaToProfile(AgentProfile profile, AgentCharacterDef charDef, bool overwriteDisplayName = false)
        {
            if (profile == null || charDef == null) return;
            profile.CharacterId = charDef.characterId ?? charDef.defName ?? "";
            profile.PreferredRaceDefName = charDef.raceDefName ?? "";

            if (overwriteDisplayName || string.IsNullOrWhiteSpace(profile.DisplayName) ||
                profile.DisplayName == "Agent" || string.Equals(profile.DisplayName, profile.AgentId, StringComparison.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrWhiteSpace(charDef.displayName))
                    profile.DisplayName = charDef.displayName.Trim();
            }

            if ((string.IsNullOrWhiteSpace(profile.ChatColor) || profile.ChatColor == "#7DD3FC") &&
                !string.IsNullOrWhiteSpace(charDef.chatColor))
            {
                profile.ChatColor = charDef.chatColor.Trim();
            }
        }

        /// <summary>
        /// Applies character metadata and automatic bindings. Persona text is resolved from the pawn.
        /// </summary>
        public bool ApplyCharacterModDefaults(ColonySession session = null)
        {
            if (!AgentConfig.Current.AutoBindCharacters) return false;
            IReadOnlyList<AgentCharacterDef> chars = CharacterModRegistry.All;
            if (chars.Count == 0) return false;

            bool changed = false;

            // Collect (agentId, AgentCharacterDef) pairs to sync:
            // 1. Every active character mod's effective target agentId
            // 2. An enabled slot explicitly using the character's ID.
            var assignments = new List<KeyValuePair<string, AgentCharacterDef>>();
            var assignedAgents = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (AgentCharacterDef c in chars)
            {
                string aid = CharacterModRegistry.ResolveTargetAgentId(c);
                if (CharacterModRegistry.ResolveForAgent(aid) == c && assignedAgents.Add(aid))
                    assignments.Add(new KeyValuePair<string, AgentCharacterDef>(aid, c));
            }

            if (AgentConfig.Current?.Harnesses != null)
            {
                foreach (HarnessConfig h in AgentConfig.Current.Harnesses)
                {
                    if (h == null || !h.Enabled || string.IsNullOrWhiteSpace(h.AgentId)) continue;
                    string aid = h.AgentId.Trim();
                    if (assignedAgents.Contains(aid)) continue;
                    AgentCharacterDef resolved = CharacterModRegistry.ResolveForAgent(aid);
                    if (resolved != null && assignedAgents.Add(aid))
                        assignments.Add(new KeyValuePair<string, AgentCharacterDef>(aid, resolved));
                }
            }

            foreach (var kvp in assignments)
            {
                string agentId = kvp.Key;
                AgentCharacterDef c = kvp.Value;
                AgentClient client = GetOrCreate(agentId);

                // Always refresh unified AI appearance/rules on already-bound character pawns (even in existing saves)
                PawnHandle currentHandle = client.ResolvePawn();
                if (currentHandle.Found && currentHandle.Pawn != null)
                {
                    CharacterPawnNormPatch.ApplyUnifiedCharacterRules(currentHandle.Pawn);
                }

                // Manual bindings in older configs may carry the original slot's character.
                // Repair metadata from the actual pawn without undoing a manual unbind.
                bool manual = client.Profile.UserBoundManually;
                var actual = manual || currentHandle.Found ? CharacterModRegistry.FindByPawn(currentHandle.Pawn) : c;
                if (!string.Equals(client.Profile.CharacterId, actual?.characterId ?? actual?.defName ?? "", StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(client.Profile.PreferredRaceDefName, actual?.raceDefName ?? "", StringComparison.OrdinalIgnoreCase))
                {
                    if (actual != null) ApplyCharacterMetaToProfile(client.Profile, actual);
                    else
                    {
                        client.Profile.CharacterId = "";
                        client.Profile.PreferredRaceDefName = "";
                        if (currentHandle.Pawn != null && client.Profile.DisplayName == c.displayName)
                            client.Profile.DisplayName = currentHandle.Pawn.LabelShort;
                    }
                    changed = true;
                }
                if (manual || currentHandle.Bound) continue;
                Pawn targetPawn = PawnResolver.FindPlayerColonistByRace(c.raceDefName);
                if (targetPawn != null)
                {
                    client.Profile.PawnThingId = targetPawn.ThingID;
                    client.Profile.FallbackName = targetPawn.LabelShort ?? c.defaultPawnName ?? "";
                    ApplyCharacterMetaToProfile(client.Profile, c);
                    changed = true;
                    AgentLog.Info("Auto-bound agent '" + agentId + "' -> character mod pawn " + targetPawn.LabelShort + " (" + targetPawn.ThingID + ", race=" + c.raceDefName + ")");
                    session?.EmitEvent(
                        "agent_auto_bound",
                        "normal",
                        "已按角色 Mod 默认配置自动绑定 " + client.Profile.DisplayName + " → " + targetPawn.LabelShort + "。",
                        agentId,
                        new { agentId, characterId = c.characterId, pawnThingId = targetPawn.ThingID, pawnName = targetPawn.LabelShort, race = c.raceDefName });
                }
            }

            if (changed)
            {
                RebuildBoundPawnCache();
                AgentConfig.Save();
                AgentPawnStats.ClearAllStatCaches();
            }
            return changed;
        }

        public bool TryAutoBindCharacterPawn(Pawn pawn, ColonySession session = null)
        {
            if (!AgentConfig.Current.AutoBindCharacters || !PawnResolver.IsPlayerColonist(pawn)) return false;
            AgentCharacterDef c = CharacterModRegistry.FindByPawn(pawn);
            if (c == null) return false;

            string agentId = CharacterModRegistry.ResolveTargetAgentId(c);
            if (CharacterModRegistry.ResolveForAgent(agentId) != c ||
                PawnResolver.FindPlayerColonistByRace(c.raceDefName) != pawn) return false;
            AgentClient client = GetOrCreate(agentId);
            if (client.Profile.UserBoundManually || client.ResolvePawn().Bound) return false;

            bool changed = !string.Equals(client.Profile.PawnThingId, pawn.ThingID, StringComparison.Ordinal);
            client.Profile.PawnThingId = pawn.ThingID;
            client.Profile.FallbackName = pawn.LabelShort ?? c.defaultPawnName ?? "";
            ApplyCharacterMetaToProfile(client.Profile, c);
            RebuildBoundPawnCache();
            AgentConfig.Save();
            AgentPawnStats.ClearStatCachesForPawn(pawn);

            if (changed)
            {
                AgentLog.Info("Instant auto-bound spawned character pawn: agent '" + agentId + "' -> " + pawn.LabelShort + " (" + pawn.ThingID + ")");
                session?.EmitEvent(
                    "agent_auto_bound",
                    "normal",
                    "角色 Mod 角色已到达并自动绑定：" + client.Profile.DisplayName + " → " + pawn.LabelShort + "。",
                    agentId,
                    new { agentId, characterId = c.characterId, pawnThingId = pawn.ThingID, pawnName = pawn.LabelShort, race = c.raceDefName });
            }
            return changed;
        }

        public List<AgentClient> ListAll()
        {
            lock (sync)
            {
                return new List<AgentClient>(clients.Values);
            }
        }

        public List<AgentClient> FindAllByPawn(Pawn pawn)
        {
            if (pawn == null) return new List<AgentClient>();
            lock (sync)
                return clients.Values.Where(c => c.Profile.PawnThingId == pawn.ThingID)
                    .OrderByDescending(c => c.IsOnline).ThenBy(c => c.AgentId, StringComparer.OrdinalIgnoreCase).ToList();
        }

        public AgentClient FindByPawn(Pawn pawn) => FindAllByPawn(pawn).FirstOrDefault();
    }
}
