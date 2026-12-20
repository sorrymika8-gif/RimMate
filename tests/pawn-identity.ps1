#requires -Version 7.4
# Compile the actual ID and manual name resolvers against a minimal in-memory world.
$ErrorActionPreference = 'Stop'
$source = Join-Path $PSScriptRoot '..\RimAgent\Source'
$resolver = Get-Content -Raw -LiteralPath (Join-Path $source 'Domain\PawnResolver.cs')
$window = Get-Content -Raw -LiteralPath (Join-Path $source 'UI\ChatRoomWindow.cs')
$history = [regex]::Match($window, '(?m)^\s*Pawn speakerPawn = ([^;]+);')
if (!$history.Success) { throw 'Missing chat speaker resolution' }
$fixtures = @'
namespace RimAgent.Core {
    public class AgentProfile { public string PawnThingId, FallbackName; }
}
namespace RimWorld {
    public class Faction { public static Faction OfPlayer = new(); }
}
namespace RimWorld.Planet {
    public class Caravan {
        public Faction Faction = Faction.OfPlayer;
        public string LabelCap = "traveling";
        public List<Pawn> PawnsListForReading = new();
    }
}
namespace Verse {
    public struct IntVec3 { public static IntVec3 Invalid => default; }
    public interface IThingHolder {}
    public class Thing : IThingHolder {
        public string ThingID, LabelShort, defName;
        public Thing def => this;
        public IntVec3 PositionHeld;
        public bool Spawned;
        public IThingHolder ParentHolder;
    }
    public class ThingComp : IThingHolder { public Thing parent; }
    public class WorldObject : IThingHolder { public string LabelCap, defName; public WorldObject def => this; }
    public class Pawn : Thing {
        public string ToStringFull;
        public Pawn Name => this;
        public Faction Faction = Faction.OfPlayer;
        public Pawn RaceProps => this;
        public bool Humanlike = true, IsFreeColonist = true, Dead, Downed, InMentalState;
        public Map MapHeld;
        public Pawn(string id, string name) { ThingID=id; LabelShort=name; ToStringFull="Full " + name; }
    }
    public class Corpse : Thing { public Pawn InnerPawn; }
    public class Map {
        public Map mapPawns => this;
        public Map listerThings => this;
        public List<Pawn> AllPawns = new(), Nested = new();
        public List<Pawn> FreeColonists => AllPawns;
        public List<Thing> Corpses = new();
        public List<Thing> ThingsInGroup(ThingRequestGroup group) => Corpses;
    }
    public enum ThingRequestGroup { Pawn, Corpse }
    public class ThingRequest { public static ThingRequest ForGroup(ThingRequestGroup group) => new(); }
    public static class ThingOwnerUtility {
        public static void GetAllThingsRecursively(Map m, ThingRequest req, List<Pawn> list, bool allowUnreal) => list.AddRange(m.Nested);
    }
    public class Find {
        public static Map CurrentMap = new();
        public static List<Map> Maps = new() {CurrentMap};
        public static Find WorldObjects = new(), WorldPawns = new();
        public List<Caravan> Caravans = new();
        public List<Pawn> AllPawnsAliveOrDead = new();
    }
}
namespace RimAgent.Domain {
    public static class IdentityCases {
        record Record(string PawnThingId, string Speaker, string AgentId);
        static Pawn Speaker(Record rec) => __HISTORY__;
        static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
        public static void Run() {
            var a = new Pawn("Human1", "one") { Spawned=true, MapHeld=Find.CurrentMap };
            Find.CurrentMap.AllPawns.Add(a);
            var profile = new AgentProfile { FallbackName="one" };
            Check(!PawnResolver.Resolve(profile).Bound && !PawnResolver.Resolve(profile).Found, "name-only profile took control");
            Check(PawnResolver.FindByIdOrName("one")==a && PawnResolver.FindByIdOrName("Full one")==a, "unique manual name");
            Check(PawnResolver.FindById("one")==null, "stored IDs matched a label");
            profile.PawnThingId = "Gone";
            Check(PawnResolver.Resolve(profile).Bound && !PawnResolver.Resolve(profile).Found, "missing ID fell through to label");
            var remote = new Map();
            Find.Maps.Add(remote);
            var b = new Pawn("Human2","one") { Spawned=true, MapHeld=remote };
            remote.AllPawns.Add(b);
            bool ambiguous = false;
            try { PawnResolver.FindByIdOrName("one"); } catch (InvalidOperationException) { ambiguous = true; }
            Check(ambiguous && PawnResolver.FindByIdOrName("Human1")==a, "ambiguous manual name or exact ID");
            profile.PawnThingId = b.ThingID;
            Check(PawnResolver.Resolve(profile).Location=="other_map", "second map");
            Check(Speaker(new Record(a.ThingID,"one","agent"))==a, "history followed new binding");
            Check(Speaker(new Record(null,"one","agent"))==null, "unverified speaker linked to a namesake");
            b.LabelShort="new";
            Check(PawnResolver.Resolve(profile).Pawn==b && PawnResolver.FindByIdOrName("new")==b, "renamed pawn");
            var carried = new Pawn("Human3","nested") { MapHeld=remote, ParentHolder=new Thing { LabelShort="holder" } };
            remote.Nested.Add(carried);
            var dead = new Pawn("Human4","dead") { Dead=true };
            remote.Corpses.Add(new Corpse { InnerPawn=dead, Spawned=true });
            Find.WorldObjects.Caravans.Add(new Caravan { PawnsListForReading={new Pawn("Human5","nomad")} });
            Find.WorldPawns.AllPawnsAliveOrDead.Add(new Pawn("Human6","world"));
            foreach (var (id,location) in new[] { ("Human3","in_container"), ("Human4","corpse_on_map"),
                ("Human5","in_caravan"), ("Human6","world_pawn") }) {
                profile.PawnThingId=id;
                Check(PawnResolver.Resolve(profile).Location==location, "lost " + location);
            }
        }
    }
}
'@
Add-Type -TypeDefinition ($resolver + [Environment]::NewLine + $fixtures.Replace('__HISTORY__', $history.Groups[1].Value))
[RimAgent.Domain.IdentityCases]::Run()
Write-Output '[PASS] Persisted pawn IDs, manual names, historical speakers, holders, corpses and off-map pawns'
