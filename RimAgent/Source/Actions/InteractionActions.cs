using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using HarmonyLib;
using RimAgent.Core;
using RimAgent.Domain;
using RimAgent.Events;
using RimWorld;
using Verse;
using Verse.AI;

namespace RimAgent.Actions
{
    // Only operate on a window opened by this pawn and this agent in this session.
    internal static class InteractionActions
    {
        private sealed class Interaction
        {
            public string AgentId;
            public string SessionId;
            public IntVec3 Cell;
            public Map Map;
            public Window Window;
            public readonly Stack<Window> Parents = new();
            public ICommunicable Contact;
            public Faction Faction => Contact as Faction;
            public Job Call;
            public int CallId;
            public JobDriver Driver;
            public string Failure;
            public string DialogId;
            public DiaNode Node;
            public object[] Choices;
            public bool KeepOpen;
            public string Unsupported;
        }

        private static readonly ConditionalWeakTable<Pawn, Interaction> Active = new();
        private static readonly ConditionalWeakTable<object, string> ContactIds = new();
        private static readonly FieldInfo MenuChoices = AccessTools.Field(typeof(FloatMenu), "options");
        private static readonly FieldInfo Node = AccessTools.Field(typeof(Dialog_NodeTree), "curNode");
        private static readonly FieldInfo OptionText = AccessTools.Field(typeof(DiaOption), "text");
        private static readonly FieldInfo Negotiator = AccessTools.Field(typeof(Dialog_Negotiation), "negotiator");
        private static readonly FieldInfo Target = AccessTools.Field(typeof(Dialog_Negotiation), "commTarget");
        private static readonly MethodInfo Interactive = AccessTools.PropertyGetter(typeof(Dialog_NodeTree), "InteractiveNow");
        private static readonly MethodInfo Activate = AccessTools.Method(typeof(DiaOption), "Activate");

        private static readonly Regex DebugMarker = new Regex(
            @"(?:^|[\s\[\(（【])(?:dev(?:eloper)?|debug|开发者|调试)(?:$|[\s\]\)）】:：])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex ExternalLabel = new Regex(
            @"打开(?:网页|网址|文件|文件夹|链接|目录|浏览器)|游戏设置|模组设置|open (?:url|link|folder|directory|file|browser|website)|game settings|mod settings|^(?:\w+://|www\.)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex SaveLabel = new Regex(
            @"(?:删除|覆盖|载入|读取|加载|写入)(?:当前|游戏)?(?:存档|游戏)|(?:delete|overwrite|load|write) (?:the |a )?(?:saved? game|save|game)|quit to|exit game|退出游戏|返回主菜单",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly string[] ExternalMethods =
            { "OpenURL", "OpenFile", "OpenFolder", "OpenDirectory", "OpenLink", "OpenBrowser", "Dialog_Options",
              "ModSettings", "Hyperlink", "System.Diagnostics.Process", "Clipboard", "GameDataSaveLoader", "Dialog_SaveFile",
              "Dialog_LoadFile", "SaveGame", "LoadGame", "DeleteSave", "DeleteFile", "GenFilePaths", "QuitTo", "ExitGame" };

        internal static bool IsDebug(string label, Delegate action) => DebugMarker.IsMatch(label ?? "") ||
            action?.GetInvocationList().Any(a => MethodName(a).Contains("Debug", StringComparison.OrdinalIgnoreCase) ||
                MethodName(a).Contains("DevMode", StringComparison.OrdinalIgnoreCase)) == true;

        private static string MethodName(Delegate d) => d.Method.DeclaringType?.FullName + "." + d.Method.Name;

        internal static string BlockedReason(string label, Delegate action)
        {
            if (string.IsNullOrWhiteSpace(label)) return "unidentified option";
            if (ExternalLabel.IsMatch(label)) return "external link, file or settings operation";
            if (SaveLabel.IsMatch(label)) return "save or session operation";
            if (action == null) return null;
            foreach (Delegate item in action.GetInvocationList())
            {
                string method = MethodName(item);
                foreach (string name in ExternalMethods)
                    if (method.Contains(name, StringComparison.OrdinalIgnoreCase)) return "external or session operation: " + name;
            }
            return null;
        }

        internal sealed class CallOption
        {
            public ICommunicable Contact;
            public FloatMenuOption Option;
            public string Id => ContactId(Contact);
        }

        private static string ContactId(ICommunicable target) => target == null ? null :
            target is ILoadReferenceable persistent ? persistent.GetUniqueLoadID() :
            ContactIds.GetValue(target, _ => Guid.NewGuid().ToString("N"));

        internal static Dictionary<string, List<CallOption>> Calls(PawnHandle handle, IntVec3 cell)
        {
            var calls = new Dictionary<string, List<CallOption>>(StringComparer.Ordinal);
            var console = cell.GetFirstThing<Building_CommsConsole>(handle.MapHeld);
            if (console == null || !console.CanUseCommsNow) return calls;
            foreach (ICommunicable contact in console.GetCommTargets(handle.Pawn))
            {
                var opt = contact.CommFloatMenuOption(console, handle.Pawn);
                if (opt == null) continue;
                string label = LetterInterceptor.CleanText(opt.Label);
                if (!calls.TryGetValue(label, out var matches)) calls.Add(label, matches = new List<CallOption>());
                matches.Add(new CallOption { Contact = contact, Option = opt });
            }
            return calls;
        }

        private static string Agent(JsonElement body)
        {
            string id = JsonCodec.GetStr(body, "agentId").Trim();
            return id.Length == 0 ? "default" : id;
        }

        internal static object MapInfo(PawnHandle handle) => new
        {
            requiredMapId = handle?.MapHeld?.uniqueID, currentMapId = Find.CurrentMap?.uniqueID,
            singlePawn = true, pawnId = handle?.Pawn?.ThingID
        };

        private static Interaction Begin(PawnHandle handle, JsonElement body, IntVec3 cell) => new Interaction
        {
            AgentId = Agent(body), SessionId = RuntimeHost.ActiveColony?.SessionId, Map = handle.MapHeld, Cell = cell,
            KeepOpen = JsonCodec.GetNullableBool(body, "keepMenuOpen") == true
        };

        private static Window BlockingWindow() => Find.WindowStack.Windows.LastOrDefault(w =>
            w is FloatMenu || w is Dialog_NodeTree || w.absorbInputAroundWindow);

        internal static string ButtonIssue(PawnHandle handle, string label, Delegate action)
        {
            string blocked = BlockedReason(label, action);
            if (blocked != null) return "safety_block: " + blocked;
            if (handle == null || !handle.CanActOnMap || handle.MapHeld != Find.CurrentMap)
                return "a bound pawn on the active map is required for interactive commands";
            var blocking = BlockingWindow();
            if (blocking != null) return "finish the open menu or dialog first: " + blocking.GetType().Name;
            return null;
        }

        private static void Attach(Interaction state, Window window)
        {
            state.Window = window;
            state.DialogId = null;
            state.Node = null;
            state.Choices = null;
            if (state.KeepOpen && window is FloatMenu menu) menu.vanishIfMouseDistant = false;
        }

        private static Window OpenWindow(Interaction state)
        {
            while (state.Window != null && !Find.WindowStack.IsOpen(state.Window))
                Attach(state, state.Parents.Count > 0 ? state.Parents.Pop() : null);
            return state.Window;
        }

        private static bool MatchesCall(Window w, Interaction state, Pawn pawn) =>
            w is Dialog_Negotiation && state.Contact != null && Negotiator?.GetValue(w) == pawn &&
            Target?.GetValue(w) == state.Contact;

        private static void Capture(Interaction state, Pawn pawn, Window[] before)
        {
            var stack = Find.WindowStack;
            var added = stack.Windows.Where(w => !before.Contains(w)).ToArray();
            var child = added.LastOrDefault(w => w is FloatMenu ||
                w is Dialog_NodeTree && (!(w is Dialog_Negotiation) || MatchesCall(w, state, pawn)));
            state.Unsupported = child == null ? added.LastOrDefault()?.GetType().Name : null;
            if (child != null && state.Window != null && stack.IsOpen(state.Window)) state.Parents.Push(state.Window);
            Attach(state, child ?? state.Window);
            OpenWindow(state);
        }

        private static void Register(Pawn pawn, Interaction state)
        {
            if (state.Window == null && state.Call == null) return;
            Active.Remove(pawn);
            Active.Add(pawn, state);
        }

        private static string Phase(Interaction state) => state.Window != null ? "open" : state.Call != null ?
            "pending" : state.Unsupported != null ? "unsupported_window" : state.Contact != null ? "submitted_untracked" : "executed";

        private static void FindCallWindow(Interaction state, Pawn pawn)
        {
            if (RuntimeHost.ActiveColony?.SessionId != state.SessionId || state.Window != null) return;
            foreach (Window w in Find.WindowStack.Windows)
                if (MatchesCall(w, state, pawn))
                {
                    Attach(state, w);
                    return;
                }
        }

        // The native job may start synchronously, be queued, or be interrupted.
        // Both reference and loadID must match because RimWorld pools Job objects.
        internal static void TrackCurrent(Pawn pawn)
        {
            if (!Active.TryGetValue(pawn, out var state) || state.Call == null || pawn.CurJob != state.Call ||
                state.Call.loadID != state.CallId || state.Call.commTarget != state.Contact ||
                state.SessionId != RuntimeHost.ActiveColony?.SessionId || pawn.jobs.curDriver == null ||
                state.Driver == pawn.jobs.curDriver) return;
            state.Driver = pawn.jobs.curDriver;
            state.Driver.AddFinishAction(condition =>
            {
                if (condition == JobCondition.Succeeded) FindCallWindow(state, pawn);
                state.Call = null;
                state.Driver = null;
                if (state.Window == null) state.Failure = "call ended without a supported negotiation: " + condition;
            });
        }

        internal static object InvokeButton(PawnHandle handle, JsonElement body, Thing owner, Command command, int index, string label)
        {
            var toggle = command as Command_Toggle;
            Action callback = toggle?.toggleAction ?? (command as Command_Action)?.action;
            if (callback == null) return ActionResult.Fail("button has no action");
            string issue = ButtonIssue(handle, label, callback);
            if (issue != null) return ActionResult.Fail(issue, MapInfo(handle));
            if (JsonCodec.GetNullableBool(body, "preview") == true)
                return ActionResult.Ok("button preview", new { index, label, thingId = owner.ThingID,
                    kind = command.GetType().Name, debug = IsDebug(label, callback) });
            var state = Begin(handle, body, owner.Position);
            var before = Find.WindowStack.Windows.ToArray();
            using (var scope = new MenuOrderScope(handle.Pawn, body))
            {
                callback();
                if (scope.Failure != null) return ActionResult.Fail(scope.Failure);
            }
            Capture(state, handle.Pawn, before);
            Register(handle.Pawn, state);
            bool? active = null;
            try { active = toggle?.isActive?.Invoke(); } catch { }
            return ActionResult.Ok("invoked gizmo #" + index + ": " + label, new
            {
                index, label, thingId = owner.ThingID, active, state = Phase(state), unsupportedWindow = state.Unsupported
            });
        }

        internal static object Choose(PawnHandle handle, JsonElement body, IntVec3 cell, FloatMenuOption chosen, int index, string label)
        {
            Pawn pawn = handle.Pawn;
            string issue = ButtonIssue(handle, label, chosen.action);
            if (issue != null) return ActionResult.Fail(issue, MapInfo(handle));
            var state = Begin(handle, body, cell);
            string targetId = JsonCodec.GetStr(body, "commTargetId").Trim();
            if (Calls(handle, cell).TryGetValue(label, out var options))
            {
                var contacts = options.Where(c => targetId == "" || c.Id == targetId).ToList();
                if (contacts.Count != 1 || JsonCodec.GetNullableInt(body, "index") != index ||
                    !string.Equals(JsonCodec.GetStr(body, "labelKeyword").Trim(), label, StringComparison.Ordinal))
                    return ActionResult.Fail("comms calls require an unambiguous target, index and complete label from inspect_menu");
                state.Contact = contacts[0].Contact;
                if (options.Count > 1)
                {
                    chosen = contacts[0].Option;
                    if (chosen.Disabled || chosen.action == null || BlockedReason(label, chosen.action) != null)
                        return ActionResult.Fail("selected communication target is unavailable");
                }
            }
            else if (targetId != "") return ActionResult.Fail("communication target changed; inspect_menu again");

            if (JsonCodec.GetNullableBool(body, "preview") == true)
                return ActionResult.Ok("right-click preview", new { preview = true, index, label, x = cell.x, z = cell.z,
                    commTargetId = ContactId(state.Contact), debug = IsDebug(label, chosen.action) });
            var before = Find.WindowStack.Windows.ToArray();
            var previous = pawn.jobs.AllJobs().Select(j => j.loadID).ToHashSet();
            using (var scope = new MenuOrderScope(pawn, body))
            {
                chosen.Chosen(colonistOrdering: true, floatMenu: null);
                if (scope.Failure != null) return ActionResult.Fail(scope.Failure);
            }
            Capture(state, pawn, before);
            if (state.Contact != null && state.Window == null)
            {
                state.Call = pawn.jobs.AllJobs().FirstOrDefault(j => j.def == JobDefOf.UseCommsConsole &&
                    j.commTarget == state.Contact && !previous.Contains(j.loadID));
                if (state.Call != null) state.CallId = state.Call.loadID;
            }
            Register(pawn, state);
            if (state.Call != null) TrackCurrent(pawn);
            return ActionResult.Ok("submitted right-click option #" + index + ": " + label, new
            {
                index, label, x = cell.x, z = cell.z, state = Phase(state), unsupportedWindow = state.Unsupported,
                commTargetId = ContactId(state.Contact), factionDef = state.Faction?.def.defName, factionName = state.Faction?.Name,
                job = pawn.CurJob?.def?.defName, callJobId = state.Call?.loadID, queued = state.Call != null && state.Call != pawn.CurJob
            });
        }

        public static object InspectDialog(PawnHandle handle, JsonElement body) => Dialog(handle, body, false);
        public static object ExecuteDialog(PawnHandle handle, JsonElement body) => Dialog(handle, body, true);

        private static object Dialog(PawnHandle handle, JsonElement body, bool execute)
        {
            Pawn pawn = handle.Pawn;
            if (!handle.CanActOnMap) return ActionResult.Fail(handle.CannotActReason());
            if (!Active.TryGetValue(pawn, out var state) || state.SessionId != RuntimeHost.ActiveColony?.SessionId ||
                !string.Equals(state.AgentId, Agent(body), StringComparison.OrdinalIgnoreCase) ||
                state.Map != handle.MapHeld || state.Map != Find.CurrentMap)
                return ActionResult.Fail("no interaction owned by this agent on the active map", MapInfo(handle));

            if (state.Call != null && state.Window == null)
            {
                if (state.Call.loadID != state.CallId || state.Call.commTarget != state.Contact || !pawn.jobs.AllJobs().Contains(state.Call))
                {
                    state.Failure = "call interrupted or replaced";
                    state.Call = null;
                }
                else
                {
                    if (pawn.CurJob == state.Call)
                    {
                        TrackCurrent(pawn);
                        FindCallWindow(state, pawn);
                    }
                    if (state.Window == null)
                        return execute ? ActionResult.Fail("communication still pending") :
                            ActionResult.Ok("communication pending", new
                            {
                                state = "pending", queued = state.Call != pawn.CurJob, callJobId = state.CallId,
                                commTargetId = ContactId(state.Contact), factionDef = state.Faction?.def.defName, factionName = state.Faction?.Name
                            });
                }
            }

            Window window = OpenWindow(state);
            var stack = Find.WindowStack;
            if (window == null)
            {
                Active.Remove(pawn);
                return ActionResult.Fail(state.Failure ?? "interaction has ended", new { state = "closed" });
            }
            if (!stack.GetsInput(window))
                return ActionResult.Fail("another window is blocking this interaction",
                    new { blockingWindow = stack.Windows.LastOrDefault(w => w != window && stack.GetsInput(w))?.GetType().Name });

            var menu = window as FloatMenu;
            var node = menu == null ? Node?.GetValue(window) as DiaNode : null;
            object[] choices = menu != null ? (MenuChoices?.GetValue(menu) as List<FloatMenuOption>)?.ToArray()
                                            : node?.options?.ToArray();
            if (choices == null) return ActionResult.Fail("unsupported menu or dialog layout", new { kind = window.GetType().Name });
            bool interactive = menu != null || Interactive?.Invoke(window, null) is true;
            var options = new List<object>();
            int? index = JsonCodec.GetNullableInt(body, "index");
            string requested = JsonCodec.GetStr(body, "labelKeyword").Trim();
            bool close = JsonCodec.GetNullableBool(body, "closeMenu") == true;
            bool preview = JsonCodec.GetNullableBool(body, "preview") == true;
            if (execute)
            {
                if (!interactive) return ActionResult.Fail("dialog is not interactive yet; retry after the opening delay");
                if (state.DialogId == null || state.DialogId != JsonCodec.GetStr(body, "dialogId") ||
                    state.Node != node || !state.Choices.SequenceEqual(choices))
                    return ActionResult.Fail("stale dialogId or changed options; inspect_dialog again");
                if (close && menu == null) return ActionResult.Fail("closeMenu only applies to an owned FloatMenu");
                if (close && !index.HasValue && requested.Length == 0)
                {
                    if (preview) return ActionResult.Ok("close menu preview", new { preview, close });
                    state.DialogId = null;
                    if (!stack.TryRemove(menu, true)) return ActionResult.Fail("menu could not be closed");
                    if (OpenWindow(state) == null) Active.Remove(pawn);
                    return ActionResult.Ok("closed agent menu", new { state = state.Window == null ? "closed" : "open" });
                }
                if (!index.HasValue || requested.Length == 0)
                    return ActionResult.Fail("exec_dialog requires dialogId, index and the complete option label from inspect_dialog");
            }

            for (int i = 0; i < choices.Length; i++)
            {
                var opt = choices[i] as FloatMenuOption;
                var dia = choices[i] as DiaOption;
                if (opt == null && dia == null) continue;
                string rawLabel = opt?.Label ?? OptionText?.GetValue(dia) as string;
                string label = LetterInterceptor.CleanText(rawLabel);
                Delegate action = opt?.action ?? dia?.action;
                string blockedReason = BlockedReason(label, action) ?? (dia != null && dia.hyperlink.def != null ?
                    "linked definition opens a separate interface" : BlockedReason(label, dia?.linkLateBind));
                if (opt != null) blockedReason ??= PawnActions.MenuAttackIssue(state.Map, state.Cell, opt, body);
                bool disabled = opt != null ? opt.Disabled || opt.action == null : dia.disabled;
                bool disconnect = window is Dialog_Negotiation && dia?.resolveTree == true && dia.action == null &&
                    dia.link == null && dia.linkLateBind == null && dia.hyperlink.def == null;
                if (!execute)
                {
                    options.Add(new
                    {
                        index = i, label, rawLabel, disabled = disabled || blockedReason != null, blockedReason,
                        disabledReason = dia?.disabledReason, disconnect, resolveTree = dia?.resolveTree,
                        hasAction = action != null, hasLink = dia?.link != null || dia?.linkLateBind != null,
                        debug = IsDebug(label, action)
                    });
                    continue;
                }
                if (index != i || label != requested) continue;
                if (blockedReason != null) return ActionResult.Fail("safety_block: " + blockedReason);
                if (disabled) return ActionResult.Fail("disabled option: " + label);
                if (dia != null && (dia.dialog != window || Activate == null))
                    return ActionResult.Fail("dialog changed or not supported");
                if (preview) return ActionResult.Ok("dialog option preview", new { preview, index, label, disconnect, close });
                var before = stack.Windows.ToArray();
                state.DialogId = null;
                state.KeepOpen = JsonCodec.GetNullableBool(body, "keepMenuOpen") ?? state.KeepOpen;
                using (var scope = new MenuOrderScope(pawn, body))
                {
                    if (opt != null)
                    {
                        opt.Chosen(menu.givesColonistOrders, menu);
                        if (close && stack.IsOpen(menu)) stack.TryRemove(menu, true);
                    }
                    else Activate.Invoke(dia, null);
                    if (scope.Failure != null) return ActionResult.Fail(scope.Failure);
                }
                Capture(state, pawn, before);
                if (state.Window == null) Active.Remove(pawn);
                return ActionResult.Ok("selected dialog option: " + label, new
                {
                    index = i, label, state = state.Unsupported != null ? "unsupported_window" : state.Window == null ? "closed" : "open",
                    unsupportedWindow = state.Unsupported, commTargetId = ContactId(state.Contact), factionDef = state.Faction?.def.defName,
                    factionName = state.Faction?.Name, goodwill = state.Faction?.PlayerGoodwill
                });
            }
            if (execute) return ActionResult.Fail("option is restricted, missing or changed; inspect_dialog again");
            state.Node = node;
            state.Choices = choices;
            state.DialogId = Guid.NewGuid().ToString("N");
            return ActionResult.Ok("agent interaction", new
            {
                state = "open", dialogId = state.DialogId, kind = window.GetType().Name, interactive,
                text = node == null ? null : LetterInterceptor.CleanText(node.text.ToString()),
                commTargetId = ContactId(state.Contact), factionDef = state.Faction?.def.defName, factionName = state.Faction?.Name,
                goodwill = state.Faction?.PlayerGoodwill, options
            });
        }
    }
}
