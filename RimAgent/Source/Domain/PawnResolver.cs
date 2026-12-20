using System;
using System.Collections.Generic;
using RimAgent.Core;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace RimAgent.Domain
{
    public sealed class PawnHandle
    {
        public bool Bound { get; set; }
        public bool Found { get; set; }
        public Pawn Pawn { get; set; }
        public Corpse Corpse { get; set; }
        public Map MapHeld { get; set; }
        public string Lifecycle { get; set; } = "missing";   // alive | dead | missing
        public string Location { get; set; } = "gone";       // on_map | in_container | other_map | in_caravan | world_pawn | corpse_on_map | gone
        public string Holder { get; set; }
        public IntVec3 Position { get; set; } = IntVec3.Invalid;

        public bool CanActOnMap => Found && Pawn != null && Lifecycle == "alive" && Pawn.Spawned && MapHeld != null && !Pawn.Downed && !Pawn.InMentalState;

        public string CannotActReason()
        {
            if (!Bound) return "no pawn bound to this agent";
            if (!Found || Pawn == null) return "bound pawn not found in current world";
            if (Lifecycle == "dead") return Pawn.LabelShort + " is dead (" + Location + ")";
            if (Location == "in_container") return Pawn.LabelShort + " is inside container: " + (Holder ?? "unknown");
            if (Location == "in_caravan") return Pawn.LabelShort + " is traveling in a world caravan";
            if (Location == "world_pawn") return Pawn.LabelShort + " is off-map (world pawn)";
            if (MapHeld == null) return Pawn.LabelShort + " has no active map";
            if (!Pawn.Spawned) return Pawn.LabelShort + " is not spawned on map";
            if (Pawn.Downed) return Pawn.LabelShort + " is downed";
            if (Pawn.InMentalState) return Pawn.LabelShort + " is in a mental break";
            return "";
        }
    }

    internal static class PawnResolver
    {
        // Resolves a bound pawn across ALL maps, containers, corpses, caravans, and world pawns.
        // Binding identity is completely decoupled from pawn alive/dead/spawned state.
        public static PawnHandle Resolve(AgentProfile profile)
        {
            var handle = new PawnHandle
            {
                Bound = !string.IsNullOrWhiteSpace(profile?.PawnThingId),
            };
            if (!handle.Bound) return handle;

            // A persisted id is authoritative. Never transfer control to a namesake on death or departure.
            Pawn foundPawn = FindById(profile.PawnThingId,
                out Corpse foundCorpse, out Map corpseMap, out Caravan caravan);
            if (!IsPlayerColonist(foundPawn))
            {
                handle.Found = false;
                handle.Lifecycle = "missing";
                handle.Location = "gone";
                return handle;
            }

            handle.Found = true;
            handle.Pawn = foundPawn;
            handle.Corpse = foundCorpse;
            handle.Lifecycle = foundPawn.Dead ? "dead" : "alive";

            if (foundPawn.Dead)
            {
                if (foundCorpse != null && corpseMap != null)
                {
                    handle.MapHeld = corpseMap;
                    handle.Position = foundCorpse.PositionHeld;
                    handle.Location = foundCorpse.Spawned ? "corpse_on_map" : "in_container";
                    if (!foundCorpse.Spawned && foundCorpse.ParentHolder != null)
                        handle.Holder = DescribeHolder(foundCorpse.ParentHolder);
                }
                else
                {
                    handle.Location = "gone";
                }
                return handle;
            }

            if (caravan != null)
            {
                handle.Location = "in_caravan";
                handle.Holder = caravan.LabelCap;
                return handle;
            }

            Map heldMap = foundPawn.MapHeld;
            if (heldMap != null)
            {
                handle.MapHeld = heldMap;
                handle.Position = foundPawn.PositionHeld;
                if (foundPawn.Spawned)
                {
                    handle.Location = (heldMap == Find.CurrentMap) ? "on_map" : "other_map";
                }
                else
                {
                    handle.Location = "in_container";
                    handle.Holder = DescribeHolder(foundPawn.ParentHolder);
                }
                return handle;
            }

            handle.Location = "world_pawn";
            if (foundPawn.ParentHolder != null)
                handle.Holder = DescribeHolder(foundPawn.ParentHolder);
            return handle;
        }

        public static bool IsPlayerColonist(Pawn pawn) =>
            pawn?.Faction != null && pawn.Faction == Faction.OfPlayer && pawn.RaceProps?.Humanlike == true;

        // Only explicit bind requests may use names. Stored references always use ThingID.
        public static Pawn FindByIdOrName(string idOrName)
        {
            string token = idOrName?.Trim();
            Pawn byId = FindById(token);
            if (byId != null || string.IsNullOrEmpty(token)) return byId;
            Pawn match = null;
            foreach (Pawn pawn in ListAllKnownColonists())
            {
                if (!string.Equals(pawn.LabelShort, token, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(pawn.Name?.ToStringFull, token, StringComparison.OrdinalIgnoreCase)) continue;
                if (match != null) throw new InvalidOperationException("ambiguous pawn name, use thingId");
                match = pawn;
            }
            return match;
        }

        public static Pawn FindPlayerColonistByRace(string raceDefName)
        {
            if (string.IsNullOrWhiteSpace(raceDefName)) return null;
            Pawn match = null;
            foreach (Pawn pawn in ListAllKnownColonists())
            {
                if (!string.Equals(pawn.def?.defName, raceDefName, StringComparison.OrdinalIgnoreCase)) continue;
                if (match != null) return null;
                match = pawn;
            }
            return match;
        }

        public static List<Pawn> ListAllKnownColonists()
        {
            var list = new List<Pawn>();
            var seen = new HashSet<string>();

            if (Find.Maps != null)
            {
                foreach (Map m in Find.Maps)
                {
                    if (m == null || m.mapPawns == null) continue;
                    foreach (Pawn p in m.mapPawns.FreeColonists)
                    {
                        if (p != null && seen.Add(p.ThingID)) list.Add(p);
                    }
                    // Also include dead colonist corpses on map
                    var nested = new List<Pawn>();
                    ThingOwnerUtility.GetAllThingsRecursively(m, ThingRequest.ForGroup(ThingRequestGroup.Pawn), nested, allowUnreal: true);
                    foreach (Pawn p in nested)
                        if (IsPlayerColonist(p) && seen.Add(p.ThingID)) list.Add(p);
                    foreach (Thing t in m.listerThings.ThingsInGroup(ThingRequestGroup.Corpse))
                    {
                        Corpse c = t as Corpse;
                        if (IsPlayerColonist(c?.InnerPawn) && seen.Add(c.InnerPawn.ThingID))
                            list.Add(c.InnerPawn);
                    }
                }
            }

            if (Find.WorldObjects != null && Find.WorldObjects.Caravans != null)
            {
                foreach (Caravan car in Find.WorldObjects.Caravans)
                {
                    if (car == null || car.Faction != Faction.OfPlayer) continue;
                    foreach (Pawn p in car.PawnsListForReading)
                    {
                        if (p != null && p.IsFreeColonist && seen.Add(p.ThingID)) list.Add(p);
                    }
                }
            }

            if (Find.WorldPawns != null)
            {
                foreach (Pawn p in Find.WorldPawns.AllPawnsAliveOrDead)
                {
                    if (p != null && p.Faction == Faction.OfPlayer && p.RaceProps != null && p.RaceProps.Humanlike && seen.Add(p.ThingID))
                        list.Add(p);
                }
            }

            return list;
        }

        public static Pawn FindById(string thingId) => FindById(thingId, out _, out _, out _);

        private static Pawn FindById(string thingId, out Corpse corpse, out Map corpseMap, out Caravan caravan)
        {
            corpse = null;
            corpseMap = null;
            caravan = null;

            if (string.IsNullOrWhiteSpace(thingId)) return null;

            if (Find.Maps != null)
            {
                foreach (Map m in Find.Maps)
                {
                    if (m == null) continue;
                    foreach (Pawn p in m.mapPawns.AllPawns)
                    {
                        if (p != null && string.Equals(p.ThingID, thingId, StringComparison.Ordinal))
                            return p;
                    }
                    try
                    {
                        var nestedPawns = new List<Pawn>();
                        ThingOwnerUtility.GetAllThingsRecursively(m, ThingRequest.ForGroup(ThingRequestGroup.Pawn), nestedPawns, allowUnreal: true);
                        foreach (Pawn p in nestedPawns)
                        {
                            if (p != null && string.Equals(p.ThingID, thingId, StringComparison.Ordinal))
                                return p;
                        }
                    }
                    catch { }
                    foreach (Thing t in m.listerThings.ThingsInGroup(ThingRequestGroup.Corpse))
                    {
                        Corpse c = t as Corpse;
                        if (c != null && c.InnerPawn != null && string.Equals(c.InnerPawn.ThingID, thingId, StringComparison.Ordinal))
                        {
                            corpse = c;
                            corpseMap = m;
                            return c.InnerPawn;
                        }
                    }
                }
            }

            if (Find.WorldObjects != null && Find.WorldObjects.Caravans != null)
            {
                foreach (Caravan car in Find.WorldObjects.Caravans)
                {
                    if (car == null) continue;
                    foreach (Pawn p in car.PawnsListForReading)
                    {
                        if (p != null && string.Equals(p.ThingID, thingId, StringComparison.Ordinal))
                        {
                            caravan = car;
                            return p;
                        }
                    }
                }
            }

            if (Find.WorldPawns != null)
            {
                foreach (Pawn p in Find.WorldPawns.AllPawnsAliveOrDead)
                {
                    if (p != null && string.Equals(p.ThingID, thingId, StringComparison.Ordinal))
                        return p;
                }
            }
            return null;
        }

        private static string DescribeHolder(IThingHolder holder)
        {
            if (holder == null) return "unknown";
            if (holder is Thing t)
                return (t.LabelShort ?? t.def.defName) + " (" + t.def.defName + ")";
            if (holder is ThingComp tc && tc.parent != null)
                return (tc.parent.LabelShort ?? tc.parent.def.defName) + " (" + tc.parent.def.defName + ")";
            if (holder is WorldObject wo)
                return wo.LabelCap + " (" + wo.def.defName + ")";
            return holder.GetType().Name;
        }
    }
}
