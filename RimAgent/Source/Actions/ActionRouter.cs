using System.Text.Json;
using RimAgent.Core;
using RimAgent.Domain;
using Verse;

namespace RimAgent.Actions
{
    internal static class ActionResult
    {
        public static object Ok(string message, object data = null) => new { ok = true, message, data };
        public static object Fail(string error, object data = null) => new { ok = false, error, data };
    }

    internal static class ActionRouter
    {
        public static object Execute(ColonySession session, JsonElement body)
        {
            string action = JsonCodec.GetStr(body, "action", "").Trim().ToLowerInvariant();
            string agentId = JsonCodec.GetStr(body, "agentId", "default").Trim();
            if (agentId.Length == 0) agentId = "default";

            string invalid = JsonCodec.ValidateFields(body,
                "mapId x z x1 z1 x2 z2 destX destZ radius distance count index width height startHour endHour offset limit maxAttacks expiryTicks doorOffset searchRadius priority zoneId",
                "preview enabled roof queue unforbid wholeStack forbid desperate canRefillDispenser checkSocialProperness allowManualCastWeapons endIfCantShootTargetFromCurPos allowNeutral keepMenuOpen closeMenu allowPartial autoSite zFirst includeFrames cancelPending autoSelect initialize includeOff restorePrevious restrictToSelf startNow parseMentions showBubble requestReply");
            if (invalid != null) return ActionResult.Fail(invalid);
            AgentClient client = session.Agents.Get(agentId) ?? new AgentClient(new AgentProfile { AgentId = agentId, DisplayName = agentId });
            client.Touch();
            PawnHandle handle = client.ResolvePawn();
            int? requested = JsonCodec.GetNullableInt(body, "mapId");
            Map map = Perception.ColonyQuery.ResolveMap(requested, handle?.MapHeld);
            if (requested.HasValue && map == null) return ActionResult.Fail("mapId not loaded");
            if (map != null && handle?.MapHeld != null && handle.MapHeld != map &&
                action is not ("debug_status" or "debug_set_mode" or "debug_build" or "debug_build_comms" or "place_blueprint" or "build_room"
                    or "connect_hidden_power" or "connect_power" or "create_growing_zone" or "create_stockpile_zone" or "stockpile_settings"
                    or "cancel_blueprint" or "designate" or "flick" or "claim_building" or "uninstall_building" or "remove_bill"
                    or "tame_animal" or "slaughter_animal" or "set_research" or "say"))
                return ActionResult.Fail("pawn is on a different map", new { pawnMapId = handle.MapHeld.uniqueID });
            object result;
            try { result = Dispatch(session, action, client, handle, map, body); }
            catch (System.ArgumentException e) { return ActionResult.Fail(e.Message); }
            if (map == null) return result;
            var fields = JsonSerializer.SerializeToElement(result, JsonCodec.Options);
            var response = new System.Collections.Generic.Dictionary<string, object>();
            foreach (var field in fields.EnumerateObject()) response[field.Name] = field.Value;
            response["mapId"] = map.uniqueID;
            return response;
        }

        private static object Dispatch(ColonySession session, string action, AgentClient client, PawnHandle handle, Map map, JsonElement body)
        {
            if (action == "say")
                return SocialActions.Say(session, client, handle, body);
            if (action == "set_research")
                return ColonyActions.SetResearch(body);
            if (action == "set_schedule")
                return ColonyActions.SetSchedule(handle, body);

            if (action == "debug_status") return DebugActions.Status(map, ColonyInputs.Text(body, "thingId"));
            if (action == "debug_set_mode") return DebugActions.SetMode(map, body);

            if (map == null)
                return ActionResult.Fail("no active map available");

            switch (action)
            {
                // Everyday colonist actions (no drafting required)
                case "move_to": return PawnActions.MoveTo(handle, body);
                case "haul_to": return PawnActions.HaulTo(handle, body);
                case "wear_apparel": return PawnActions.WearApparel(handle, body);
                case "drop_apparel": return PawnActions.DropApparel(handle, body);
                case "take_inventory": return PawnActions.TakeToInventory(handle, body);
                case "drop_inventory": return PawnActions.DropFromInventory(handle, body);
                case "eat_food": return PawnActions.EatFood(handle, body);
                case "sleep_in_bed": return PawnActions.SleepInBed(handle, body);
                case "rescue_colonist": return PawnActions.RescueColonist(handle, body);
                case "tend_colonist": return PawnActions.TendColonist(handle, body);
                case "inspect_menu": return PawnActions.InspectCellMenu(handle, body);
                case "exec_menu": return PawnActions.ExecuteCellMenu(handle, body);
                case "inspect_dialog": return InteractionActions.InspectDialog(handle, body);
                case "exec_dialog": return InteractionActions.ExecuteDialog(handle, body);

                // Work scheduling & right-click prioritized work
                case "set_work": return WorkActions.SetWorkPriorities(handle, body);
                case "reset_work": return WorkActions.ResetWorkPriorities(handle, body);
                case "prioritize": return WorkActions.Prioritize(handle, body);

                // Building, power, zones & designations
                case "place_blueprint": return BuildActions.PlaceBlueprint(map, body);
                case "build_room": return BuildActions.BuildRoom(map, handle, body);
                case "connect_hidden_power": return BuildActions.ConnectHiddenPower(map, body);
                case "connect_power": return BuildActions.ConnectExposedPower(map, body);
                case "create_growing_zone": return BuildActions.CreateGrowingZone(map, body);
                case "create_stockpile_zone": return BuildActions.CreateStockpileZone(map, body);
                case "cancel_blueprint": return BuildActions.CancelBlueprint(map, body);
                case "designate": return BuildActions.Designate(map, body);
                case "flick": return BuildActions.Flick(map, body);

                case "stockpile_settings": return BuildActions.StockpileSettings(map, body);
                case "debug_build": return DebugActions.Build(map, body);
                case "debug_build_comms": return DebugActions.BuildComms(map, body);

                // Crafting (explicit personal vs colony bills)
                case "craft_personal": return CraftActions.AddPersonalBill(map, handle, body);
                case "craft_colony": return CraftActions.AddColonyBill(map, handle, body);
                case "remove_bill": return CraftActions.RemoveBill(map, body);

                // Combat, tactical positioning & weapons
                case "draft": return CombatActions.Draft(handle, body);
                case "undraft": return CombatActions.Undraft(handle, body);
                case "attack_ranged": return CombatActions.AttackRanged(handle, body);
                case "attack_melee": return CombatActions.AttackMelee(handle, body);
                case "take_cover": return CombatActions.TakeCover(handle, body);
                case "retreat": return CombatActions.Retreat(handle, body);
                case "hunt": return CombatActions.HuntAnimal(map, handle, body);
                case "equip_weapon": return CombatActions.EquipWeapon(handle, body);
                case "drop_weapon": return CombatActions.DropWeapon(handle, body);

                // Colony management & universal Gizmos (psycasts, modded abilities, toggles, research, etc.)
                case "inspect_gizmos": return ColonyActions.InspectGizmos(map, handle, body);
                case "invoke_gizmo": return ColonyActions.InvokeGizmo(map, handle, body);
                case "unforbid_area": return ColonyActions.SetForbidden(map, body, forbidden: false);
                case "forbid_area": return ColonyActions.SetForbidden(map, body, forbidden: true);
                case "claim_building": return ColonyActions.ClaimBuilding(map, body);
                case "uninstall_building": return ColonyActions.UninstallBuilding(map, body);
                case "tame_animal": return ColonyActions.TameAnimal(map, body);
                case "slaughter_animal": return ColonyActions.SlaughterAnimal(map, body);

                default:
                    return ActionResult.Fail("unknown action: " + action);
            }
        }
    }
}
