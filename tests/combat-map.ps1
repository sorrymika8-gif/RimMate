#requires -Version 7.4
# Exercise the production cell classifier, attack and retreat handlers with an in-memory map and order recorder.
$ErrorActionPreference = 'Stop'
$src = Join-Path $PSScriptRoot '../RimAgent/Source'
$combat = Get-Content -LiteralPath "$src/Actions/CombatActions.cs" -Raw
$orders = Get-Content -LiteralPath "$src/Actions/PawnOrders.cs" -Raw
$pawnActions = Get-Content -LiteralPath "$src/Actions/PawnActions.cs" -Raw
$scanner = Get-Content -LiteralPath "$src/Perception/MapScanner.cs" -Raw
$codec = Get-Content -LiteralPath "$src/Core/JsonCodec.cs" -Raw

function Get-HandlerSection([string]$code, [string]$start, [string]$end) {
    $from = $code.IndexOf($start, [StringComparison]::Ordinal)
    $to = $code.IndexOf($end, [StringComparison]::Ordinal)
    if ($from -lt 0 -or $to -le $from) { throw "Missing source section $start" }
    return $code.Substring($from, $to - $from)
}

$fixture = @'
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using RimAgent.Core;
namespace RimAgent.Actions {
    enum FactionRelationKind { Neutral, Ally, Hostile }
    class Faction {
        public static Faction OfPlayer = new();
        public FactionRelationKind PlayerRelationKind;
        public bool HostileTo(Faction other) => PlayerRelationKind == FactionRelationKind.Hostile;
        public string Name => PlayerRelationKind.ToString();
    }
    enum AltitudeLayer { Normal, Conduits }
    class Def {
        public string defName = "Table";
        public AltitudeLayer altitudeLayer = AltitudeLayer.Normal;
        public bool mineable => false;
        public Def plant => null;
        public bool IsTree => false;
    }
    enum Danger { None, Some, Deadly }
    record struct IntVec3(int x, int z) {
        public IntVec3(int x, int y, int z) : this(x,z) {}
        public bool IsValid => x >= 0;
        public int DistanceToSquared(IntVec3 b) => (x-b.x)*(x-b.x)+(z-b.z)*(z-b.z);
        public float DistanceTo(IntVec3 b) => MathF.Sqrt(DistanceToSquared(b));
        public bool InBounds(Map map) => x >= 0 && z >= 0 && x < map.Size.x && z < map.Size.z;
        public bool Standable(Map map) => !map.Blocked.Contains(this);
        public Danger GetDangerFor(Pawn pawn, Map map) => pawn.Routes.GetValueOrDefault(this);
    }
    record CellRect(IntVec3 Center, int Radius) {
        public static CellRect CenteredOn(IntVec3 c, int radius) => new(c, radius);
        public IEnumerable<IntVec3> ClipInsideMap(Map map) {
            for(int x = Center.x - Radius; x <= Center.x + Radius; x++)
                for(int z = Center.z - Radius; z <= Center.z + Radius; z++) {
                    var c = new IntVec3(x,z);
                    if (c.InBounds(map)) yield return c;
                }
        }
    }
    class Thing {
        public Def def = new();
        public Faction Faction = new();
        public IntVec3 Position => new(3, 3);
        public string ThingID = "target";
        public string LabelShort => ThingID;
        public bool Spawned => true;
    }
    class Building : Thing {}
    class Building_Door : Building {}
    class Frame : Building {}
    class Blueprint : Thing {}
    class TerrainAffordanceDefOf { public const int Light = 1; }
    class TerrainDef { public List<int> affordances = new(){TerrainAffordanceDefOf.Light}; }
    class Map {
        public IntVec3 Size => new(40,40);
        public IntVec3 Base => new(20,20);
        public HashSet<IntVec3> Blocked = new();
        public Map thingGrid => this;
        public Map listerThings => this;
        public Map terrainGrid => this;
        public Map mapPawns => this;
        public List<Thing> AllThings = new();
        public IEnumerable<Pawn> AllPawnsSpawned => AllThings.OfType<Pawn>();
        public List<Thing> ThingsListAtFast(IntVec3 c) => AllThings;
        public TerrainDef TerrainAt(IntVec3 c) => new();
    }
    class Verb {
        public bool IsMeleeAttack => false;
        public bool CanHitTarget(Thing t) => true;
    }
    class Pawn : Thing {
        public bool IsPrisonerOfColony, IsSlaveOfColony;
        public Pawn RaceProps => this;
        public bool Animal => false;
        public bool Drafted => true;
        public bool Dead => false;
        public bool Downed => false;
        public bool WorkTagIsDisabled(int tag) => false;
        public bool CanReach(Thing t, int mode, Danger max) => true;
        public Dictionary<IntVec3,Danger> Routes = new();
        public List<Danger> PathChecks = new();
        public List<IntVec3?> Orders = new();
        public Danger NormalMaxDanger() => Danger.Some;
        public bool CanReach(IntVec3 c, int mode, Danger max) {
            PathChecks.Add(max);
            return mode == PathEndMode.OnCell && Routes.TryGetValue(c, out var required) && required <= max;
        }
        public Verb TryGetAttackVerb(Thing t, bool allowManualCastWeapons) => new();
    }
    class PawnHandle {
        public Pawn Pawn = new() { Faction = Faction.OfPlayer, ThingID = "self" };
        public Map MapHeld = new();
        public bool CanActOnMap => true;
        public string CannotActReason() => "cannot act";
    }
    class ColonyQuery {
        public static bool IsHostilePawn(Pawn p) => p.Faction?.HostileTo(Faction.OfPlayer) == true;
        public static IntVec3 ComputeBaseCenter(Map map) => map.Base;
    }
    class CoverUtility {
        public static float TotalSurroundingCoverScore(IntVec3 c, Map m) => 0;
        public static float CalculateOverallBlockChance(IntVec3 c, IntVec3 t, Map m) => 0;
    }
    class WorkTags { public const int Violent = 1; }
    class PathEndMode { public const int Touch = 1, OnCell = 2; }
    class JobDefOf { public const int AttackStatic = 1, AttackMelee = 2, Goto = 3; }
    class JobMaker {
        public static Job MakeJob(int def, Thing target) => new();
        public static Job MakeJob(int def, IntVec3 cell) => new() { Destination = cell };
    }
    class Job {
        public IntVec3? Destination;
        public int maxNumStaticAttacks, maxNumMeleeAttacks, expiryInterval;
        public bool endIfCantShootTargetFromCurPos;
        public Verb verbToUse;
    }
    class ActionResult {
        public static object Ok(string message, object data) => data;
        public static object Fail(string error, object data=null) => error;
    }
    class PawnActions {
'@
$checks = @'
        public object Submit(Job job, object details) { Pawn.Orders.Add(job.Destination); return "submitted"; }
    }
    public static class CombatMapCheck {
        static int passed;
        static void Check(bool ok, string description) {
            if (!ok) throw new Exception(description);
            passed++;
        }
        static void Target(Pawn target, bool allowNeutral, string expected) {
            foreach (bool ranged in new[] {true, false}) {
                var h = new PawnHandle();
                var selected = target ?? h.Pawn;
                h.MapHeld.AllThings.Add(selected);
                object Run(bool preview) => PawnOrders.Run(h,
                    JsonSerializer.SerializeToElement(new { targetId = selected.ThingID, allowNeutral, preview }),
                    o => Attack(o, ranged));
                var preview = JsonSerializer.SerializeToElement(Run(true));
                string actual = preview.GetProperty("protection").GetString();
                Check(actual == expected && h.Pawn.Orders.Count == 0, $"protection {actual}, expected {expected}");
                string result = (string)Run(false);
                Check(expected == null ? h.Pawn.Orders.Count == 1 && result == "submitted" :
                    h.Pawn.Orders.Count == 0 && result.StartsWith("safety_block: refusing to attack " + expected + " ("),
                    $"preview/execution mismatch for {expected}, got {result}");
            }
        }
        static char Cell(params Thing[] items) =>
            ClassifyCell(new Map { AllThings = items.ToList() }, new IntVec3(3, 3), new IntVec3(-1, -1));
        static void BaseRetreat() {
            var h = new PawnHandle();
            var center = h.MapHeld.Base;
            var near = new IntVec3(21,20);
            var farther = new IntVec3(18,20);
            var p = h.Pawn;
            object Run(bool preview = false, int distance = 12, string maxDanger = "None") =>
                Retreat(h, JsonSerializer.SerializeToElement(new { strategy = "base", preview, distance, maxDanger }));
            p.Routes[center] = p.Routes[near] = p.Routes[farther] = Danger.None;
            Run();
            Check(p.Orders.Single() == center, "reachable base center must win");
            p.Orders.Clear();
            h.MapHeld.Blocked.Add(center);
            var report = JsonSerializer.SerializeToElement(Run(preview: true, distance: 99));
            var choices = report.GetProperty("cells").GetProperty("candidates").EnumerateArray().ToList();
            Check(report.GetProperty("radius").GetInt32() == 12 && report.GetProperty("maxDanger").GetString() == "None" &&
                p.Orders.Count == 0, "base preview must clamp distance and leave orders alone");
            Check(choices.First().GetProperty("x").GetInt32() == center.x && choices.First().GetProperty("z").GetInt32() == center.z &&
                !choices.First().GetProperty("standable").GetBoolean() && !choices.First().GetProperty("reachable").GetBoolean(),
                "base preview must start at the blocked base center, not at the pawn");
            Check(choices.Any(c => c.GetProperty("x").GetInt32() == near.x && c.GetProperty("z").GetInt32() == near.z &&
                c.GetProperty("reachable").GetBoolean()), "base preview omitted reachable neighbor");
            Run();
            Check(p.Orders.Single() == near, "blocked center must choose nearest reachable cell");
            p.Orders.Clear();
            h.MapHeld.Blocked.Clear();
            p.Routes.Remove(center);
            p.Routes[near] = Danger.Some;
            Run();
            Check(p.Orders.Single() == farther && p.PathChecks.All(d => d == Danger.None),
                "standable but unreachable center must respect maxDanger on every fallback probe");
            p.Orders.Clear();
            Run(maxDanger: "Some");
            Check(p.Orders.Single() == near, "relaxed danger setting should allow the nearer path");
            p.Orders.Clear();
            Check(Run(distance: 1) is string limited && limited.StartsWith("no reachable cell") && p.Orders.Count == 0,
                "do not search beyond an explicit small radius");
            p.Routes.Clear();
            p.Routes[new IntVec3(33,20)] = Danger.None;
            Check(Run(distance: 99) is string failed && failed.StartsWith("no reachable cell") && p.Orders.Count == 0,
                "no reachable destination in the capped radius must not submit any order");
            var edge = new IntVec3(32,20);
            p.Routes[edge] = Danger.None;
            Run(distance: 99);
            Check(p.Orders.Single() == edge, "radius 12 boundary must be inclusive");
            p.Orders.Clear();
            p.PathChecks.Clear();
            p.Routes[edge] = Danger.Some;
            Retreat(h, JsonSerializer.SerializeToElement(new { strategy = "base" }));
            Check(p.Orders.Single() == edge && p.PathChecks.All(d => d == p.NormalMaxDanger()),
                "default retreat must search 12 cells and preserve the pawn's normal danger limit");
        }
        public static int Run() {
            BaseRetreat();
            Target(new Pawn(), false, "non-hostile pawn");
            Target(new Pawn(), true, null);
            Target(new Pawn { Faction = new Faction { PlayerRelationKind = FactionRelationKind.Hostile } }, false, null);
            Target(new Pawn { Faction = Faction.OfPlayer }, true, "player");
            Target(new Pawn { Faction = new Faction { PlayerRelationKind = FactionRelationKind.Ally } }, true, "ally");
            Target(new Pawn { IsPrisonerOfColony = true }, true, "colony custody");
            Target(new Pawn { IsSlaveOfColony = true }, true, "colony custody");
            Target(null, true, "self");
            Check(Cell(new Frame()) == 'P', "construction frame");
            Check(Cell(new Blueprint()) == 'P', "blueprint");
            Check(Cell(new Building()) == 'B', "building");
            Check(Cell(new Frame(), new Building_Door()) == '+', "frame masked door");
            Check(Cell(new Building_Door(), new Frame()) == '+', "door with later frame");
            Check(Cell(new Building { def = new Def { altitudeLayer = AltitudeLayer.Conduits } }, new Frame()) == 'P',
                "conduit masked frame");
            return passed;
        }
'@
$retreatStart = $combat.IndexOf('public static object Retreat(')
$retreat = $combat.Substring($retreatStart, $combat.LastIndexOf('    }') - $retreatStart)
$source = $fixture + [Environment]::NewLine +
    (Get-HandlerSection $pawnActions 'internal static object Walk(' 'public static object HaulTo') + '}' +
    (Get-HandlerSection $orders 'internal sealed class PawnOrders' 'internal bool CanTake') + $checks + [Environment]::NewLine +
    (Get-HandlerSection $combat 'internal static string ProtectedReason' 'public static object AttackRanged') +
    (Get-HandlerSection $combat 'private static object Attack(' 'public static object HuntAnimal') +
    $retreat.Replace('public static object Retreat(', 'private static object Retreat(') +
    (Get-HandlerSection $scanner 'public static bool IsConduitOrWire' 'public static object Scan(').Replace('public static', 'private static') +
    $scanner.Substring($scanner.IndexOf('private static char ClassifyCell')) + [Environment]::NewLine +
    'namespace RimAgent.Core {' + [Environment]::NewLine +
    $codec.Substring(0, $codec.IndexOf('namespace RimAgent.Core')) +
    $codec.Substring($codec.IndexOf('internal static class JsonCodec'))
Add-Type -TypeDefinition $source -Language CSharp
$count = [RimAgent.Actions.CombatMapCheck]::Run()
Write-Output "[PASS] Attack protection, base retreat and construction map markers ($count headless checks)"
