using System;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json;
using HarmonyLib;
using RimAgent.Core;
using RimWorld;
using Verse;

namespace RimAgent.Actions
{
    internal static class DebugActions
    {
        private static Building_CommsConsole lastConsole;
        private static ModeSnapshot original;
        private static bool settingMode;

        private static void ApplyMode(bool value)
        {
            bool previous = settingMode;
            settingMode = true;
            try { Prefs.DevMode = value; }
            finally { settingMode = previous; }
        }

        internal static void OnUnload()
        {
            lastConsole = null;
            if (original != null) RestoreMode();
        }

        public static object SetMode(Map map, JsonElement body)
        {
            if (DevModePermanentlyDisabledUtility.Disabled)
                return ActionResult.Fail("developer mode permanently disabled in RimWorld");
            bool? enabled = JsonCodec.GetNullableBool(body, "enabled");
            if (!enabled.HasValue) return ActionResult.Fail("enabled must be a boolean");
            if (JsonCodec.GetBool(body, "preview"))
                return ActionResult.Ok("developer mode preview", new { preview = true, devMode = Prefs.DevMode, requested = enabled.Value });
            if (enabled.Value != Prefs.DevMode)
            {
                if (!enabled.Value && (DebugSettings.godMode || Find.WindowStack.IsOpen(typeof(LudeonTK.Dialog_DevPalette))))
                    return ActionResult.Fail("close the developer palette and turn off God mode first");
                if (original != null && original.DevMode == Prefs.DevMode) original = null;
                if (original != null) RestoreMode();
                else
                {
                    original = new ModeSnapshot(Prefs.DevMode, Prefs.LogVerbose, Prefs.ResetModsConfigOnCrash);
                    ApplyMode(enabled.Value);
                    original.TrackAppliedValues();
                }
            }
            if (enabled.Value != Prefs.DevMode) return ActionResult.Fail("game rejected developer mode change");
            return Status(map);
        }

        private static void RestoreMode()
        {
            var snapshot = original;
            original = null;
            snapshot.Restore();
        }

        // Prefs.DevMode also changes two other preferences when switched off. If
        // the player saves unrelated settings, never serialize our temporary values.
        private sealed class ModeSnapshot
        {
            internal readonly bool DevMode;
            private bool Verbose, ResetMods, appliedVerbose, appliedReset, tracking;
            internal void TrackAppliedValues()
            {
                appliedVerbose = Prefs.LogVerbose;
                appliedReset = Prefs.ResetModsConfigOnCrash;
                tracking = true;
            }
            internal void RespectPlayerChanges()
            {
                if (!tracking) return;
                if (Prefs.LogVerbose != appliedVerbose) Verbose = appliedVerbose = Prefs.LogVerbose;
                if (Prefs.ResetModsConfigOnCrash != appliedReset) ResetMods = appliedReset = Prefs.ResetModsConfigOnCrash;
            }
            internal ModeSnapshot(bool mode, bool verbose, bool reset)
            {
                DevMode = mode;
                Verbose = verbose;
                ResetMods = reset;
            }
            internal void CopyTo(PrefsData prefs)
            {
                prefs.devMode = DevMode;
                prefs.logVerbose = Verbose;
                prefs.resetModsConfigOnCrash = ResetMods;
            }
            internal void Restore()
            {
                if (DevMode == Prefs.DevMode || DevModePermanentlyDisabledUtility.Disabled) return;
                RespectPlayerChanges();
                ApplyMode(DevMode);
                Prefs.LogVerbose = Verbose;
                Prefs.ResetModsConfigOnCrash = ResetMods;
            }
        }

        [HarmonyPatch(typeof(Prefs), nameof(Prefs.Save))]
        private static class SavePlayerPreferences
        {
            private static void Prefix(PrefsData ___data, out ModeSnapshot __state)
            {
                __state = null;
                if (original == null || ___data == null || ___data.devMode == original.DevMode ||
                    DevModePermanentlyDisabledUtility.Disabled) return;
                __state = new ModeSnapshot(___data.devMode, ___data.logVerbose, ___data.resetModsConfigOnCrash);
                original.RespectPlayerChanges();
                original.CopyTo(___data);
            }
            private static void Finalizer(PrefsData ___data, ModeSnapshot __state) => __state?.CopyTo(___data);
        }

        public static object BuildComms(Map map, JsonElement body)
        {
            if (ColonyInputs.Has(body, "def") || ColonyInputs.Has(body, "stuff"))
                return ActionResult.Fail("use debug_build for an explicit def or stuff");
            var def = ThingDefOf.CommsConsole;
            if (def?.thingClass == null || !typeof(Building_CommsConsole).IsAssignableFrom(def.thingClass))
                return ActionResult.Fail("compatible CommsConsole unavailable");
            return BuildAt(map, body, def);
        }

        [HarmonyPatch(typeof(Prefs), nameof(Prefs.DevMode), MethodType.Setter)]
        private static class PlayerModeChange
        {
            // A later explicit change in the game's settings takes ownership.
            private static void Prefix(bool __0)
            {
                if (!settingMode && __0 != Prefs.DevMode) original = null;
            }
        }

        public static object Status(Map map, string id = "")
        {
            var consoles = map?.listerThings.AllThings.OfType<Building_CommsConsole>()
                .Where(c => c.Spawned && c.Faction == Faction.OfPlayer && (id.Length == 0 || c.ThingID == id)).ToList()
                ?? new List<Building_CommsConsole>();
            var selected = id.Length > 0 ? consoles.FirstOrDefault() :
                lastConsole?.Spawned == true && lastConsole.Map == map && lastConsole.Faction == Faction.OfPlayer ? lastConsole : null;
            bool paletteOpen = Find.WindowStack.IsOpen(typeof(LudeonTK.Dialog_DevPalette));
            var data = new
            {
                mapId = map?.uniqueID, devMode = Prefs.DevMode, permanentlyDisabled = DevModePermanentlyDisabledUtility.Disabled,
                godMode = DebugSettings.godMode, paletteOpen, canDisable = !DebugSettings.godMode && !paletteOpen,
                restoreOnUnload = original != null && original.DevMode != Prefs.DevMode,
                console = selected == null ? null : ConsoleInfo(selected),
                consoles = consoles.Select(ConsoleInfo).ToArray()
            };
            return id.Length > 0 && selected == null ? ActionResult.Fail("player console not found on map", data) :
                ActionResult.Ok("debug status", data);
        }

        public static object Build(Map map, JsonElement body)
        {
            if (BuildActions.Buildable(ColonyInputs.Text(body, "def"), debug: true) is not ThingDef def)
                return ActionResult.Fail("debug_build needs a player-buildable building def");
            return BuildAt(map, body, def);
        }

        private static object BuildAt(Map map, JsonElement body, ThingDef def)
        {
            bool preview = ColonyInputs.Flag(body, "preview");
            if (!preview && DevModePermanentlyDisabledUtility.Disabled)
                return ActionResult.Fail("developer mode permanently disabled in RimWorld");
            if (map == null) return ActionResult.Fail("no target map");
            if (def.category != ThingCategory.Building || !def.BuildableByPlayer || def.blueprintDef == null ||
                def.thingClass == null || def.thingClass.IsAbstract || !typeof(Building).IsAssignableFrom(def.thingClass))
                return ActionResult.Fail("requires a concrete player-buildable building class");
            if (def.randomizeRotationOnSpawn && (def.Size.x != def.Size.z || def.HasSingleOrMultipleInteractionCells))
                return ActionResult.Fail("randomized rotation prevents validating the final footprint or interaction cell");
            var stuff = BuildActions.Material(map, def, ColonyInputs.Text(body, "stuff"),
                ColonyInputs.Text(body, "stuffPolicy", "default"), out var materials);
            var rot = BuildActions.Rotation(ColonyInputs.Text(body, "rot", "South"));
            var center = ColonyInputs.Point(body);
            if (!center.InBounds(map)) return ActionResult.Fail("center out of bounds");
            var footprint = GenAdj.OccupiedRect(center, rot, def.Size);
            var present = new HashSet<Thing>();
            foreach (IntVec3 cell in footprint)
            {
                if (!cell.InBounds(map) || cell.Fogged(map)) return ActionResult.Fail("footprint must be visible and in bounds");
                foreach (var t in map.thingGrid.ThingsListAtFast(cell))
                {
                    if (t is Pawn && def.passability == Traversability.Impassable)
                        return ActionResult.Fail("occupied cell in footprint would trap a pawn");
                    if (t.def.category != ThingCategory.Mote && t.def.category != ThingCategory.Filth) present.Add(t);
                }
            }
            // A native placement report alone can permit replacement. Never wipe
            // an existing thing, even when a dev-mode mod makes replacement legal.
            if (GenSpawn.WouldWipeAnythingWith(footprint, def, map, _ => true))
                return ActionResult.Fail("occupied cell in footprint would remove another object",
                    new { occupants = present.Select(t => t.ThingID).ToArray() });
            bool hasInteraction = def.HasSingleOrMultipleInteractionCells;
            var interaction = hasInteraction ? ThingUtility.InteractionCellWhenAt(def, center, rot, map) : IntVec3.Invalid;
            bool? standable = hasInteraction ? interaction.InBounds(map) && !interaction.Fogged(map) && interaction.Standable(map) : null;
            AcceptanceReport report = GenConstruct.CanPlaceBlueprintAt(def, center, rot, map, false, null, null, stuff);
            if (!report.Accepted) return ActionResult.Fail("footprint rejected: " + (report.Reason ?? "cannot build here"),
                new { interactionStandable = standable });

            if (preview)
            {
                var blocked = new List<string>();
                if (def.blockWind)
                    foreach (var turbine in map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingArtificial))
                        if (turbine.TryGetComp<CompPowerPlantWind>() != null)
                            foreach (var tile in WindTurbineUtility.CalculateWindCells(turbine.Position, turbine.Rotation, turbine.def.Size))
                                if (footprint.Contains(tile)) { blocked.Add(turbine.ThingID); break; }

                // Ask the game for one transmitter per eligible network. A custom
                // connection radius or modded transmitter then works without a copied radius.
                var nets = new List<PowerNet>();
                var candidates = new List<object>();
                CompPower transmitter = null;
                while (PowerConnectionMaker.BestTransmitterForConnector(center, map, nets) is CompPower candidate)
                {
                    var connected = candidate.PowerNet;
                    if (connected == null || nets.Contains(connected)) break;
                    nets.Add(connected);
                    bool playerOwned = candidate.parent.Faction == Faction.OfPlayer;
                    if (nets.Count == 1 && playerOwned) transmitter = candidate;
                    candidates.Add(new { thingId = candidate.parent.ThingID, playerOwned,
                        netWatts = Math.Round(connected.CurrentEnergyGainRate() / CompPower.WattsToWattDaysPerTick, 1),
                        storedWd = Math.Round(connected.CurrentStoredEnergy(), 1) });
                }
                var net = transmitter?.PowerNet;
                return ActionResult.Ok("placement preview", new
                {
                    preview, mapId = map.uniqueID, x = center.x, z = center.z, rot = rot.AsInt, def = def.defName,
                    stuff = stuff?.defName, materials, permanentlyDisabled = DevModePermanentlyDisabledUtility.Disabled,
                    interactionX = hasInteraction ? (int?)interaction.x : null, interactionZ = hasInteraction ? (int?)interaction.z : null,
                    interactionStandable = standable, powerCandidates = candidates, hasPowerConnection = net != null,
                    blocksWindTurbine = blocked.Count > 0, blockedTurbines = blocked,
                    coexistsWith = present.Select(t => new { thingId = t.ThingID, def = t.def.defName }).ToArray(),
                    transmitterId = transmitter?.parent.ThingID,
                    netWatts = net == null ? (double?)null : Math.Round(net.CurrentEnergyGainRate() / CompPower.WattsToWattDaysPerTick, 1),
                    storedWd = net == null ? (double?)null : Math.Round(net.CurrentStoredEnergy(), 1)
                });
            }

            var baseline = !Prefs.DevMode ? new ModeSnapshot(false, Prefs.LogVerbose, Prefs.ResetModsConfigOnCrash) : null;
            try
            {
                if (baseline != null) ApplyMode(true);
                if (!Prefs.DevMode) return ActionResult.Fail("game rejected developer mode change");
                var building = (Building)ThingMaker.MakeThing(def, stuff);
                building.SetFactionDirect(Faction.OfPlayer);
                GenSpawn.Spawn(building, center, map, rot);
                if (!building.Spawned) return ActionResult.Fail("game did not place " + def.defName);
                AgentLog.Info("Debug building " + def.defName + " placed at " + center);
                if (building is Building_CommsConsole console)
                {
                    lastConsole = console;
                    return ActionResult.Ok("built comms console, check power after grid update", ConsoleInfo(console));
                }
                return ActionResult.Ok("built " + def.defName, new { thingId = building.ThingID, mapId = map.uniqueID,
                    def = def.defName, stuff = stuff?.defName, x = center.x, z = center.z, rot = building.Rotation.AsInt });
            }
            finally { baseline?.Restore(); }
        }

        private static object ConsoleInfo(Building_CommsConsole console) => new
        {
            thingId = console.ThingID, mapId = console.Map.uniqueID,
            x = console.Position.x, z = console.Position.z,
            interactionX = console.InteractionCell.x, interactionZ = console.InteractionCell.z,
            powered = console.TryGetComp<CompPowerTrader>()?.PowerOn == true,
            usable = console.CanUseCommsNow
        };
    }
}
