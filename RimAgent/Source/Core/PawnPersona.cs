using System;
using HarmonyLib;
using RimAgent.Core;
using RimTalk.Data;
using Verse;

namespace RimAgent
{
    // RimTalk owns the pawn's personality. Both dialogue paths use the same value.
    internal static class PawnPersona
    {
        internal static bool HasPrompt(Pawn pawn, AgentCharacterDef character)
        {
            // The native getter can create a hediff. Don't roll a new personality
            // on every unrelated pawn simply to list the agents in the overview.
            return !string.IsNullOrWhiteSpace(character?.systemPrompt) ||
                !string.IsNullOrWhiteSpace(pawn?.health?.hediffSet?.GetFirstHediff<Hediff_Persona>()?.Personality);
        }

        internal static string Read(Pawn pawn)
        {
            if (pawn == null) return "";
            if (!pawn.Dead && pawn.health?.hediffSet != null)
                return (PersonaService.GetPersonality(pawn) ?? "").Trim().ReplaceLineEndings("\n");

            // Reading a corpse's profile must not create a new hediff on it.
            var data = pawn.health?.hediffSet?.GetFirstHediff<Hediff_Persona>();
            return (Effective(pawn, data?.Personality) ?? "").Trim().ReplaceLineEndings("\n");
        }

        private static bool IsRoll(string value)
        {
            foreach (var preset in Constant.Personalities)
                if (preset.Persona == value) return true;
            return false;
        }

        // A recreated RimTalk hediff can roll the same text again on the same pawn.
        private static string RollKey(Pawn pawn, string value) =>
            pawn.ThingID + "/" + pawn.health?.hediffSet?.GetFirstHediff<Hediff_Persona>()?.loadID +
            "/" + GenText.StableStringHash(value);

        internal static string Effective(Pawn pawn, string raw)
        {
            string fallback = CharacterModRegistry.FindByPawn(pawn)?.systemPrompt;
            if (string.IsNullOrWhiteSpace(fallback)) return raw;
            if (string.IsNullOrWhiteSpace(raw)) return fallback.Trim();
            // GetOrAddNew rolls directly into Personality. A non-stock string in an
            // older save may be a hand-written persona. Preserve it without migration.
            // Scribe writes CRLF on Windows while the native editor enters LF.
            raw = raw.ReplaceLineEndings("\n");
            return AgentConfig.UseCharacterDefault(RollKey(pawn, raw), IsRoll(raw), savedByPlayer: false)
                ? fallback.Trim() : raw;
        }

        internal static void Saved(Pawn pawn, string text)
        {
            var session = RuntimeHost.ActiveColony;
            if (session == null || pawn == null || !MainThreadDispatcher.IsMainThread) return;
            if (CharacterModRegistry.FindByPawn(pawn) != null && !string.IsNullOrWhiteSpace(text))
            {
                text = text.ReplaceLineEndings("\n");
                AgentConfig.UseCharacterDefault(RollKey(pawn, text), IsRoll(text), savedByPlayer: true);
            }

            // More than one desktop slot can be bound to the same pawn.
            foreach (var client in session.Agents.ListAll())
                if (client.Profile.PawnThingId == pawn.ThingID)
                    Notify(client.AgentId);
        }

        internal static void Notify(string agentId)
        {
            RuntimeHost.ActiveColony?.EmitEvent("persona_changed", "normal",
                "绑定或人格已更新。当前角色信息可通过 rimagent_get_colony 查询。",
                agentId);
        }
    }

    [HarmonyPatch(typeof(PersonaService), nameof(PersonaService.GetPersonality))]
    internal static class RimTalkPersonaRead
    {
        static void Postfix(Pawn __0, ref string __result)
        {
            if (CharacterModRegistry.HasAny) __result = PawnPersona.Effective(__0, __result);
        }
    }

    [HarmonyPatch(typeof(PersonaService), nameof(PersonaService.SetPersonality))]
    internal static class RimTalkPersonaSaved
    {
        static void Postfix(Pawn __0, string __1)
        {
            try { PawnPersona.Saved(__0, __1); }
            catch (Exception e) { AgentLog.Warn("Could not notify persona change: " + e.Message); }
        }
    }
}
