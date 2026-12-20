using System.Linq;
using System;
using System.Collections.Generic;
using System.Text.Json;
using RimAgent.Core;
using RimAgent.Domain;
using RimWorld;
using Verse;

namespace RimAgent.Perception
{
    internal static class ColonyQuery
    {
        // A manhunter may have no faction. A prisoner can belong to a hostile
        // faction without being an active enemy of the colony.
        internal static bool IsHostilePawn(Pawn p) =>
            p != null && !p.Dead && !p.IsPrisonerOfColony && p.Faction != Faction.OfPlayer &&
            (p.Faction == null || p.Faction.HostileTo(Faction.OfPlayer)) && p.HostileTo(Faction.OfPlayer);

        internal static Map ResolveMap(int? id, Map bound)
        {
            if (!id.HasValue) return bound ?? Find.CurrentMap;
            return Find.Maps.FirstOrDefault(m => m.uniqueID == id.Value);
        }

        public static object BuildColonyOverview(ColonySession session, string agentId = "default", int? mapId = null)
        {
            AgentClient client = session.Agents.Get(agentId);
            PawnHandle handle = client != null ? client.ResolvePawn() : null;
            Map map = ResolveMap(mapId, handle?.MapHeld);
            var resourceDetails = new List<object>();

            var resCounts = new Dictionary<string, int>();
            if (map != null && map.resourceCounter != null)
            {
                var list = new List<KeyValuePair<ThingDef, int>>(map.resourceCounter.AllCountedAmounts);
                list.Sort((a, b) => b.Value.CompareTo(a.Value));
                foreach (var kvp in list)
                {
                    if (kvp.Value <= 0) continue;
                    string key = kvp.Key.label ?? kvp.Key.defName;
                    resCounts[resCounts.ContainsKey(key) ? kvp.Key.defName : key] = kvp.Value;
                    resourceDetails.Add(new { def = kvp.Key.defName, label = key, count = kvp.Value });
                }
            }

            int bpCount = 0, frameCount = 0, threatCount = 0;
            if (map != null)
            {
                foreach (Thing t in map.listerThings.ThingsInGroup(ThingRequestGroup.Blueprint))
                    if (t != null && !t.Destroyed && t.Spawned && t.Faction == Faction.OfPlayer) bpCount++;
                foreach (Thing t in map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingFrame))
                    if (t != null && !t.Destroyed && t.Spawned && t.Faction == Faction.OfPlayer) frameCount++;
                foreach (Pawn p in map.mapPawns.AllPawnsSpawned)
                    if (IsHostilePawn(p) && !p.Downed) threatCount++;
            }

            IntVec3 baseCenter = map != null ? ComputeBaseCenter(map) : IntVec3.Invalid;
            int hour = 0;
            try { if (map != null) hour = GenLocalDate.HourOfDay(map); } catch { }

            var agentsSummary = new List<object>();
            foreach (AgentClient ac in session.Agents.ListAll())
            {
                PawnHandle h = ac.ResolvePawn();
                AgentCharacterDef charDef = CharacterModRegistry.FindByPawn(h.Pawn);
                agentsSummary.Add(new
                {
                    agentId = ac.AgentId,
                    displayName = ac.Profile.DisplayName,
                    chatColor = ac.Profile.ChatColor,
                    characterId = charDef?.characterId ?? "",
                    preferredRace = charDef?.raceDefName ?? "",
                    hasSystemPrompt = PawnPersona.HasPrompt(h.Pawn, charDef),
                    online = ac.IsOnline,
                    bound = h.Bound,
                    found = h.Found,
                    pawnThingId = ac.Profile.PawnThingId,
                    pawnName = h.Pawn != null ? h.Pawn.LabelShort : ac.Profile.FallbackName,
                    lifecycle = h.Lifecycle,
                    location = h.Location,
                    holder = h.Holder,
                    canActOnMap = h.CanActOnMap,
                });
            }

            var characterMods = new List<object>();
            foreach (AgentCharacterDef cd in CharacterModRegistry.All)
                characterMods.Add(CharacterModRegistry.SerializeDef(cd, includePrompt: false));

            return new
            {
                colonyId = session.ColonyId,
                colonyName = session.ColonyName,
                tick = Find.TickManager != null ? Find.TickManager.TicksGame : 0,
                day = GenDate.DaysPassed,
                hour,
                speed = Find.TickManager != null ? Find.TickManager.CurTimeSpeed.ToString() : "Paused",
                paused = Find.TickManager != null && Find.TickManager.Paused,
                weather = (map != null && map.weatherManager.curWeather != null) ? map.weatherManager.curWeather.label : "?",
                mapId = map != null ? map.uniqueID : -1,
                mapSize = map != null ? new { x = map.Size.x, z = map.Size.z } : null,
                baseCenter = baseCenter.IsValid ? new { x = baseCenter.x, z = baseCenter.z } : null,
                threatCount,
                construction = new { blueprints = bpCount, frames = frameCount },
                resources = resCounts, resourceDetails,
                maps = Find.Maps.Select(m => new { mapId = m.uniqueID, playerHome = m.IsPlayerHome, colonists = m.mapPawns.FreeColonistsCount }).ToArray(),
                mapColonistCount = map?.mapPawns.FreeColonistsCount,
                scope = "agents and colonistCount are world-wide. Resources, active hostile pawns, weather and construction refer to mapId.",
                characterMods,
                agents = agentsSummary,
                colonistCount = PawnResolver.ListAllKnownColonists().Count,
            };
        }

        public static List<object> ListColonists(ColonySession session, bool includeDetails = false)
        {
            var result = new List<object>();
            var bindings = session.Agents.ListAll().Where(ac => !string.IsNullOrWhiteSpace(ac.Profile.PawnThingId))
                .ToLookup(ac => ac.Profile.PawnThingId, ac => ac.AgentId, StringComparer.Ordinal);

            foreach (Pawn p in PawnResolver.ListAllKnownColonists())
            {
                if (p == null) continue;
                var ids = bindings[p.ThingID].ToArray();
                result.Add(SerializePawn(p, ids.Length == 1 ? ids[0] : null, includeDetails, ids));
            }
            return result;
        }

        public static object GetAgentPawnDetail(ColonySession session, string agentId)
        {
            AgentClient client = session.Agents.Get(agentId);
            if (client == null)
            {
                return new
                {
                    agentId,
                    bound = false,
                    found = false,
                    characterId = "",
                    systemPrompt = "",
                    message = "agent not registered",
                };
            }

            PawnHandle h = client.ResolvePawn();
            AgentCharacterDef charDef = CharacterModRegistry.FindByPawn(h.Pawn);

            return new
            {
                agentId = client.AgentId,
                displayName = client.Profile.DisplayName,
                chatColor = client.Profile.ChatColor,
                characterId = charDef?.characterId ?? "",
                preferredRace = charDef?.raceDefName ?? "",
                systemPrompt = PawnPersona.Read(h.Pawn),
                bound = h.Bound,
                found = h.Found,
                lifecycle = h.Lifecycle,
                location = h.Location,
                holder = h.Holder,
                canActOnMap = h.CanActOnMap,
                cannotActReason = h.CanActOnMap ? null : h.CannotActReason(),
                mapId = h.MapHeld != null ? h.MapHeld.uniqueID : -1,
                pawn = h.Pawn != null ? SerializePawn(h.Pawn, client.AgentId, true) : null,
            };
        }

        public static object SerializePawn(Pawn p, string boundAgentId, bool detailed, string[] boundAgentIds = null)
        {
            var profile = new AgentProfile { PawnThingId = p.ThingID, FallbackName = p.LabelShort };
            PawnHandle h = PawnResolver.Resolve(profile);

            float? mood = (p.needs != null && p.needs.mood != null) ? (float?)Math.Round(p.needs.mood.CurLevelPercentage, 3) : null;
            float? food = (p.needs != null && p.needs.food != null) ? (float?)Math.Round(p.needs.food.CurLevelPercentage, 3) : null;
            float? rest = (p.needs != null && p.needs.rest != null) ? (float?)Math.Round(p.needs.rest.CurLevelPercentage, 3) : null;
            float? hp = (p.health != null && p.health.summaryHealth != null) ? (float?)Math.Round(p.health.summaryHealth.SummaryHealthPercent, 3) : null;
            string job = (p.jobs != null && p.jobs.curJob != null && p.jobs.curJob.def != null) ? p.jobs.curJob.def.defName : "";
            string carrying = (p.carryTracker != null && p.carryTracker.CarriedThing != null) ? p.carryTracker.CarriedThing.LabelShort : "";

            Dictionary<string, int> skills = null;
            Dictionary<string, int> workPrios = null;
            List<string> wearing = null;
            List<object> inventory = null;
            List<object> traits = null;
            object stats = null;

            if (detailed)
            {
                stats = new
                {
                    healthScale = p.HealthScale,
                    moveSpeed = p.GetStatValue(StatDefOf.MoveSpeed),
                    workSpeed = p.GetStatValue(StatDefOf.WorkSpeedGlobal),
                    carryingCapacity = p.GetStatValue(StatDefOf.CarryingCapacity),
                    researchSpeed = StatDefOf.ResearchSpeed.Worker.IsDisabledFor(p)
                        ? (float?)null : p.GetStatValue(StatDefOf.ResearchSpeed),
                    learningSpeed = p.GetStatValue(StatDefOf.GlobalLearningFactor),
                    incomingDamageFactor = p.GetStatValue(StatDefOf.IncomingDamageFactor),
                    meleeDamageFactor = p.GetStatValue(StatDefOf.MeleeDamageFactor),
                    meleeCooldownFactor = p.GetStatValue(StatDefOf.MeleeCooldownFactor),
                    rangedCooldownFactor = p.GetStatValue(StatDefOf.RangedCooldownFactor),
                    aimingDelayFactor = p.GetStatValue(StatDefOf.AimingDelayFactor),
                    healingFactor = p.GetStatValue(StatDefOf.InjuryHealingFactor),
                    immunityGainSpeed = p.GetStatValue(StatDefOf.ImmunityGainSpeed),
                };
                traits = new List<object>();
                if (p.story?.traits?.allTraits != null)
                {
                    foreach (Trait tr in p.story.traits.allTraits)
                    {
                        if (tr?.def == null) continue;
                        traits.Add(new { def = tr.def.defName, degree = tr.Degree, label = tr.LabelCap });
                    }
                }
                skills = new Dictionary<string, int>();
                if (p.skills != null && p.skills.skills != null)
                {
                    foreach (SkillRecord sr in p.skills.skills)
                        if (sr != null && sr.def != null) skills[sr.def.defName] = sr.Level;
                }
                workPrios = new Dictionary<string, int>();
                if (p.workSettings != null && p.workSettings.EverWork)
                {
                    foreach (WorkTypeDef wt in DefDatabase<WorkTypeDef>.AllDefsListForReading)
                    {
                        int prio = p.workSettings.GetPriority(wt);
                        workPrios[wt.defName] = prio;
                    }
                }
                wearing = new List<string>();
                if (p.apparel != null && p.apparel.WornApparel != null)
                {
                    foreach (Apparel a in p.apparel.WornApparel)
                        if (a != null) wearing.Add(a.LabelShort);
                }
                inventory = new List<object>();
                if (p.inventory != null && p.inventory.innerContainer != null)
                {
                    foreach (Thing item in p.inventory.innerContainer)
                    {
                        if (item == null) continue;
                        inventory.Add(new { thingId = item.ThingID, def = item.def.defName, label = item.LabelShort, count = item.stackCount });
                    }
                }
            }

            return new
            {
                thingId = p.ThingID,
                thingIdNum = p.thingIDNumber,
                name = p.LabelShort,
                gender = p.gender.ToString(),
                race = p.def != null ? p.def.defName : "?",
                raceLabel = p.def != null ? (p.def.label ?? p.def.defName) : "?",
                lifeExpectancy = p.def?.race != null ? p.def.race.lifeExpectancy : 0f,
                healthScale = p.HealthScale,
                xenotype = (ModsConfig.BiotechActive && p.genes?.Xenotype != null) ? p.genes.Xenotype.label : null,
                xenotypeDef = (ModsConfig.BiotechActive && p.genes?.Xenotype != null) ? p.genes.Xenotype.defName : null,
                boundAgentId, boundAgentIds,
                lifecycle = h.Lifecycle,
                location = h.Location,
                holder = h.Holder,
                spawned = p.Spawned,
                mapId = h.MapHeld != null ? h.MapHeld.uniqueID : -1,
                x = h.Position.IsValid ? h.Position.x : p.PositionHeld.x,
                z = h.Position.IsValid ? h.Position.z : p.PositionHeld.z,
                hp,
                mood,
                food,
                rest,
                equip = (p.equipment != null && p.equipment.Primary != null) ? p.equipment.Primary.LabelShort : "",
                equipId = p.equipment?.Primary?.ThingID,
                wornItems = detailed ? p.apparel?.WornApparel?.Select(a => new { thingId = a.ThingID, def = a.def.defName, label = a.LabelShort }).ToArray() : null,
                job,
                carrying,
                idle = PawnIdleObserver.IsIdle(p),
                downed = p.Downed,
                drafted = p.drafter != null && p.drafter.Drafted,
                mental = p.InMentalState,
                wearing,
                inventory,
                traits,
                skills,
                workPriorities = workPrios,
                stats,
            };
        }

        // Structured map-wide query so AI never has to blindly scan small 2D grids to find ores, power, threats, blueprints, etc.
        public static object ExecuteQuery(ColonySession session, JsonElement body)
        {
            string kind = JsonCodec.GetStr(body, "kind", "").Trim().ToLowerInvariant();
            string agentId = JsonCodec.GetStr(body, "agentId", "default");
            var error = JsonCodec.ValidateFields(body, "mapId limit offset", "includeCells includeFinished includeLocked includeHeld includeDowned diagonal");
            if (error != null) return new { ok = false, error };
            int limit = JsonCodec.GetInt(body, "limit", 40), offset = JsonCodec.GetInt(body, "offset");
            if (limit < 1 || offset < 0) return new { ok = false, error = "limit must be positive and offset nonnegative" };
            Map map = ResolveMap(JsonCodec.GetNullableInt(body, "mapId"), session.Agents.Get(agentId)?.ResolvePawn()?.MapHeld);
            if (map == null) return new { ok = false, error = "map not loaded" };
            string keyword = JsonCodec.GetStr(body, "keyword").Trim();
            bool cells = JsonCodec.GetBool(body, "includeCells");
            string phase = JsonCodec.GetStr(body, "phase").ToLowerInvariant();
            if (phase != "" && phase != "frame" && phase != "blueprint") return new { ok = false, error = "unknown phase" };
            // Collect complete lists before filtering and paging so totals and offsets agree.
            object raw = kind switch
            {
                "deep_ores" => QueryDeepOres(map, cells, JsonCodec.GetBool(body, "diagonal")),
                "power_nets" => QueryPowerNets(map),
                "threats" => QueryThreats(map, JsonCodec.GetBool(body, "includeDowned", true)),
                "animals" => QueryAnimals(map),
                "workbenches" => QueryWorkbenches(map),
                "craftable_weapons" => QueryCraftableWeapons(map),
                "blueprints" => QueryBlueprints(map, phase),
                "zones" => QueryZones(map, cells),
                "items" => QueryItems(map, JsonCodec.GetBool(body, "includeHeld")),
                "research" => QueryResearch(JsonCodec.GetBool(body, "includeLocked"), JsonCodec.GetBool(body, "includeFinished")),
                _ => null
            };
            if (raw == null) return new { ok = false, error = "unknown query kind: " + kind };
            var output = new Dictionary<string, object> { ["mapId"] = map.uniqueID, ["offset"] = offset, ["limit"] = limit };
            bool more = false;
            var totals = new Dictionary<string, int>();
            foreach (var field in raw.GetType().GetProperties())
            {
                object value = field.GetValue(raw);
                if (!(value is List<object> list)) { output[field.Name] = value; continue; }
                if (keyword.Length > 0)
                    list = list.Where(entry => Matches(JsonSerializer.SerializeToElement(entry, JsonCodec.Options), keyword)).ToList();
                var page = list.Skip(offset).Take(limit).ToList();
                output[field.Name] = page;
                if (totals.Count == 0)
                {
                    output["total"] = list.Count;
                    output["count"] = page.Count;
                    if (kind == "research") output["availableCount"] = list.Count;
                }
                totals[field.Name] = list.Count;
                more |= list.Count - offset > page.Count;
            }
            output["totals"] = totals;
            output["hasMore"] = more;
            return output;
        }

        private static bool Matches(JsonElement node, string keyword)
        {
            if (node.ValueKind == JsonValueKind.Array) return node.EnumerateArray().Any(v => Matches(v, keyword));
            if (node.ValueKind == JsonValueKind.Object) return node.EnumerateObject().Any(p => Matches(p.Value, keyword));
            return node.ToString().IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static object QueryDeepOres(Map map, bool includeCells, bool diagonal)
        {
            var visited = new bool[map.Size.x, map.Size.z];
            var veins = new List<object>();

            for (int x = 0; x < map.Size.x; x++)
            {
                for (int z = 0; z < map.Size.z; z++)
                {
                    if (visited[x, z]) continue;
                    IntVec3 start = new IntVec3(x, 0, z);
                    ThingDef def = map.deepResourceGrid.ThingDefAt(start);
                    if (def == null) continue;
                    int cnt = map.deepResourceGrid.CountAt(start);
                    if (cnt <= 0) continue;

                    // Flood fill contiguous vein of same ThingDef
                    var q = new Queue<IntVec3>();
                    q.Enqueue(start);
                    visited[x, z] = true;
                    long sx = 0, sz = 0;
                    int cells = 0, totalCount = 0;
                    var samples = new List<object>();

                    while (q.Count > 0)
                    {
                        IntVec3 cur = q.Dequeue();
                        int cVal = map.deepResourceGrid.CountAt(cur);
                        sx += cur.x;
                        sz += cur.z;
                        cells++;
                        totalCount += cVal;
                        if (includeCells || samples.Count < 4) samples.Add(new { x = cur.x, z = cur.z, count = cVal });

                        foreach (IntVec3 delta in diagonal ? GenAdj.AdjacentCells : GenAdj.CardinalDirections)
                        {
                            IntVec3 adj = cur + delta;
                            if (!adj.InBounds(map) || visited[adj.x, adj.z]) continue;
                            if (map.deepResourceGrid.ThingDefAt(adj) == def && map.deepResourceGrid.CountAt(adj) > 0)
                            {
                                visited[adj.x, adj.z] = true;
                                q.Enqueue(adj);
                            }
                        }
                    }

                    veins.Add(new
                    {
                        def = def.defName,
                        label = def.label ?? def.defName,
                        cells,
                        totalAmount = totalCount,
                        centerX = (int)(sx / cells),
                        centerZ = (int)(sz / cells),
                        sampleCells = samples, complete = samples.Count == cells, diagonal,
                    });
                }
            }

            return new { ok = true, kind = "deep_ores", veins };
        }

        private static object QueryPowerNets(Map map)
        {
            var nets = new List<object>();
            var unpowered = new List<object>();

            if (map.powerNetManager != null)
            {
                int idx = 0;
                foreach (PowerNet net in map.powerNetManager.AllNetsListForReading)
                {
                    if (net == null) continue;
                    idx++;
                    float? gainWatts = null, stored = null;
                    int generators = 0, consumers = 0;
                    try { gainWatts = (float)Math.Round(net.CurrentEnergyGainRate() / CompPower.WattsToWattDaysPerTick, 1); } catch { }
                    try { stored = (float)Math.Round(net.CurrentStoredEnergy(), 1); } catch { }

                    if (net.powerComps != null)
                    {
                        foreach (CompPowerTrader cpt in net.powerComps)
                        {
                            if (cpt == null) continue;
                            if (cpt.PowerOutput > 0f) generators++;
                            else if (cpt.PowerOutput < 0f) consumers++;
                        }
                    }

                    nets.Add(new
                    {
                        netIndex = idx,
                        hasPowerSource = net.HasActivePowerSource,
                        netWatts = gainWatts,
                        storedWd = stored,
                        batteries = net.batteryComps != null ? net.batteryComps.Count : 0,
                        generators,
                        consumers,
                        devices = net.powerComps?.Where(c => c?.parent != null).Select(c => new { thingId = c.parent.ThingID, def = c.parent.def.defName, watts = c.PowerOutput, on = c.PowerOn }).ToArray(),
                        transmitters = net.transmitters != null ? net.transmitters.Count : 0,
                    });
                }
            }

            foreach (Thing t in map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingArtificial))
            {
                if (t == null || !t.Spawned || t.Faction != Faction.OfPlayer) continue;
                CompPowerTrader cpt = t.TryGetComp<CompPowerTrader>();
                if (cpt != null && (!cpt.PowerOn || cpt.PowerNet == null))
                {
                    unpowered.Add(new
                    {
                        thingId = t.ThingID,
                        def = t.def.defName,
                        label = t.LabelShort,
                        x = t.Position.x,
                        z = t.Position.z,
                        hasNet = cpt.PowerNet != null,
                        on = cpt.PowerOn, consumption = cpt.Props?.PowerConsumption,
                    });
                }
            }

            return new { ok = true, kind = "power_nets", nets, unpoweredBuildings = unpowered };
        }

        private static object QueryThreats(Map map, bool includeDowned)
        {
            var items = new List<object>();
            foreach (Pawn p in map.mapPawns.AllPawnsSpawned)
            {
                if (!IsHostilePawn(p) || (!includeDowned && p.Downed)) continue;
                items.Add(new
                {
                    thingId = p.ThingID,
                    name = p.LabelShort,
                    kind = p.kindDef != null ? p.kindDef.defName : "?",
                    faction = p.Faction?.Name ?? "",
                    x = p.Position.x,
                    z = p.Position.z,
                    downed = p.Downed,
                    hp = (p.health != null && p.health.summaryHealth != null) ? Math.Round(p.health.summaryHealth.SummaryHealthPercent, 2) : 1.0,
                    weapon = (p.equipment != null && p.equipment.Primary != null) ? p.equipment.Primary.LabelShort : "",
                });
            }
            return new { ok = true, kind = "threats", includeDowned, scope = "spawned hostile pawns. Alerts count only standing pawns", threats = items };
        }

        private static object QueryAnimals(Map map)
        {
            var items = new List<object>();
            foreach (Pawn p in map.mapPawns.AllPawnsSpawned)
            {
                if (p == null || p.Dead || p.RaceProps == null || !p.RaceProps.Animal) continue;
                items.Add(new
                {
                    thingId = p.ThingID,
                    name = p.LabelShort,
                    def = p.def.defName,
                    tamed = p.Faction == Faction.OfPlayer,
                    manhunter = p.MentalState is Verse.AI.MentalState_Manhunter,
                    x = p.Position.x,
                    z = p.Position.z,
                });
            }
            return new { ok = true, kind = "animals", scope = "living spawned animals on mapId", animals = items };
        }

        private static object QueryWorkbenches(Map map)
        {
            var benches = new List<object>();
            foreach (Thing t in map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingArtificial))
            {
                Building_WorkTable wt = t as Building_WorkTable;
                if (wt == null || wt.Destroyed || !wt.Spawned || wt.Faction != Faction.OfPlayer) continue;
                var bills = new List<object>();
                if (wt.BillStack != null)
                {
                    for (int i = 0; i < wt.BillStack.Bills.Count; i++)
                    {
                        Bill b = wt.BillStack.Bills[i];
                        if (b == null || b.recipe == null) continue;
                        Bill_Production bp = b as Bill_Production;
                        bills.Add(new
                        {
                            index = i, billId = b.GetUniqueLoadID(), repeatMode = bp?.repeatMode?.defName,
                            recipe = b.recipe.defName,
                            label = b.LabelCap,
                            suspended = b.suspended,
                            repeatCount = bp != null ? (int?)bp.repeatCount : null,
                        });
                    }
                }
                benches.Add(new
                {
                    thingId = wt.ThingID,
                    thingIdNum = wt.thingIDNumber,
                    def = wt.def.defName,
                    label = wt.LabelShort,
                    x = wt.Position.x,
                    z = wt.Position.z,
                    usable = wt.CurrentlyUsableForBills(),
                    bills,
                });
            }
            return new { ok = true, kind = "workbenches", workbenches = benches };
        }

        private static object QueryCraftableWeapons(Map map)
        {
            var builtBenches = new HashSet<ThingDef>();
            foreach (Thing t in map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingArtificial))
            {
                Building_WorkTable wt = t as Building_WorkTable;
                if (wt != null && !wt.Destroyed && wt.Spawned && wt.Faction == Faction.OfPlayer)
                    builtBenches.Add(wt.def);
            }

            var recipes = new List<object>();
            foreach (RecipeDef r in DefDatabase<RecipeDef>.AllDefsListForReading)
            {
                if (r == null || r.ProducedThingDef == null || !r.ProducedThingDef.IsWeapon || !r.AvailableNow) continue;

                var benches = r.AllRecipeUsers.Where(u => u != null).Distinct()
                    .Select(u => new { def = u.defName, label = u.label ?? u.defName, built = builtBenches.Contains(u) }).ToArray();
                recipes.Add(new
                {
                    recipe = r.defName,
                    product = r.ProducedThingDef.label ?? r.ProducedThingDef.defName,
                    productDef = r.ProducedThingDef.defName,
                    benches, hasBench = benches.Any(b => b.built),
                });
            }
            return new { ok = true, kind = "craftable_weapons", recipes };
        }

        private static object QueryBlueprints(Map map, string phase)
        {
            var items = new List<object>();
            void Collect(ThingRequestGroup grp, string category)
            {
                if (phase.Length > 0 && phase != category) return;
                foreach (Thing t in map.listerThings.ThingsInGroup(grp))
                {
                    if (t == null || t.Destroyed || !t.Spawned || t.Faction != Faction.OfPlayer) continue;
                    var missing = new List<string>();
                    if (t is IConstructible con)
                    {
                        try
                        {
                            foreach (ThingDefCountClass cost in con.TotalMaterialCost())
                            {
                                int needed = con.ThingCountNeeded(cost.thingDef);
                                if (needed > 0) missing.Add((cost.thingDef.label ?? cost.thingDef.defName) + " x" + needed);
                            }
                        }
                        catch { }
                    }
                    items.Add(new
                    {
                        thingId = t.ThingID,
                        category,
                        label = t.LabelShort,
                        x = t.Position.x,
                        z = t.Position.z,
                        missingMaterials = missing,
                    });
                }
            }
            Collect(ThingRequestGroup.BuildingFrame, "frame");
            Collect(ThingRequestGroup.Blueprint, "blueprint");
            return new { ok = true, kind = "blueprints", blueprints = items };
        }

        private static object QueryZones(Map map, bool includeCells)
        {
            var zones = new List<object>();
            if (map.zoneManager != null)
            {
                foreach (Zone z in map.zoneManager.AllZones)
                {
                    if (z == null || z.Cells == null || z.Cells.Count == 0) continue;
                    int minX = int.MaxValue, maxX = int.MinValue, minZ = int.MaxValue, maxZ = int.MinValue;
                    foreach (IntVec3 c in z.Cells)
                    {
                        if (c.x < minX) minX = c.x;
                        if (c.x > maxX) maxX = c.x;
                        if (c.z < minZ) minZ = c.z;
                        if (c.z > maxZ) maxZ = c.z;
                    }
                    string plantDef = (z is Zone_Growing zg && zg.GetPlantDefToGrow() != null) ? (zg.GetPlantDefToGrow().label ?? zg.GetPlantDefToGrow().defName) : null;
                    zones.Add(new
                    {
                        zoneId = z.ID,
                        coordinates = includeCells ? z.Cells.Select(c => new { x = c.x, z = c.z }).ToArray() : null,
                        label = z.label,
                        type = z.GetType().Name,
                        cells = z.Cells.Count,
                        plant = plantDef,
                        bounds = new { minX, minZ, maxX, maxZ },
                    });
                }
            }
            return new { ok = true, kind = "zones", zones };
        }

        private static object QueryItems(Map map, bool includeHeld)
        {
            var items = new List<object>();
            foreach (Thing t in map.listerThings.ThingsInGroup(ThingRequestGroup.HaulableEver))
            {
                if (t == null || t.Destroyed || !t.Spawned) continue;
                items.Add(new
                {
                    thingId = t.ThingID,
                    def = t.def.defName,
                    label = t.LabelShort,
                    count = t.stackCount,
                    isWeapon = t.def.IsWeapon && t.TryGetComp<CompEquippable>() != null,
                    forbidden = t.IsForbidden(Faction.OfPlayer),
                    x = t.Position.x,
                    z = t.Position.z,
                });
            }
            if (includeHeld)
                foreach (Pawn p in map.mapPawns.AllPawnsSpawned)
                {
                    void Held(Thing t, string slot)
                    {
                        if (t != null) items.Add(new { thingId = t.ThingID, def = t.def.defName, label = t.LabelShort, count = t.stackCount, holderId = p.ThingID, slot });
                    }
                    if (p.inventory != null) foreach (Thing t in p.inventory.innerContainer) Held(t, "inventory");
                    if (p.apparel != null) foreach (Thing t in p.apparel.WornApparel) Held(t, "apparel");
                    Held(p.equipment?.Primary, "primary");
                    Held(p.carryTracker?.CarriedThing, "carried");
                }
            return new { ok = true, kind = "items", scope = includeHeld ? "spawned haulables plus spawned pawn inventory, apparel, primary and carried items" : "spawned haulables", items };
        }

        private static object QueryResearch(bool includeLocked, bool includeFinished)
        {
            ResearchProjectDef cur = Find.ResearchManager != null ? Find.ResearchManager.GetProject() : null;
            var available = new List<object>();
            foreach (ResearchProjectDef rp in DefDatabase<ResearchProjectDef>.AllDefsListForReading)
            {
                if (rp == null || (rp.IsFinished ? !includeFinished : (!rp.CanStartNow && !includeLocked))) continue;
                available.Add(new
                {
                    def = rp.defName,
                    label = rp.label ?? rp.defName,
                    cost = rp.baseCost,
                    finished = rp.IsFinished, canStart = rp.CanStartNow,
                    prerequisites = rp.prerequisites?.Select(r => r.defName).ToArray(),
                    progress = Find.ResearchManager != null ? Math.Round(Find.ResearchManager.GetProgress(rp), 1) : 0.0,
                });
            }
            return new
            {
                ok = true,
                kind = "research",
                current = cur != null ? new
                {
                    def = cur.defName,
                    label = cur.label ?? cur.defName,
                    cost = cur.baseCost,
                    progress = Math.Round(Find.ResearchManager.GetProgress(cur), 1),
                } : null,
                available,
            };
        }

        public static IntVec3 ComputeBaseCenter(Map map)
        {
            long sx = 0, sz = 0;
            int n = 0;
            foreach (Thing t in map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingArtificial))
            {
                if (t == null || !t.Spawned || t.Faction != Faction.OfPlayer) continue;
                if (t is Building_Bed || t is Building_WorkTable)
                {
                    sx += t.Position.x;
                    sz += t.Position.z;
                    n++;
                }
            }
            if (n > 0) return new IntVec3((int)(sx / n), 0, (int)(sz / n));
            if (map.mapPawns != null && map.mapPawns.FreeColonistsCount > 0)
                return map.mapPawns.FreeColonists[0].Position;
            return map.Center;
        }
    }
}
