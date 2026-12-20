using System;
using System.Collections.Generic;
using RimAgent.Core;
using Verse;

namespace RimAgent.Domain
{
    // First-class server-side user object representing a single connected/configured AI Agent.
    internal sealed class AgentClient
    {
        private readonly Dictionary<string, long> cooldowns = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

        public AgentProfile Profile { get; }
        public string AgentId => Profile.AgentId;
        public List<IAgentObserver> Observers { get; } = new List<IAgentObserver>();
        private readonly AgentPresence presence = new AgentPresence();
        public int ActiveStreams => presence.Streams;
        public bool IsOnline => presence.IsOnline;
        public void AdjustStreams(int delta) => presence.AdjustStreams(delta);

        public AgentClient(AgentProfile profile)
        {
            Profile = profile ?? new AgentProfile();
            Observers.Add(new PawnLifecycleAndStatusObserver());
            Observers.Add(new PawnLocationObserver());
            Observers.Add(new PawnIdleObserver());
        }

        public PawnHandle ResolvePawn()
        {
            return PawnResolver.Resolve(Profile);
        }

        public void Touch()
        {
            presence.Touch();
        }

        public bool CooldownReady(string key, long nowMs, long cooldownMs)
        {
            if (cooldowns.TryGetValue(key, out long last) && (nowMs - last) < cooldownMs)
                return false;
            cooldowns[key] = nowMs;
            return true;
        }

        private string observedPawn;
        public void ResetObservers()
        {
            cooldowns.Clear();
            Observers.RemoveAll(o => o is PawnLifecycleAndStatusObserver or PawnLocationObserver or PawnIdleObserver);
            Observers.Add(new PawnLifecycleAndStatusObserver());
            Observers.Add(new PawnLocationObserver());
            Observers.Add(new PawnIdleObserver());
            observedPawn = Profile.PawnThingId;
        }

        public void TickObservers(ColonySession colony, long nowMs)
        {
            if (colony == null) return;
            if (observedPawn != Profile.PawnThingId) ResetObservers();
            PawnHandle handle = ResolvePawn();
            for (int i = 0; i < Observers.Count; i++)
            {
                try
                {
                    Observers[i].Observe(this, colony, handle, nowMs);
                }
                catch (Exception e)
                {
                    Log.Warning("[RimAgent] Observer " + Observers[i].Name + " failed for " + AgentId + ": " + e.Message);
                }
            }
        }
    }

    internal sealed class PawnLifecycleAndStatusObserver : IAgentObserver
    {
        public string Name => "PawnLifecycleAndStatus";
        private bool initialized;
        private bool lastDead;
        private bool lastDowned;
        private bool lastMental;

        public void Observe(AgentClient client, ColonySession colony, PawnHandle handle, long nowMs)
        {
            if (!handle.Found || handle.Pawn == null) return;
            Pawn p = handle.Pawn;

            bool dead = p.Dead;
            bool downed = !dead && p.Downed;
            bool mental = !dead && p.InMentalState;

            if (!initialized)
            {
                initialized = true;
                lastDead = dead;
                lastDowned = downed;
                lastMental = mental;
                return;
            }

            if (dead && !lastDead)
                colony.EmitEvent("pawn_died", "urgent", p.LabelShort + " 已阵亡！", client.AgentId);
            else if (!dead && lastDead)
                colony.EmitEvent("pawn_resurrected", "high", p.LabelShort + " 复活归来！", client.AgentId);

            if (downed && !lastDowned)
                colony.EmitEvent("pawn_downed", "urgent", p.LabelShort + " 倒地了，需要救援！", client.AgentId);
            if (mental && !lastMental)
                colony.EmitEvent("pawn_mental", "high", p.LabelShort + " 精神崩溃了！", client.AgentId);

            lastDead = dead;
            lastDowned = downed;
            lastMental = mental;

            if (dead) return;

            float hp = (p.health != null && p.health.summaryHealth != null) ? p.health.summaryHealth.SummaryHealthPercent : 1f;
            if (hp < AgentConfig.Current.InjuryThreshold && client.CooldownReady("injured", nowMs, AgentConfig.Current.EventCooldownSec * 1000L))
                colony.EmitEvent("pawn_injured", "high", p.LabelShort + " 受伤（健康度 " + ((int)(hp * 100)) + "%）。", client.AgentId, new { hp, threshold = AgentConfig.Current.InjuryThreshold });

            float mood = (p.needs != null && p.needs.mood != null) ? p.needs.mood.CurLevelPercentage : 1f;
            if (mood < AgentConfig.Current.MoodThreshold && client.CooldownReady("low_mood", nowMs, AgentConfig.Current.EventCooldownSec * 1000L))
                colony.EmitEvent("pawn_low_mood", "normal", p.LabelShort + " 心情很低（" + ((int)(mood * 100)) + "%）。", client.AgentId, new { mood, threshold = AgentConfig.Current.MoodThreshold });

            float food = (p.needs != null && p.needs.food != null) ? p.needs.food.CurLevelPercentage : 1f;
            if (food < AgentConfig.Current.HungerThreshold && client.CooldownReady("hungry", nowMs, AgentConfig.Current.EventCooldownSec * 1000L))
                colony.EmitEvent("pawn_hungry", "normal", p.LabelShort + " 非常饥饿（饱食度 " + ((int)(food * 100)) + "%）。", client.AgentId, new { food, threshold = AgentConfig.Current.HungerThreshold });
        }
    }

    internal sealed class PawnLocationObserver : IAgentObserver
    {
        public string Name => "PawnLocation";
        private string lastLocation;

        public void Observe(AgentClient client, ColonySession colony, PawnHandle handle, long nowMs)
        {
            if (!handle.Bound) return;
            if (lastLocation == null)
            {
                lastLocation = handle.Location;
                return;
            }
            if (handle.Location != lastLocation)
            {
                string prev = lastLocation;
                lastLocation = handle.Location;
                string name = handle.Pawn != null ? handle.Pawn.LabelShort : client.Profile.DisplayName;
                string extra = string.IsNullOrEmpty(handle.Holder) ? "" : ("（" + handle.Holder + "）");
                colony.EmitEvent("pawn_location_changed", "normal",
                    name + " 位置状态变更：" + prev + " → " + handle.Location + extra,
                    client.AgentId);
            }
        }
    }

    internal sealed class PawnIdleObserver : IAgentObserver
    {
        public string Name => "PawnIdle";
        private long idleStartMs;

        public void Observe(AgentClient client, ColonySession colony, PawnHandle handle, long nowMs)
        {
            if (!handle.CanActOnMap || handle.Pawn == null)
            {
                idleStartMs = 0;
                return;
            }
            Pawn p = handle.Pawn;
            if (p.drafter != null && p.drafter.Drafted) { idleStartMs = 0; return; }

            bool idle = IsIdle(p);
            if (!idle) { idleStartMs = 0; return; }

            if (idleStartMs == 0) { idleStartMs = nowMs; return; }

            if ((nowMs - idleStartMs) >= AgentConfig.Current.IdleAfterSec * 1000L)
            {
                int cdSec = Math.Max(0, client.Profile.IdleCooldownSec);
                if (client.CooldownReady("idle", nowMs, cdSec * 1000L))
                {
                    colony.EmitEvent("pawn_idle", "low",
                        p.LabelShort + " 当前空闲。", client.AgentId, new { idleMs = nowMs - idleStartMs, job = p.CurJobDef?.defName });
                }
                idleStartMs = nowMs;
            }
        }

        public static bool IsIdle(Pawn p)
        {
            if (p == null || !p.Spawned || p.Dead || p.Downed || p.InMentalState) return false;
            if (p.drafter != null && p.drafter.Drafted) return false;
            if (p.jobs == null || p.jobs.curJob == null || p.jobs.curJob.def == null) return true;
            string dn = p.jobs.curJob.def.defName;
            return AgentConfig.Current.IdleJobs?.Contains(dn) == true;
        }
    }
}
