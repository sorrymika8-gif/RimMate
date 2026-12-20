#requires -Version 7.4
# Real decision logic with a recording adapter, no game or save access.
$ErrorActionPreference = 'Stop'
$src = Join-Path $PSScriptRoot '../RimAgent/Source'
$orders = Get-Content -LiteralPath "$src/Actions/PawnOrders.cs" -Raw
$menus = Get-Content -LiteralPath "$src/Actions/InteractionActions.cs" -Raw
$codec = Get-Content -LiteralPath "$src/Core/JsonCodec.cs" -Raw
$fixture = @'
using System;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Linq;
using System.Collections.Generic;
using RimAgent.Core;
namespace RimAgent.Actions
{
    class Thing
    {
        public string ThingID, LabelShort = "coat", label = "", defName = "";
        public Thing def => this;
        public bool Spawned = true, Destroyed = false, Forbidden = false;
        public object ParentHolder = null;
        public int stackCount = 4, Position, ChangeCount;
        public bool IsForbidden(Pawn p) => Forbidden;
        public void SetForbidden(bool value, bool warn) { Forbidden = value; ChangeCount++; }
    }
    static class Distance { public static int DistanceToSquared(this int x, int y) => (x-y)*(x-y); }
    class Pawn
    {
        public object inventory = new();
        public int Position = 0;
        public bool Drafted = false;
        public Job CurJob => jobs.Current;
        public Jobs jobs = new();
    }
    class Job
    {
        public Job def => this;
        public string defName = "Wear";
        public int loadID = 1;
    }
    enum JobTag { Misc }
    class Jobs
    {
        public bool Accept, Throw;
        public int Calls;
        public Job Current;
        public List<Job> Queued = new();
        public List<Job> AllJobs() => Queued;
        public bool TryTakeOrderedJob(Job job, JobTag tag, bool requestQueueing)
        {
            Calls++;
            if (Throw) throw new InvalidOperationException();
            if (!Accept) return false;
            if (requestQueueing) Queued.Add(job);
            else Current = job;
            return true;
        }
    }
    static class ActionResult
    {
        public static object Fail(string message, object data = null) => new { ok = false, data };
        public static object Ok(string message, object data = null) => new { ok = true, data };
    }
    public sealed class PawnOrderCheck
    {
        private readonly Pawn Pawn = new();
        private const string MaxDanger = "Some";
        private JsonElement Body;
        private bool CanTake(Thing item) => true;
        private object Details(Thing item) => item.ThingID;
        private static void DebugGoodwill() {}
        private static void OpenURL() {}
        private int passed;
        private void Check(bool ok, string description)
        {
            if (!ok) throw new Exception(description);
            passed++;
        }
        private void Args(object args) => Body = JsonSerializer.SerializeToElement(args);
        public static int Run() => new PawnOrderCheck().Test();
        private int Test()
        {
            var item = new Thing { ThingID = "A", Position = 5 };
            var other = new Thing { ThingID = "B", Position = 1 };
            var items = new[] { item, other };
            Args(new { keyword="coat" });
            Check(!Select(items, "missing", out _, out _), "ambiguous item must not be chosen");
            Args(new { thingId="A", keyword="coat" });
            Check(Select(items, "missing", out var exact, out _) && exact == item, "exact item");
            Args(new { thingId="C", keyword="coat", strategy="nearest" });
            Check(!Select(items, "missing", out _, out _), "no substitution for stale ID");
            Args(new { keyword="coat", strategy="nearest" });
            Check(Select(items, "missing", out var nearest, out _) && nearest == other, "nearest must be explicit");
            other.Forbidden = true;
            Check(Select(items, "missing", out nearest, out _) && nearest == item, "nearest permitted item");
            Args(new { preview=true, limit=1 });
            Check(!Select(items, "missing", out _, out var result) && JsonCodec.Serialize(result).Contains("\"nextOffset\":1"), "preview must page, never select");
            Args(new {});
            Check(Count(Body, item, out var count, out _) && count == 1, "default amount");
            Args(new { wholeStack=true });
            Check(Count(Body, item, out count, out _) && count == 4, "whole stack");
            foreach (object args in new object[]{new {count=0},new {count=-1},new {count=5},new {count=1,wholeStack=true}})
            {
                Args(args);
                Check(!Count(Body, item, out _, out _), "invalid amount: " + args);
            }
            Args(new {count=1.6});
            Check(JsonCodec.ValidateFields(Body,"count","wholeStack") != null, "fractional stack amount");
            Args(new {});
            Submit(new Job(),new {thingId="B"},other);
            Check(other.Forbidden && other.ChangeCount == 0 && Pawn.jobs.Calls == 0,"implicit unforbid");
            Args(new {unforbid=true, queue=true});
            Submit(new Job(),new {thingId="B"},other);
            Check(other.Forbidden && other.ChangeCount == 2 && Pawn.jobs.Calls == 1,"restore refused order");
            Pawn.jobs.Throw = true;
            try { Submit(new Job(),new {thingId="B"},other); }
            catch (InvalidOperationException) { }
            Check(other.Forbidden && other.ChangeCount == 4,"restore on exception");
            Pawn.jobs.Throw = false;
            Pawn.jobs.Accept = true;
            string receipt = JsonCodec.Serialize(Submit(new Job(),new {thingId="B"},other));
            Check(!other.Forbidden && Pawn.jobs.Queued.Count==1 && Pawn.CurJob==null &&
                receipt.Contains("\"queued\":true") && receipt.Contains("\"thingId\":\"B\""),"accepted queued order");
            Action debug = DebugGoodwill, open = OpenURL;
            Check(IsDebug("(Debug) Goodwill +10",debug) && BlockedReason("(Debug) Goodwill +10",debug) == null,"debug menu");
            Check(BlockedReason("游戏内调试",debug) == null, "localized debug label");
            Check(BlockedReason("Open folder",debug) != null && BlockedReason("Help",open) != null,"external operation");
            Check(BlockedReason("(Debug) Delete save",debug) != null && BlockedReason("删除存档",debug) != null,"save operation");
            return passed;
        }
'@

function Get-SourceSection([string]$code, [string]$start, [string]$end) {
    $from = $code.IndexOf($start, [StringComparison]::Ordinal)
    $to = $code.IndexOf($end, [StringComparison]::Ordinal)
    if ($from -lt 0 -or $to -le $from) { throw "Missing source section $start" }
    return $code.Substring($from, $to - $from)
}

$source = $fixture + [Environment]::NewLine +
    (Get-SourceSection $menus 'private static readonly Regex DebugMarker' 'internal sealed class CallOption') +
    (Get-SourceSection $orders 'internal bool Preview' 'internal bool Has(string') +
    (Get-SourceSection $orders 'internal int Number' 'internal bool HasCell') +
    (Get-SourceSection $orders 'internal object Page' 'internal bool CanGo') +
    $orders.Substring($orders.IndexOf('internal bool Select(')) + [Environment]::NewLine +
    'namespace RimAgent.Core {' + [Environment]::NewLine +
    $codec.Substring(0, $codec.IndexOf('namespace RimAgent.Core')) +
    $codec.Substring($codec.IndexOf('internal static class JsonCodec'))
Add-Type -TypeDefinition $source -Language CSharp
$count = [RimAgent.Actions.PawnOrderCheck]::Run()
Write-Output "[PASS] Pawn order selection, amounts, rollback, queueing and menu boundaries ($count headless checks)"

# Recreate the native probe sequence. Invoke only the two actual Harmony prefixes
# on the fake bills, so no patch is registered in this test process.
$menuSource = Get-Content -LiteralPath "$src/Actions/MenuCandidates.cs" -Raw
$menuAdapter = @'
namespace HarmonyLib
{
    class HarmonyPatch : Attribute { public HarmonyPatch(Type t, string name) {} }
}
namespace RimWorld
{
    class Bill_Production
    {
        public bool paused;
        public void ShouldDoNow()
        {
            Probe.Prefix("CapturePause", this);
            paused = !paused;
        }
    }
    class BillStack
    {
        public int deleted;
        public void RemoveIncompletableBills()
        {
            if ((bool)Probe.Prefix("SkipRemoval")) deleted++;
        }
    }
    static class FloatMenuMakerMap
    {
        public static List<FloatMenuOption> GetOptions(List<Pawn> pawns, IntVec3 cell, out object context)
        {
            context = null;
            Probe.A.ShouldDoNow();
            Probe.B.ShouldDoNow();
            Probe.A.ShouldDoNow();
            Probe.Stack.RemoveIncompletableBills();
            if (Probe.Throw) throw new InvalidOperationException("probe interrupted");
            return new List<FloatMenuOption>();
        }
    }
    public static class Probe
    {
        internal static Bill_Production A = new(), B = new() { paused = true };
        internal static BillStack Stack = new();
        internal static bool Throw;
        internal static object Prefix(string type, params object[] args)
        {
            const System.Reflection.BindingFlags hidden = System.Reflection.BindingFlags.NonPublic;
            return typeof(RimAgent.Actions.MenuCandidates).GetNestedType(type, hidden)
                .GetMethod("Prefix", hidden | System.Reflection.BindingFlags.Static).Invoke(null, args);
        }
        public static void Run()
        {
            foreach (bool stop in new[] { false, true })
            {
                Throw = stop;
                try { RimAgent.Actions.MenuCandidates.Read(new Pawn(), new IntVec3()); }
                catch (InvalidOperationException) when (stop) { }
                if (A.paused || !B.paused || Stack.deleted != 0)
                    throw new Exception("bill state changed during menu enumeration");
            }
            A.ShouldDoNow();
            Stack.RemoveIncompletableBills();
            if (!A.paused || Stack.deleted != 1) throw new Exception("scope leaked into native UI");
        }
    }
}
namespace Verse
{
    class Pawn {}
    class IntVec3 { public IntVec3 ToVector3Shifted() => this; }
    class FloatMenuOption {}
}
'@
Add-Type -TypeDefinition ($menuSource + [Environment]::NewLine + $menuAdapter) -Language CSharp
[RimWorld.Probe]::Run()
Write-Output '[PASS] Menu bill protection during enumeration, exceptions and normal UI calls'
