using System.Linq;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using RimAgent.Core;
using RimAgent.Memory;
using RimAgent.Harness;
using RimWorld;
using Verse;

namespace RimAgent.Domain
{
    internal sealed class ColonySession
    {
        private static long globalEventSeq = 0;
        internal static long NextEventSeq() => Interlocked.Increment(ref globalEventSeq);

        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        public CancellationToken Lifetime => lifetime.Token;
        public string SessionId { get; } = Guid.NewGuid().ToString("N");
        public HarnessConnections Connections { get; } = new HarnessConnections();
        public void End() => lifetime.Cancel();

        public string ColonyId { get; }
        public string ColonyName { get; private set; }
        public Game GameRef { get; }
        public MemoryStore Memory { get; }
        public AgentRegistry Agents { get; }

        // Colony-wide diff tracking (scoped to this session, never leaks across reloads)
        private readonly Dictionary<Map, (HashSet<string> Hostiles, int Sites, int Bills)> samples = new();
        private readonly Dictionary<string, long> heartbeats = new(StringComparer.OrdinalIgnoreCase);

        public event Action<EventRecord> OnEventEmitted;

        public ColonySession(string colonyId, string colonyName, Game game)
        {
            ColonyId = colonyId;
            ColonyName = string.IsNullOrWhiteSpace(colonyName) ? "Colony" : colonyName;
            GameRef = game;
            Memory = new MemoryStore(colonyId);
            ColonyConfigData colCfg = AgentConfig.GetOrCreateColonyConfig(colonyId, ColonyName);
            Agents = new AgentRegistry(colCfg);
        }

        public EventRecord EmitEvent(string type, string severity, string summary, string agentId = null, object data = null, string excludeAgentId = null, List<string> targetAgentIds = null)
        {
            long seq = NextEventSeq();
            var rec = new EventRecord
            {
                Seq = seq,
                Id = "ev-" + seq.ToString(CultureInfo.InvariantCulture),
                Ts = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                Tick = Find.TickManager != null ? Find.TickManager.TicksGame : 0,
                ColonyId = ColonyId,
                SessionId = SessionId,
                Type = type ?? "event",
                Severity = severity ?? "normal",
                AgentId = agentId,
                TargetAgentIds = (targetAgentIds != null && targetAgentIds.Count > 0) ? new List<string>(targetAgentIds) : null,
                ExcludeAgentId = excludeAgentId,
                Summary = summary ?? "",
                Data = data,
            };

            Memory.AppendEvent(rec);
            try { OnEventEmitted?.Invoke(rec); }
            catch (Exception e) { Log.Warning("[RimAgent] OnEventEmitted handler failed: " + e.Message); }
            return rec;
        }

        public void TickMonitoring()
        {
            if (Find.TickManager == null) return;

            if (Faction.OfPlayer != null && !string.IsNullOrWhiteSpace(Faction.OfPlayer.Name) && Faction.OfPlayer.Name != ColonyName)
            {
                ColonyName = Faction.OfPlayer.Name;
                AgentConfig.GetOrCreateColonyConfig(ColonyId, ColonyName);
            }

            long nowMs = Environment.TickCount64;

            // 0. Ensure any newly arrived character mod pawns are auto-bound to their default agents
            Agents.ApplyCharacterModDefaults(this);

            foreach (var old in samples.Keys.Where(m => !Find.Maps.Contains(m)).ToArray()) samples.Remove(old);
            foreach (Map map in Find.Maps)
            {
                int mapId = map.uniqueID;
                var ids = new HashSet<string>(map.mapPawns.AllPawnsSpawned
                    .Where(p => Perception.ColonyQuery.IsHostilePawn(p) && !p.Downed).Select(p => p.ThingID));
                int sites = CountConstruction(map), bills = CountBills(map);
                bool known = samples.TryGetValue(map, out var prev);
                samples[map] = (ids, sites, bills);
                if (known ? !prev.Hostiles.SetEquals(ids) : ids.Count > 0)
                    EmitEvent(ids.Count == 0 ? "threat_cleared" : "threat_spotted", ids.Count == 0 ? "normal" : "urgent",
                        $"地图 {mapId} 当前有 {ids.Count} 名未倒地敌对单位。", data: new { mapId, initial = !known,
                            count = ids.Count, thingIds = ids, added = ids.Except(prev.Hostiles ?? new()).ToArray(),
                            removed = prev.Hostiles?.Except(ids).ToArray() });
                if (known && sites != prev.Sites)
                    EmitEvent("construction_count_changed", "normal", $"地图 {mapId} 蓝图及框架数量 {prev.Sites} → {sites}。",
                        data: new { mapId, before = prev.Sites, after = sites });
                if (known && bills != prev.Bills)
                    EmitEvent("bill_count_changed", "normal", $"地图 {mapId} 未暂停生产单的剩余计数 {prev.Bills} → {bills}。",
                        data: new { mapId, before = prev.Bills, after = bills });
            }
            foreach (AgentClient client in Agents.ListAll())
            {
                client.TickObservers(this, nowMs);
                int interval = client.Profile.HeartbeatSec;
                if (!AgentConfig.Current.EnableHeartbeat || interval <= 0) continue;
                if (!heartbeats.TryGetValue(client.AgentId, out long last)) heartbeats[client.AgentId] = nowMs;
                else if (nowMs - last >= interval * 1000L)
                {
                    heartbeats[client.AgentId] = nowMs;
                    EmitEvent("heartbeat", "low", "心跳", client.AgentId, new { interval });
                }
            }
        }

        public static string ComputeColonyId()
        {
            // Use RimWorld's immutable per-save WorldInfo.persistentRandomValue (+ seedString)
            // so renaming the faction, settlement, or ideology never breaks bindings or memory/.
            int persistentRnd = 0;
            string seed = "";
            try
            {
                if (Find.World != null && Find.World.info != null)
                {
                    persistentRnd = Find.World.info.persistentRandomValue;
                    seed = Find.World.info.seedString ?? "";
                }
            }
            catch { }

            string raw = persistentRnd.ToString(CultureInfo.InvariantCulture) + "|" + seed;
            string branch = AgentConfig.Current.MemoryBranch?.Trim();
            if (!string.IsNullOrEmpty(branch)) raw += "|branch|" + branch;
            ulong h = 14695981039346656037UL;
            foreach (char c in raw) { h ^= c; h *= 1099511628211UL; }
            return h.ToString("x16");
        }

        private static int CountConstruction(Map map)
        {
            int c = 0;
            foreach (Thing t in map.listerThings.ThingsInGroup(ThingRequestGroup.Blueprint))
                if (t != null && !t.Destroyed && t.Spawned && t.Faction == Faction.OfPlayer) c++;
            foreach (Thing t in map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingFrame))
                if (t != null && !t.Destroyed && t.Spawned && t.Faction == Faction.OfPlayer) c++;
            return c;
        }

        private static int CountBills(Map map)
        {
            int total = 0;
            foreach (Thing t in map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingArtificial))
            {
                Building_WorkTable wt = t as Building_WorkTable;
                if (wt == null || wt.Destroyed || !wt.Spawned || wt.Faction != Faction.OfPlayer || wt.BillStack == null) continue;
                foreach (Bill b in wt.BillStack.Bills)
                {
                    if (b == null || b.suspended) continue;
                    Bill_Production bp = b as Bill_Production;
                    if (bp != null && bp.repeatMode == BillRepeatModeDefOf.RepeatCount)
                        total += Math.Max(0, bp.repeatCount);
                    else
                        total += 1;
                }
            }
            return total;
        }
    }
}
