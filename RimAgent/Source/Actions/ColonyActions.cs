using System;
using System.Linq;
using static RimAgent.Actions.ColonyInputs;
using System.Collections.Generic;
using System.Text.Json;
using RimAgent.Core;
using RimAgent.Domain;
using RimAgent.Events;
using RimWorld;
using Verse;

namespace RimAgent.Actions
{
    // Colony management & universal Gizmo actions (all explicit single-purpose methods, zero boolean behavior flags).
    internal static class ColonyActions
    {
        private static string Label(Command command) =>
            LetterInterceptor.CleanText(command.LabelCap ?? command.defaultLabel ?? "");

        // Labels are localized presentation, never a permission boundary.
        private static List<Command> Commands(Thing thing) =>
            thing.GetGizmos().OfType<Command>().Where(c => c.Visible).ToList();

        private static string Issue(Map map, PawnHandle handle, Thing target, Command command)
        {
            if (!target.Spawned || target.Map != map) return "gizmo host is no longer on this map";
            if (target is Pawn && target != handle?.Pawn) return "safety_block: only the bound pawn's controls are available";
            if (command.Disabled) return "gizmo disabled: " + LetterInterceptor.CleanText(command.disabledReason ?? "");
            if (command is Command_Ability ability)
            {
                if (ability.devGizmo && (!Prefs.DevMode || DevModePermanentlyDisabledUtility.Disabled))
                    return "developer mode is off";
                if (target != handle?.Pawn || ability.Ability?.pawn != target) return "ability belongs to another pawn";
                return null;
            }
            if (command is not Command_Action && command is not Command_Toggle)
                return "requires native interactive targeting";
            Delegate action = command is Command_Toggle toggle ? toggle.toggleAction : ((Command_Action)command).action;
            return action == null ? "no direct command delegate" : InteractionActions.ButtonIssue(handle, Label(command), action);
        }

        public static object InspectGizmos(Map map, PawnHandle handle, JsonElement body)
        {
            Thing target = ResolveGizmoTarget(map, handle, body, out string err);
            if (target == null) return ActionResult.Fail(err);

            var items = new List<object>();
            int idx = 0;
            foreach (Command cmd in Commands(target))
            {
                string kind = cmd is Command_Ability ? "Command_Ability" : cmd is Command_Toggle ? "toggle" : (cmd is Command_Action ? "action" : cmd.GetType().Name);
                bool? active = null;
                if (cmd is Command_Toggle ct && ct.isActive != null)
                {
                    try { active = ct.isActive(); } catch { }
                }
                Ability ability = (cmd as Command_Ability)?.Ability;
                bool disabled = cmd.Disabled;
                string issue = Issue(map, handle, target, cmd);
                items.Add(new
                {
                    index = idx++,
                    kind, commandType = cmd.GetType().FullName,
                    invokable = issue == null, issue, developerAbility = cmd is Command_Ability { devGizmo: true },
                    debug = cmd is Command_Ability { devGizmo: true } || InteractionActions.IsDebug(Label(cmd),
                        cmd is Command_Action ca ? ca.action : (cmd as Command_Toggle)?.toggleAction),
                    parameters = ability?.def?.targetRequired == true ? "targetId or x,z" : "no target",
                    label = Label(cmd),
                    desc = LetterInterceptor.CleanText(ability?.def?.description ?? cmd.Desc ?? cmd.defaultDesc ?? ""),
                    disabled,
                    disabledReason = disabled ? LetterInterceptor.CleanText(cmd.disabledReason ?? "") : null,
                    active,
                    ability = AbilityActions.Describe(ability),
                });
            }
            return ActionResult.Ok("found " + items.Count + " gizmos on " + target.LabelShort,
                new { thingId = target.ThingID, target = target.LabelShort, gizmos = items });
        }

        public static object InvokeGizmo(Map map, PawnHandle handle, JsonElement body)
        {
            Thing target = ResolveGizmoTarget(map, handle, body, out string err);
            if (target == null) return ActionResult.Fail(err);
            if (target is Pawn && target != handle?.Pawn)
                return ActionResult.Fail("safety_block: can only invoke pawn gizmos on the bound pawn");

            int? index = JsonCodec.GetNullableInt(body, "index");
            string keyword = JsonCodec.GetStr(body, "labelKeyword", "").Trim();
            if (keyword.Length == 0)
                return ActionResult.Fail("specify index and full labelKeyword, or unique labelKeyword from inspect_gizmos");

            var cmds = Commands(target);

            Command chosen = null;
            int chosenIdx = -1;
            if (index.HasValue)
            {
                if (index.Value < 0 || index.Value >= cmds.Count)
                    return ActionResult.Fail("gizmo index out of range (0.." + (cmds.Count - 1) + ")");
                chosen = cmds[index.Value];
                chosenIdx = index.Value;
            }
            else
            {
                for (int i = 0; i < cmds.Count; i++)
                {
                    if (Label(cmds[i]).IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        if (chosen != null)
                            return ActionResult.Fail("ambiguous gizmo label '" + keyword + "'; select an index from inspect_gizmos");
                        chosen = cmds[i];
                        chosenIdx = i;
                    }
                }
            }

            if (chosen == null) return ActionResult.Fail("no matching gizmo, inspect again");
            string cleanLabel = Label(chosen);
            if (chosen is not Command_Ability && AbilityActions.HasTarget(body))
                return ActionResult.Fail("selected gizmo does not accept an ability target, check kind and index");
            if (index.HasValue && !Same(keyword, cleanLabel))
                return ActionResult.Fail("gizmo index no longer matches labelKeyword; inspect_gizmos again");
            string issue = Issue(map, handle, target, chosen);
            if (issue != null) return ActionResult.Fail(issue, new { thingId = target.ThingID, index = chosenIdx, label = cleanLabel });

            if (chosen is Command_Ability ability)
                return AbilityActions.Cast(map, handle, target, ability, chosenIdx, cleanLabel, body);

            return InteractionActions.InvokeButton(handle, body, target, chosen, chosenIdx, cleanLabel);
        }

        public static object SetResearch(JsonElement body)
        {
            if (Find.ResearchManager == null) return ActionResult.Fail("ResearchManager unavailable");
            string keyword = JsonCodec.GetStr(body, "project", "").Trim();
            if (keyword.Length == 0) return ActionResult.Fail("project defName or label required");

            var hits = Matches(DefDatabase<ResearchProjectDef>.AllDefsListForReading, keyword);
            if (hits.Count != 1 || hits[0].IsFinished || !hits[0].CanStartNow)
                return ActionResult.Fail(hits.Count > 1 ? "ambiguous research project" : "no currently startable research project",
                    new { candidates = hits.Select(d => new { def = d.defName, d.label, d.IsFinished, d.CanStartNow }).ToArray() });
            bool preview = Flag(body, "preview");
            var project = hits[0];
            if (!preview) Find.ResearchManager.SetCurrentProject(project);
            return ActionResult.Ok(preview ? "research preview" : "research selected",
                new { preview, def = project.defName, project.label, project.baseCost });
        }

        public static object SetForbidden(Map map, JsonElement body, bool forbidden)
        {
            var targets = Targets(map, body);
            bool preview = Flag(body, "preview"), partial = Flag(body, "allowPartial");
            bool precise = Has(body, "thingId") || Has(body, "thingIds");
            var valid = targets.Where(t => t.def.EverHaulable && !t.Position.Fogged(map)
                && t.TryGetComp<CompForbiddable>() != null).ToList();
            var rejected = precise ? targets.Except(valid).Select(t => t.ThingID).ToArray() : Array.Empty<string>();
            var results = new List<object>();
            int changed = 0;
            foreach (var t in valid)
            {
                var comp = t.TryGetComp<CompForbiddable>();
                bool before = comp.Forbidden;
                if (before != forbidden && !preview && (partial || rejected.Length == 0)) comp.Forbidden = forbidden;
                if (before != comp.Forbidden) changed++;
                results.Add(new { thingId = t.ThingID, before, after = comp.Forbidden, wouldChange = before != forbidden });
            }
            var data = new { preview, changed, forbidden, results, rejected };
            return rejected.Length == 0 && valid.Count > 0 ? ActionResult.Ok("forbidden state", data)
                : ActionResult.Fail("no items or ineligible targets", data);
        }

        public static object ClaimBuilding(Map map, JsonElement body) =>
            Order(map, body, new Designator_Claim(), null);
        public static object UninstallBuilding(Map map, JsonElement body) =>
            Order(map, body, new Designator_Uninstall(), DesignationDefOf.Uninstall);
        public static object TameAnimal(Map map, JsonElement body) =>
            Order(map, body, new Designator_Tame(), DesignationDefOf.Tame);
        public static object SlaughterAnimal(Map map, JsonElement body) =>
            Order(map, body, new Designator_Slaughter(), DesignationDefOf.Slaughter);

        private static object Order(Map map, JsonElement body, Designator designator, DesignationDef designation)
        {
            bool animal = designator is Designator_Tame || designator is Designator_Slaughter;
            string id = Text(body, animal ? "targetId" : "thingId");
            var t = map.listerThings.AllThings.FirstOrDefault(t => t.Spawned && t.ThingID == id);
            if (t == null || t.Position.Fogged(map)) return ActionResult.Fail("target not found on map");
            if (map != Find.CurrentMap) return ActionResult.Fail("native designator uses the current map");
            if (animal ? t is not Pawn p || !p.IsAnimal || p.Dead : t is not Building)
                return ActionResult.Fail(designator is Designator_Tame ? "not a tameable wild animal" :
                    designator is Designator_Slaughter ? "not a tamed colony animal" : "not a building");
            if (designator is Designator_Tame ? t.Faction != null :
                designator is Designator_Claim ? !t.ClaimableBy(Faction.OfPlayer) : t.Faction != Faction.OfPlayer)
                return ActionResult.Fail("ineligible ownership");
            bool preview = Flag(body, "preview");
            if (!preview && DebugSettings.godMode) return ActionResult.Fail("active god tool changes native order execution");
            var report = designator.CanDesignateThing(t);
            if (!report.Accepted) return ActionResult.Fail(report.Reason ?? "native designator rejected target");
            if (!preview) designator.DesignateThing(t);
            bool applied = !preview && (designation == null ? t.Faction == Faction.OfPlayer :
                !t.Spawned || map.designationManager.DesignationOn(t, designation) != null);
            var data = new { preview, thingId = id, applied, order = designator.GetType().Name };
            return preview || applied ? ActionResult.Ok(preview ? "order preview" : "order applied", data)
                : ActionResult.Fail("native designator did not apply order", data);
        }

        public static object SetSchedule(PawnHandle handle, JsonElement body)
        {
            if (!handle.Found || handle.Pawn == null || handle.Lifecycle != "alive")
                return ActionResult.Fail(handle.CannotActReason());
            Pawn p = handle.Pawn;
            if (p.timetable == null) return ActionResult.Fail("pawn has no timetable");

            int startHour = JsonCodec.GetInt(body, "startHour", -1);
            int endHour = JsonCodec.GetInt(body, "endHour", startHour);
            if (startHour < 0 || startHour > 23 || endHour < 0 || endHour > 23)
                return ActionResult.Fail("explicit startHour and optional endHour must be in 0..23");
            string assignment = Text(body, "assignment");
            if (assignment.Length == 0) return ActionResult.Fail("assignment required");

            TimeAssignmentDef ta = DefDatabase<TimeAssignmentDef>.GetNamedSilentFail(assignment);
            if (ta == null)
            {
                switch (assignment.ToLowerInvariant())
                {
                    case "work": case "工作": ta = TimeAssignmentDefOf.Work; break;
                    case "sleep": case "睡觉": ta = TimeAssignmentDefOf.Sleep; break;
                    case "joy": case "recreation": case "娱乐": ta = TimeAssignmentDefOf.Joy; break;
                    case "meditate": case "冥想": ta = TimeAssignmentDefOf.Meditate; break;
                    case "anything": case "自由": ta = TimeAssignmentDefOf.Anything; break;
                    default: return ActionResult.Fail("unknown timetable assignment: " + assignment);
                }
            }

            bool preview = Flag(body, "preview");
            var hours = new List<object>();
            int hoursSet = 0;
            for (int h = startHour; ; h = (h + 1) % 24)
            {
                var before = p.timetable.GetAssignment(h);
                if (!preview && before != ta) p.timetable.SetAssignment(h, ta);
                var after = p.timetable.GetAssignment(h);
                if (after != before) hoursSet++;
                hours.Add(new { hour = h, before = before?.defName, after = after?.defName });
                if (h == endHour) break;
            }
            return ActionResult.Ok(preview ? "schedule preview" : "schedule edited",
                new { preview, startHour, endHour, hoursSet, hours, assignment = ta.defName });
        }

        private static Thing ResolveGizmoTarget(Map map, PawnHandle handle, JsonElement body, out string error)
        {
            error = "";
            string thingId = Text(body, "thingId");
            if (thingId.Length > 0)
            {
                foreach (Thing t in map.listerThings.AllThings)
                    if (t != null && t.Spawned && string.Equals(t.ThingID, thingId, StringComparison.Ordinal))
                        return t;
                error = "thingId not found on map: " + thingId;
                return null;
            }
            if (handle == null || !handle.Found || handle.Pawn == null)
            {
                error = handle != null ? handle.CannotActReason() : "no bound pawn";
                return null;
            }
            if (handle.MapHeld != map)
            {
                error = "bound pawn is on another map";
                return null;
            }
            return handle.Pawn;
        }
    }
}
