using System;
using System.Collections.Generic;
using System.Globalization;
using HarmonyLib;
using RimAgent.Domain;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimAgent.Core
{
    /// <summary>
    /// Dynamic, Mod-Settings-configurable stat &amp; health multipliers for Agent-controlled pawns.
    /// Base rule: multipliers apply while a pawn is bound to an agent and revert to 1x when unbound/switched away
    /// (unless a character mod explicitly opts in via AgentCharacterDef.keepMultipliersWhenUnbound).
    /// </summary>
    public static class AgentPawnStats
    {
        private static readonly List<StatDef> PatchedStats = new List<StatDef>();
        private static bool statPartsInitialized;
        private static float committedHealthScale = 30.0f;

        public static void InitializeStatParts()
        {
            PawnMultiplierConfig cfg = AgentConfig.Current?.PawnMultipliers;
            committedHealthScale = (cfg != null && cfg.Enabled) ? cfg.HealthScale : 1.0f;

            if (statPartsInitialized) return;
            statPartsInitialized = true;

            PatchedStats.Clear();
            AttachStatPart(StatDefOf.WorkSpeedGlobal, c => c.WorkSpeed, "全局工作速度");
            AttachStatPart(StatDefOf.MoveSpeed, c => c.MoveSpeed, "移动速度");
            AttachStatPart(StatDefOf.CarryingCapacity, c => c.CarryingCapacity, "搬运负重");
            AttachStatPart(StatDefOf.ResearchSpeed, c => c.ResearchSpeed, "研究速度");
            AttachStatPart(StatDefOf.GlobalLearningFactor, c => c.LearningSpeed, "技能学习");
            AttachStatPart(StatDefOf.IncomingDamageFactor, c => c.IncomingDamage, "受到伤害");
            AttachStatPart(StatDefOf.MeleeDamageFactor, c => c.MeleeDamage ?? c.OutgoingDamage, "输出伤害");
            AttachStatPart(StatDefOf.MeleeCooldownFactor, c => c.MeleeSpeed ?? c.AttackSpeed, "攻击速度", inverse: true);
            AttachStatPart(StatDefOf.RangedCooldownFactor, c => c.RangedSpeed ?? c.AttackSpeed, "攻击速度", inverse: true);
            AttachStatPart(StatDefOf.AimingDelayFactor, c => c.AimSpeed ?? c.AttackSpeed, "攻击速度", inverse: true);
            AttachStatPart(StatDefOf.InjuryHealingFactor, c => c.Healing ?? c.HealingAndImmunity, "恢复与免疫");
            AttachStatPart(StatDefOf.ImmunityGainSpeed, c => c.Immunity ?? c.HealingAndImmunity, "恢复与免疫");

            if (StatDefOf.MeleeDPS != null && !PatchedStats.Contains(StatDefOf.MeleeDPS))
                PatchedStats.Add(StatDefOf.MeleeDPS);

            ClearAllStatCaches();
            AgentLog.Info("Initialized AgentPawnStats StatParts (" + PatchedStats.Count + " stats, healthScale=" +
                committedHealthScale.ToString("0.##", CultureInfo.InvariantCulture) + "x)");
        }

        private static void AttachStatPart(StatDef stat, Func<PawnMultiplierConfig, float> selector, string label, bool inverse = false)
        {
            if (stat == null) return;
            if (stat.parts == null)
                stat.parts = new List<StatPart>();

            if (!stat.parts.Exists(p => p is AgentStatMultiplierPart))
            {
                stat.parts.Add(new AgentStatMultiplierPart(stat, selector, label, inverse));
            }

            // Ensure RimWorld never freezes this stat in an immutable cache across Mod Settings edits
            stat.immutable = false;
            try
            {
                stat.Worker?.DeleteStatCache();
                stat.Worker?.SetCacheability(stat.cacheable);
            }
            catch { }

            if (!PatchedStats.Contains(stat))
                PatchedStats.Add(stat);
        }

        /// <summary>
        /// Lock-free hot-path check: returns true if the pawn should receive RimAgent multipliers.
        /// </summary>
        public static bool AppliesTo(Pawn pawn)
        {
            if (pawn == null) return false;
            PawnMultiplierConfig cfg = AgentConfig.Current?.PawnMultipliers;
            if (cfg == null || !cfg.Enabled) return false;

            return MatchesTargetScope(pawn);
        }

        private static bool MatchesTargetScope(Pawn pawn)
        {
            if (pawn == null) return false;

            // Core RimAgent rule: multipliers follow active agent binding and revert when unbound/switched away.
            ColonySession col = RuntimeHost.ActiveColony;
            if (col != null && col.Agents.IsPawnBoundFast(pawn.ThingID) && pawn.Faction?.def?.isPlayer == true)
                return true;

            // Character-mod opt-in: each character mod decides for itself whether to keep multipliers when unbound.
            // Pawn generation invokes HealthScale before the player faction exists.
            // Avoid a world lookup on every generated pawn and body part.
            return CharacterModRegistry.KeepsMultipliersWhenUnboundFast(pawn)
                && (pawn.Faction == null || pawn.Faction.def?.isPlayer == true);
        }

        public static float GetHealthScaleMultiplier(Pawn pawn)
        {
            if (!AppliesTo(pawn)) return 1f;
            PawnMultiplierConfig cfg = AgentConfig.Current?.PawnMultipliers;
            return cfg != null ? cfg.HealthScale : 1f;
        }

        public static float GetOutgoingDamageMultiplier(Pawn pawn)
        {
            if (!AppliesTo(pawn)) return 1f;
            PawnMultiplierConfig cfg = AgentConfig.Current?.PawnMultipliers;
            return cfg?.RangedDamage ?? cfg?.OutgoingDamage ?? 1f;
        }

        public static void ClearAllStatCaches()
        {
            for (int i = 0; i < PatchedStats.Count; i++)
            {
                StatDef s = PatchedStats[i];
                if (s == null) continue;
                try
                {
                    s.Worker?.DeleteStatCache();
                    s.Worker?.TryClearCache();
                }
                catch { }
            }
        }

        public static void ClearStatCachesForPawn(Pawn pawn)
        {
            if (pawn == null)
            {
                ClearAllStatCaches();
                return;
            }
            for (int i = 0; i < PatchedStats.Count; i++)
            {
                StatDef s = PatchedStats[i];
                if (s == null) continue;
                try
                {
                    s.Worker?.ClearCacheForThing(pawn);
                    s.Worker?.TryClearCache();
                }
                catch { }
            }
            try { pawn.health?.hediffSet?.DirtyCache(); } catch { }
        }

        /// <summary>
        /// Refreshes stat & health caches after Mod Settings edits.
        /// When rescaleInjuries is true (on settings commit) and health scale decreased,
        /// proportionally scales active body-part injury severities so injured pawns never
        /// lose limbs or die solely from lowering the multiplier slider.
        /// </summary>
        public static void ApplyRuntimeChanges(bool rescaleInjuries = false)
        {
            PawnMultiplierConfig cfg = AgentConfig.Current?.PawnMultipliers;
            if (cfg != null) cfg.Clamp();

            ClearAllStatCaches();

            float targetEffective = (cfg != null && cfg.Enabled) ? cfg.HealthScale : 1.0f;

            if (Current.ProgramState == ProgramState.Playing)
            {
                bool shouldRescale = rescaleInjuries && committedHealthScale > 0.01f && targetEffective < committedHealthScale - 0.001f;
                float ratio = shouldRescale ? (targetEffective / committedHealthScale) : 1f;

                foreach (Pawn p in EnumeratePlayerPawns())
                {
                    if (p == null || p.Dead) continue;

                    if (shouldRescale && MatchesTargetScope(p))
                    {
                        RescaleInjuries(p, ratio);
                    }

                    try { p.health?.hediffSet?.DirtyCache(); } catch { }
                }
            }

            if (rescaleInjuries)
                committedHealthScale = targetEffective;
        }

        /// <summary>
        /// Called when a live pawn is unbound from an agent so lowering its effective HealthScale
        /// from &gt;1x back to 1x will not accidentally kill it if it currently has injuries.
        /// </summary>
        public static void HandlePawnUnbound(Pawn pawn, float previousHealthMultiplier)
        {
            if (pawn == null) return;
            ClearStatCachesForPawn(pawn);

            if (!pawn.Dead && previousHealthMultiplier > 1.001f && !AppliesTo(pawn))
            {
                RescaleInjuries(pawn, 1f / previousHealthMultiplier);
                try { pawn.health?.hediffSet?.DirtyCache(); } catch { }
            }
        }

        public static List<string> ListCurrentlyAffectedPawnNames()
        {
            var names = new List<string>();
            if (Current.ProgramState != ProgramState.Playing) return names;

            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (Pawn p in EnumeratePlayerPawns())
            {
                if (p == null || p.Dead || !AppliesTo(p)) continue;
                if (seen.Add(p.ThingID))
                    names.Add(p.LabelShort ?? p.ThingID);
            }
            return names;
        }

        private static void RescaleInjuries(Pawn pawn, float ratio)
        {
            if (pawn?.health?.hediffSet?.hediffs == null) return;
            if (ratio <= 0f || ratio >= 0.999f) return;

            List<Hediff> hediffs = pawn.health.hediffSet.hediffs;
            for (int i = 0; i < hediffs.Count; i++)
            {
                Hediff_Injury injury = hediffs[i] as Hediff_Injury;
                if (injury == null || injury.Part == null || injury.Severity <= 0f) continue;
                injury.Severity = Mathf.Max(0.01f, injury.Severity * ratio);
            }
        }

        internal static IEnumerable<Pawn> EnumeratePlayerPawns()
        {
            // Use the same identities as binding, including off-map player pawns.
            // A traveler may also be a world pawn. Scale its injuries only once.
            foreach (Pawn p in PawnResolver.ListAllKnownColonists())
                if (!p.Dead) yield return p;
        }
    }

    internal sealed class AgentStatMultiplierPart : StatPart
    {
        private readonly Func<PawnMultiplierConfig, float> selector;
        private readonly string label;
        private readonly bool inverse;

        public AgentStatMultiplierPart(StatDef parent, Func<PawnMultiplierConfig, float> selector, string label, bool inverse = false)
        {
            parentStat = parent;
            this.selector = selector;
            this.label = label ?? "";
            this.inverse = inverse;
        }

        private float GetEffectiveFactor(out float raw)
        {
            raw = 1f;
            PawnMultiplierConfig cfg = AgentConfig.Current?.PawnMultipliers;
            if (cfg == null || !cfg.Enabled) return 1f;
            raw = selector(cfg);
            if (raw <= 0f || float.IsNaN(raw) || float.IsInfinity(raw)) return 1f;
            return inverse ? (1f / raw) : raw;
        }

        public override void TransformValue(StatRequest req, ref float val)
        {
            Pawn p = req.Thing as Pawn;
            if (p == null || !AgentPawnStats.AppliesTo(p)) return;
            float factor = GetEffectiveFactor(out _);
            if (Mathf.Approximately(factor, 1f)) return;
            val *= factor;
        }

        public override string ExplanationPart(StatRequest req)
        {
            Pawn p = req.Thing as Pawn;
            if (p == null || !AgentPawnStats.AppliesTo(p)) return null;
            float factor = GetEffectiveFactor(out float raw);
            if (Mathf.Approximately(factor, 1f)) return null;
            if (inverse)
            {
                return "RimAgent AI 伙伴倍率（" + label + " " + raw.ToString("0.##", CultureInfo.InvariantCulture) + "x）: x" + factor.ToStringPercent();
            }
            return "RimAgent AI 伙伴倍率（" + label + "）: x" + factor.ToStringPercent();
        }
    }

    [HarmonyPatch(typeof(Pawn), nameof(Pawn.HealthScale), MethodType.Getter)]
    internal static class PawnHealthScalePatch
    {
        public static void Postfix(Pawn __instance, ref float __result)
        {
            if (__instance == null) return;
            float mult = AgentPawnStats.GetHealthScaleMultiplier(__instance);
            if (Mathf.Approximately(mult, 1f)) return;
            __result *= mult;
        }
    }

    [HarmonyPatch(typeof(Projectile), nameof(Projectile.DamageAmount), MethodType.Getter)]
    internal static class ProjectileDamageAmountPatch
    {
        public static void Postfix(Projectile __instance, ref int __result)
        {
            if (__instance == null || __result <= 0) return;
            Pawn shooter = __instance.Launcher as Pawn;
            if (shooter == null) return;
            float mult = AgentPawnStats.GetOutgoingDamageMultiplier(shooter);
            if (Mathf.Approximately(mult, 1f)) return;
            __result = Mathf.Max(1, Mathf.RoundToInt(__result * mult));
        }
    }

    [HarmonyPatch(typeof(Pawn), nameof(Pawn.SpecialDisplayStats))]
    internal static class PawnSpecialDisplayStatsPatch
    {
        public static IEnumerable<StatDrawEntry> Postfix(IEnumerable<StatDrawEntry> __result, Pawn __instance)
        {
            foreach (StatDrawEntry entry in __result)
                yield return entry;

            if (__instance == null || !AgentPawnStats.AppliesTo(__instance))
                yield break;

            PawnMultiplierConfig cfg = AgentConfig.Current?.PawnMultipliers;
            if (cfg == null) yield break;

            float effHealth = __instance.HealthScale;
            string healthVal = effHealth.ToString("0.##", CultureInfo.InvariantCulture) + "x (" + effHealth.ToStringPercent() + ")";
            string report = "由 RimAgent Mod 设置动态控制的 AI 伙伴生命值倍率。\n\n" +
                "当前设置倍率：" + cfg.HealthScale.ToString("0.##", CultureInfo.InvariantCulture) + "x\n" +
                "当前生效生命值倍率：" + healthVal + "\n" +
                "可在「选项 → Mod 设置 → RimAgent → 小人数值倍率」中随时调整。";

            yield return new StatDrawEntry(
                StatCategoryDefOf.PawnHealth,
                "生命值倍率 (RimAgent)",
                healthVal,
                report,
                4100);

            float rangedDamage = AgentPawnStats.GetOutgoingDamageMultiplier(__instance);
            if (!Mathf.Approximately(rangedDamage, 1f))
            {
                string dmgVal = rangedDamage.ToString("0.##", CultureInfo.InvariantCulture) + "x (" + rangedDamage.ToStringPercent() + ")";
                yield return new StatDrawEntry(
                    StatCategoryDefOf.PawnCombat,
                    "远程输出伤害倍率 (RimAgent)",
                    dmgVal,
                    cfg.RangedDamage.HasValue
                        ? "当前使用配置文件中的远程伤害单项倍率（rangedDamage），优先于「输出伤害倍率」。"
                        : "当前远程弹道伤害使用「选项 → Mod 设置 → RimAgent → 小人数值倍率」中的「输出伤害倍率」。",
                    4049);
            }
        }
    }
}
