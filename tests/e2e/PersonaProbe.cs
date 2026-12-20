// Compile as a separate DLL in the disposable quicktest installation only.
// The runner owns save/reload, MCP calls and the start/clear signals.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using HarmonyLib;
using RimAgent.Core;
using RimTalk.Data;
using RimTalk.UI;
using UnityEngine;
using Verse;

namespace RimAgent.Tests
{
    [StaticConstructorOnStartup]
    internal static class PersonaProbe
    {
        private const string CharacterText = "白龙娘改为寡言的军医。\n问诊时先询问伤处。";
        private const string OrdinaryText = "热心的园丁，喜欢谈论棉花。";
        private static readonly FieldInfo Target = AccessTools.Field(typeof(PersonaEditorWindow), "_pawn");
        private static readonly FieldInfo Draft = AccessTools.Field(typeof(PersonaEditorWindow), "_editingPersonality");
        private static IEnumerator<int> steps;
        private static int nextFrame;
        private static PersonaEditorWindow editor;
        private static string button, replacement;

        static PersonaProbe()
        {
            if (!GenCommandLine.CommandLineArgPassed("rimagent-test") ||
                !GenCommandLine.CommandLineArgPassed("rimagent-persona-probe")) return;
            var harmony = new Harmony("rimagent.test.persona");
            harmony.Patch(AccessTools.Method(typeof(Root), "Update"),
                postfix: new HarmonyMethod(typeof(PersonaProbe), nameof(Tick)));
            harmony.Patch(AccessTools.Method(typeof(UIUtil), "ButtonText"),
                postfix: new HarmonyMethod(typeof(PersonaProbe), nameof(Click)));
        }

        private static string FileName(string signal) =>
            Path.Combine(GenFilePaths.SaveDataFolderPath, "RimAgent", "persona-" + signal + ".txt");

        private static void Report(string signal, string result)
        {
            string file = FileName(signal);
            File.WriteAllText(file + ".tmp", result);
            File.Move(file + ".tmp", file);
        }

        private static void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
        }

        // Simulate the input only. RimTalk's actual DrawPersonalityTab executes
        // its randomize, clear and save branches on the real GUI thread.
        private static void Click(string __1, ref bool __result)
        {
            if (button == null || __1 != button || Event.current.type != EventType.Repaint ||
                editor == null || !editor.IsOpen) return;
            if (replacement != null) Draft.SetValue(editor, replacement);
            button = replacement = null;
            __result = true;
        }

        private static void Press(string key, string text = null)
        {
            button = ("RimTalk.PersonaEditor." + key).Translate().ToString();
            replacement = text;
        }

        private static void OpenNative(Pawn pawn)
        {
            Find.Selector.ClearSelection();
            editor = new PersonaEditorWindow(pawn);
            Find.WindowStack.Add(editor);
        }

        private static void AssertEditor(Pawn pawn, string text)
        {
            Check(editor != null && editor.IsOpen && Target.GetValue(editor) == pawn, "Wrong editor target");
            var draft = (string)Draft.GetValue(editor);
            Check(draft == text, "Unexpected draft on " + pawn.ThingID + " " +
                JsonSerializer.Serialize(new { actual = draft, expected = text }));
        }

        private static void AssertSaved(Pawn pawn, string text)
        {
            Check(!editor.IsOpen, "Native Save did not close");
            Check(PersonaService.GetPersonality(pawn) == text, "Wrong saved persona for " + pawn.ThingID);
        }

        private static Pawn OtherCharacter(Pawn character)
        {
            var other = CharacterModRegistry.All.FirstOrDefault(c => c != CharacterModRegistry.FindByPawn(character));
            if (other == null) return null;
            // A character may be bound before her drop pod opens. Use the same resolver
            // as the registry so this assertion cannot pass by silently skipping her.
            var resolver = AccessTools.TypeByName("RimAgent.Domain.PawnResolver");
            var pawn = (Pawn)AccessTools.Method(resolver, "FindPlayerColonistByRace")
                .Invoke(null, new object[] { other.raceDefName });
            Check(pawn != null && pawn != character, "Missing second character");
            return pawn;
        }

        // Use the disposable colony's actual outfits and the normal save/load path.
        private static void CheckAppearance(Pawn ordinary, bool reloaded)
        {
            var config = (RimAgentConfigData)AccessTools.Property(AccessTools.TypeByName("RimAgent.Core.AgentConfig"), "Current")
                .GetValue(null);
            var resolver = AccessTools.Method(AccessTools.TypeByName("RimAgent.Domain.PawnResolver"), "FindPlayerColonistByRace");
            var cloth = RimWorld.ThingDefOf.Cloth.graphicData.color;
            if (!reloaded) ordinary.story.skinColorOverride = Color.cyan;
            else Check(ordinary.story.skinColorOverride == Color.cyan, "Ordinary pawn was recoloured");

            foreach (var def in CharacterModRegistry.All)
            {
                var pawn = (Pawn)resolver.Invoke(null, new object[] { def.raceDefName });
                Check(pawn != null, "Missing appearance fixture " + def.characterId);
                var outfit = pawn.apparel.WornApparel.Single(a => a.GetComp<CompLegacyClothTint>() != null);
                var tint = outfit.GetComp<CompColorable>();
                bool custom = def.characterId == "deepseek";
                var dye = custom ? Color.magenta : cloth;
                if (!reloaded)
                {
                    if (config.ForceWhiteCharacterTint)
                        Check(pawn.story.skinColorOverride == Color.white, "Missing original white tint " + def.characterId);
                    pawn.story.skinColorOverride = Color.cyan;
                    tint.SetColor(dye);
                    tint.DesiredColor = Color.green;
                    Check(tint.Active, "Failed to prepare " + outfit.def.defName);
                    continue;
                }
                Check(pawn.story.skinColorOverride == (config.ForceWhiteCharacterTint ? Color.white : Color.cyan),
                    "Wrong skin override " + def.characterId);
                bool keep = custom || !config.RestoreLegacyClothTint;
                Check(tint.Active == keep && (!keep || GenColor.IndistinguishableFrom(tint.Color, dye)),
                    "Wrong saved tint " + outfit.def.defName);
                Check(tint.DesiredColor == Color.green, "Pending dye lost on " + outfit.def.defName);
            }
        }

        // Exercise the actual stat card and Frame type in the disposable game only.
        // Restore both fixtures in this frame, before the next GUI update or save.
        private static void CheckCore(Pawn character, object colony)
        {
            var config = (RimAgentConfigData)AccessTools.Property(
                AccessTools.TypeByName("RimAgent.Core.AgentConfig"), "Current").GetValue(null);
            var stats = config.PawnMultipliers;
            var original = (stats.OutgoingDamage, stats.RangedDamage);
            try
            {
                stats.RangedDamage = 2f;
                foreach (float general in new[] { 3f, 1f })
                {
                    stats.OutgoingDamage = general;
                    var entry = character.SpecialDisplayStats().Single(e =>
                        e.LabelCap.ToString() == "远程输出伤害倍率 (RimAgent)");
                    Check(entry.ValueString.ToString().StartsWith("2x"), "Unexpected ranged damage " + entry.ValueString);
                }
            }
            finally { (stats.OutgoingDamage, stats.RangedDamage) = original; }

            var map = character.Map;
            var cell = GenRadial.RadialCellsAround(character.Position, 20f, true)
                .First(c => c.InBounds(map) && c.Standable(map) && map.thingGrid.ThingsListAtFast(c).Count == 0);
            var things = map.thingGrid.ThingsListAtFast(cell);
            var frame = new RimWorld.Frame { def = RimWorld.ThingDefOf.Wall.frameDef };
            var classify = AccessTools.Method(AccessTools.TypeByName("RimAgent.Perception.MapScanner"), "ClassifyCell");
            things.Add(frame);
            try
            {
                Check((char)classify.Invoke(null, new object[] { map, cell, IntVec3.Invalid }) == 'P', "Incorrect Frame marker");
            }
            finally { things.Remove(frame); }

            AccessTools.Method(colony.GetType(), "EmitEvent").Invoke(colony,
                new object[] { "heartbeat", "low", "ci-live-heartbeat", "persona-other", null, null, null });
        }

        private static IEnumerator<int> Edit(Pawn character, Pawn ordinary, string preset)
        {
            // Simulate a hand-edited pre-upgrade save, without a RimAgent save callback.
            var native = Hediff_Persona.GetOrAddNew(character);
            var original = native.Personality;
            try
            {
                native.Personality = "来自旧档的安静医生";
                Check(PersonaService.GetPersonality(character) == native.Personality, "Legacy edit lost");
            }
            finally { native.Personality = original; }

            // Simulate an old roll whose translated text no longer occurs in RimTalk.
            // Explicitly saving that identical text must promote it to a player choice.
            const string legacyRoll = "旧版本的随机人格模板";
            var config = (RimAgentConfigData)AccessTools.Property(
                AccessTools.TypeByName("RimAgent.Core.AgentConfig"), "Current").GetValue(null);
            var sources = config.Colonies.Values.Single().PersonaRollOverrides;
            string key = character.ThingID + "/" + native.loadID + "/" + GenText.StableStringHash(legacyRoll);
            sources[key] = false;
            native.Personality = legacyRoll;
            Check(PersonaService.GetPersonality(character) == preset, "Old automatic roll displaced character preset");
            Check(native.Personality == legacyRoll, "Reading preset overwrote the saved personality");
            OpenNative(character);
            AssertEditor(character, preset);
            Press("Save", legacyRoll);
            yield return 3;
            AssertSaved(character, legacyRoll);
            Check(sources[key], "Saving the same text did not promote the automatic roll");
            native.Personality = original;

            OpenNative(character);
            yield return 4;
            AssertEditor(character, preset);
            Draft.SetValue(editor, "discard this draft");
            editor.Close(false);
            AssertSaved(character, preset);

            OpenNative(character);
            AssertEditor(character, preset);
            Press("RollGen");
            yield return 3;
            var randomText = (string)Draft.GetValue(editor);
            Check(!string.IsNullOrWhiteSpace(randomText) && randomText != preset, "Randomize failed");
            Check(PersonaService.GetPersonality(character) == preset, "Unsaved random text persisted");
            Press("Save");
            yield return 3;
            AssertSaved(character, randomText);

            // In a multi-character run leave a manually accepted stock roll on
            // another character through both reloads, independently of the GPT edit.
            var second = OtherCharacter(character);
            if (second != null) PersonaService.SetPersonality(second, randomText);

            OpenNative(character);
            AssertEditor(character, randomText);
            Press("Save", "  " + CharacterText + "  ");
            yield return 3;
            AssertSaved(character, CharacterText);
            OpenNative(character);
            AssertEditor(character, CharacterText);
            editor.Close(false);

            OpenNative(ordinary);
            Press("Save", OrdinaryText);
            yield return 3;
            AssertSaved(ordinary, OrdinaryText);
            OpenNative(ordinary);
            yield return 3;
            AssertEditor(ordinary, OrdinaryText);
            editor.Close(false);
            CheckAppearance(ordinary, reloaded: false);
            Report("ready", JsonSerializer.Serialize(new {
                characterId = character.ThingID, ordinaryId = ordinary.ThingID,
                characterText = CharacterText, ordinaryText = OrdinaryText, randomText, secondId = second?.ThingID
            }));
        }

        private static IEnumerator<int> Clear(Pawn character, Pawn ordinary, string preset)
        {
            CheckAppearance(ordinary, reloaded: true);
            Check(PersonaService.GetPersonality(ordinary) == OrdinaryText, "Ordinary persona lost on reload");
            using var ready = JsonDocument.Parse(File.ReadAllText(FileName("ready")));
            string secondId = ready.RootElement.GetProperty("secondId").GetString();
            if (secondId != null)
            {
                var second = OtherCharacter(character);
                Check(second.ThingID == secondId &&
                    PersonaService.GetPersonality(second) == ready.RootElement.GetProperty("randomText").GetString(),
                    "Explicit roll lost on reload");
            }
            OpenNative(character);
            AssertEditor(character, CharacterText);
            Press("Clear");
            yield return 3;
            AssertEditor(character, "");
            Check(PersonaService.GetPersonality(character) == CharacterText, "Unsaved clear persisted");
            Press("Save");
            yield return 3;
            AssertSaved(character, preset);
            OpenNative(character);
            yield return 3;
            AssertEditor(character, preset);
            editor.Close(false);
            Check(PersonaService.GetPersonality(ordinary) == OrdinaryText, "Clear affected another pawn");
            Report("done", "PASS");
        }

        private static void Tick()
        {
            if (Time.frameCount < nextFrame || Current.ProgramState != ProgramState.Playing ||
                LongEventHandler.AnyEventNowOrWaiting || Find.CurrentMap == null) return;
            nextFrame = Time.frameCount + 10;
            try
            {
                if (steps == null)
                {
                    bool clear = File.Exists(FileName("ready"));
                    if (!File.Exists(FileName(clear ? "clear" : "start")) ||
                        File.Exists(FileName("error")) || File.Exists(FileName("done"))) return;
                    object colony = AccessTools.Property(AccessTools.TypeByName("RimAgent.Core.RuntimeHost"), "ActiveColony")
                        .GetValue(null);
                    if (colony == null) return;
                    var pawns = Find.CurrentMap.mapPawns.FreeColonistsSpawned;
                    var character = pawns.FirstOrDefault(p => p.def.defName == "GPT_DragonGirl");
                    var ordinary = pawns.FirstOrDefault(p => p.def.defName == "Human");
                    if (clear)
                    {
                        using var ready = JsonDocument.Parse(File.ReadAllText(FileName("ready")));
                        ordinary = pawns.Single(p => p.ThingID == ready.RootElement.GetProperty("ordinaryId").GetString());
                        character = pawns.Single(p => p.ThingID == ready.RootElement.GetProperty("characterId").GetString());
                    }
                    if (character == null || ordinary == null) return;
                    string preset = CharacterModRegistry.FindByPawn(character).systemPrompt.Trim();
                    Check(preset.Length > 0, "Missing GPT preset");
                    if (!clear) CheckCore(character, colony);
                    steps = clear ? Clear(character, ordinary, preset) : Edit(character, ordinary, preset);
                }
                Check(button == null, "Did not render native button: " + button);
                if (steps.MoveNext()) nextFrame = Time.frameCount + steps.Current;
                else { steps = null; editor = null; }
            }
            catch (Exception e)
            {
                button = null;
                nextFrame = int.MaxValue;
                Report("error", e.ToString());
            }
        }
    }
}
