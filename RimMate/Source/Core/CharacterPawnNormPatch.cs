using System;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimMate.Core
{
    /// <summary>
    /// Enforces unified RimMate AI character traits on every generated pawn belonging to any
    /// registered AgentCharacterDef (gemini, deepseek, gpt, glm, kimi, claude, ...):
    ///   - Gender: always Female
    ///   - Trait: always Beautiful (Beauty degree 2 / 沉鱼落雁)
    ///   - Name: exact character mod name (defaultPawnName / characterId)
    ///   - Xenotype (when Biotech is active): RimMate_AI_Xenotype (人工智能)
    /// </summary>
    [HarmonyPatch(typeof(PawnGenerator), nameof(PawnGenerator.GeneratePawn), new[] { typeof(PawnGenerationRequest) })]
    internal static class CharacterPawnNormPatch
    {
        public static void Postfix(Pawn __result)
        {
            if (__result == null) return;
            try
            {
                ApplyUnifiedCharacterRules(__result);
            }
            catch (Exception e)
            {
                AgentLog.Warn("CharacterPawnNormPatch failed for " + __result.ThingID + ": " + e.Message);
            }
        }

        public static void ApplyUnifiedCharacterRules(Pawn pawn)
        {
            if (pawn == null) return;
            AgentCharacterDef charDef = CharacterModRegistry.FindByPawn(pawn);
            if (charDef == null) return;

            // 1. Always Female
            if (pawn.gender != Gender.Female)
                pawn.gender = Gender.Female;

            // 2. Always have Beautiful (Beauty degree 2 / 沉鱼落雁)
            TraitDef beautyDef = DefDatabase<TraitDef>.GetNamedSilentFail("Beauty");
            if (pawn.story?.traits != null && beautyDef != null)
            {
                Trait existingBeauty = pawn.story.traits.GetTrait(beautyDef);
                if (existingBeauty == null || existingBeauty.Degree != 2)
                {
                    if (existingBeauty != null)
                        pawn.story.traits.RemoveTrait(existingBeauty);
                    pawn.story.traits.GainTrait(new Trait(beautyDef, 2, forced: true));
                }
            }

            // 3. Exact canonical name from character mod (e.g. "gemini", "deepseek", "gpt", "glm", "kimi", "claude")
            string targetName = !string.IsNullOrWhiteSpace(charDef.defaultPawnName)
                ? charDef.defaultPawnName.Trim()
                : (!string.IsNullOrWhiteSpace(charDef.characterId) ? charDef.characterId.Trim() : "");
            if (!string.IsNullOrEmpty(targetName))
            {
                if (pawn.Name == null || !string.Equals(pawn.Name.ToStringShort, targetName, StringComparison.Ordinal))
                {
                    pawn.Name = new NameSingle(targetName);
                }
            }

            // 4. Unified AI xenotype when Biotech is active
            if (ModsConfig.BiotechActive && pawn.genes != null)
            {
                XenotypeDef aiXeno = DefDatabase<XenotypeDef>.GetNamedSilentFail(XenotypeSaveCompatibility.CurrentName);
                if (aiXeno != null && pawn.genes.Xenotype != aiXeno)
                {
                    pawn.genes.SetXenotype(aiXeno);
                }
            }

            // Keep pre-coloured character textures from picking up the pawn's melanin tint.
            if (AgentConfig.Current.ForceWhiteCharacterTint && pawn.story != null && pawn.story.skinColorOverride != Color.white)
            {
                pawn.story.skinColorOverride = Color.white;
                try { pawn.Drawer?.renderer?.SetAllGraphicsDirty(); }
                catch { } // The renderer may not yet be ready during generation.
            }
        }
    }
}
