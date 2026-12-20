using System;
using System.IO;
using System.Reflection;
using HarmonyLib;
using RimAgent.Core;
using RimWorld;
using Verse;

namespace RimAgent.Tests
{
    // Reports two empty sites through RimAgent. Only the MCP clients take actions.
    [StaticConstructorOnStartup]
    internal static class ChatDebugFixture
    {
        private static readonly PropertyInfo Active = AccessTools.Property(
            typeof(Bootstrap).Assembly.GetType("RimAgent.Core.RuntimeHost"), "ActiveColony");
        private static readonly string Run;
        private static bool finished;

        static ChatDebugFixture()
        {
            if (!GenCommandLine.CommandLineArgPassed("quicktest") ||
                !GenCommandLine.CommandLineArgPassed("rimagent-test") ||
                !GenCommandLine.CommandLineArgPassed("rimagent-chat-fixture") ||
                !GenCommandLine.TryGetCommandLineArg("savedatafolder", out string location)) return;

            // Fail closed on a normal launch, prior save, or misdirected test folder.
            var data = new DirectoryInfo(Path.GetFullPath(location));
            if (!data.Name.StartsWith("rimagent-chat-fixture-", StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(data.Parent?.FullName, Path.TrimEndingDirectorySeparator(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(data.FullName, Path.TrimEndingDirectorySeparator(GenFilePaths.SaveDataFolderPath), StringComparison.OrdinalIgnoreCase) ||
                (data.Attributes & FileAttributes.ReparsePoint) != 0) return;
            var saves = Path.Combine(data.FullName, "Saves");
            if (Directory.Exists(saves) && Directory.GetFiles(saves, "*.rws").Length != 0) return;
            Run = data.Name;
            new Harmony("rimagent.tests.chatdebug").Patch(AccessTools.Method(typeof(Root), nameof(Root.Update)),
                postfix: new HarmonyMethod(typeof(ChatDebugFixture), nameof(OnFrame)));
        }

        private static void OnFrame()
        {
            if (finished || LongEventHandler.AnyEventNowOrWaiting ||
                Current.ProgramState != ProgramState.Playing || Find.CurrentMap == null) return;
            try
            {
                object current = Active.GetValue(null);
                if (current == null || !ReferenceEquals(AccessTools.Property(current.GetType(), "GameRef").GetValue(current), Current.Game)) return;
                if (AccessTools.Field(typeof(QuickStarter), "quickStarted").GetValue(null) is not true) return;
                finished = true;
                var first = Site(Find.CurrentMap, IntVec3.Invalid);
                var second = Site(Find.CurrentMap, first);
                var sites = new[] { new { x = first.x, z = first.z }, new { x = second.x, z = second.z } };
                AccessTools.Method(current.GetType(), "EmitEvent").Invoke(current, new object[] {
                    "fixture_debug_sites", "low", "Off-grid test sites", null, new { run = Run, sites }, null, null
                });
            }
            catch (Exception e)
            {
                finished = true;
                Log.Error("[ChatDebugFixture] " + e);
            }
        }

        private static IntVec3 Site(Map map, IntVec3 previous)
        {
            ThingDef console = ThingDefOf.CommsConsole;
            foreach (IntVec3 center in GenRadial.RadialCellsAround(map.Center, 50, true))
            {
                // Avoid the landing area and keep the two footprints independent.
                if (center.DistanceToSquared(map.Center) < 100 ||
                    (previous.IsValid && center.DistanceToSquared(previous) < 64)) continue;
                bool empty = true;
                foreach (IntVec3 cell in GenAdj.OccupiedRect(center, Rot4.South, console.Size))
                    if (!Clear(cell)) { empty = false; break; }
                if (!empty || !Clear(ThingUtility.InteractionCellWhenAt(console, center, Rot4.South, map)) ||
                    !GenConstruct.CanPlaceBlueprintAt(console, center, Rot4.South, map, false).Accepted ||
                    PowerConnectionMaker.BestTransmitterForConnector(center, map, null) != null) continue;
                return center;
            }
            throw new InvalidOperationException("No clear off-grid site for a comms console.");

            bool Clear(IntVec3 c) => c.InBounds(map) && !c.Fogged(map) && c.GetZone(map) == null &&
                c.Standable(map) && map.thingGrid.ThingsListAtFast(c).Count == 0;
        }
    }
}
