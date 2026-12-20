#!/usr/bin/env node
// RimAgent v2 End-to-End Test Suite (runs against live RimWorld -quicktest)

import { spawn } from 'node:child_process'
import { existsSync, readFileSync, writeFileSync } from 'node:fs'
import path from 'node:path'
import { fileURLToPath } from 'node:url'

const __dirname = path.dirname(fileURLToPath(import.meta.url))
const PORT = Number(process.env.RIMAGENT_PORT || 28081)
const BASE = `http://127.0.0.1:${PORT}`

let passed = 0
let failed = 0
const actionResults = new Map()

function assert(cond, msg) {
  if (!cond) throw new Error(`Assertion failed: ${msg}`)
}

async function test(name, fn) {
  const t0 = Date.now()
  try {
    await fn()
    passed++
    console.log(`  [PASS] ${name} (${Date.now() - t0}ms)`)
  } catch (err) {
    failed++
    console.error(`  [FAIL] ${name}: ${err.message}`)
  }
}

async function getJson(path, headers = {}) {
  const res = await fetch(`${BASE}${path}`, { headers, signal: AbortSignal.timeout(10000) })
  const txt = await res.text()
  let data
  try { data = JSON.parse(txt) } catch { throw new Error(`Invalid JSON (${res.status}): ${txt.slice(0, 200)}`) }
  return { status: res.status, data }
}

async function postJson(path, body, headers = {}) {
  const res = await fetch(`${BASE}${path}`, {
    method: 'POST',
    headers: { ...headers, 'Content-Type': 'application/json' },
    body: JSON.stringify(body),
    signal: AbortSignal.timeout(10000),
  })
  const txt = await res.text()
  let data
  try { data = JSON.parse(txt) } catch { throw new Error(`Invalid JSON (${res.status}): ${txt.slice(0, 200)}`) }
  if (path === '/api/v1/actions' && body.action && typeof data?.ok === 'boolean' && !/^unknown action:/.test(data.error || '')) {
    const record = actionResults.get(body.action) || { accepted: 0, rejected: 0 }
    record[data.ok ? 'accepted' : 'rejected']++
    actionResults.set(body.action, record)
  }
  return { status: res.status, data }
}

// A newly arrived pawn can produce a letter before the targeted chat. Drain the
// next batch without sending another player message or accepting an unrelated wake.
async function expectChatWake(wait, agentId, text) {
  const deadline = Date.now() + 9500
  const pending = wait(0)
  await new Promise(r => setTimeout(r, 250))
  const wake = await postJson('/api/v1/player/chat', { room: 'agents', text, mentions: [agentId] })
  assert(wake.data.chat?.targetAgentId === agentId, agentId + ' wake became a broadcast')
  const seen = []
  for (let i = 0; i < 16 && Date.now() < deadline; i++) {
    const rpc = await (i ? wait(i) : pending)
    const batch = JSON.parse(rpc?.result?.content?.[0]?.text || '{}')
    assert(batch.agentId === agentId && Array.isArray(batch.events), agentId + ' invalid event payload')
    if (batch.triggered && batch.events.some(e => e.event === 'player_chat' && e.data?.summary?.includes(text))) return
    seen.push(...batch.events.map(e => e.event))
  }
  assert(false, agentId + ' missed targeted chat, received ' + JSON.stringify(seen))
}

async function waitForInGame(timeoutMs = 150000) {
  const deadline = Date.now() + timeoutMs
  let lastErr = ''
  while (Date.now() < deadline) {
    try {
      const { status, data } = await getJson('/api/v1/health')
      if (status === 200 && data.ok && data.inGame) return data
      lastErr = `http=${status} body=${JSON.stringify(data)}`
    } catch (e) {
      lastErr = e.message
    }
    await new Promise((r) => setTimeout(r, 800))
  }
  throw new Error(`RimWorld did not reach inGame within ${timeoutMs}ms (last: ${lastErr})`)
}

function startSseCollector(agentId, headers = {}) {
  const events = []
  const ac = new AbortController()
  const promise = (async () => {
    try {
      const res = await fetch(`${BASE}/api/v1/events/stream?agentId=${encodeURIComponent(agentId)}`, { headers, signal: ac.signal })
      const reader = res.body.getReader()
      const dec = new TextDecoder()
      let buf = ''
      while (true) {
        const { done, value } = await reader.read()
        if (done) break
        buf += dec.decode(value, { stream: true })
        const frames = buf.split('\n\n')
        buf = frames.pop() || ''
        for (const f of frames) {
          if (!f.trim() || f.startsWith(':')) continue
          let evName = 'message'
          let dataLine = ''
          for (const l of f.split('\n')) {
            if (l.startsWith('event:')) evName = l.slice(6).trim()
            else if (l.startsWith('data:')) dataLine += l.slice(5).trim()
          }
          if (dataLine) {
            try { events.push({ event: evName, data: JSON.parse(dataLine) }) } catch {}
          }
        }
      }
    } catch {}
  })()
  return { events, stop: () => ac.abort(), promise }
}

async function main() {
  console.log(`[E2E] Waiting for RimAgent at ${BASE} ...`)
  const health = await waitForInGame()
  console.log(`[E2E] Connected! colony="${health.colonyName}" (${health.colonyId}) tick=${health.tick} testMode=${health.testMode}`)

  assert(health.testMode === true, 'refusing to run tests on a real colony')
  await test('Loopback clients, same origin, malformed JSON and foreign browser origins', async () => {
    assert((await getJson('/api/v1/health', { Origin: BASE })).status === 200, 'local origin refused')
    for (const endpoint of ['/api/v1/health', '/mcp', '/api/v1/events/stream']) {
      const response = await fetch(BASE + endpoint, {
        headers: { Origin: 'https://foreign.invalid' }, signal: AbortSignal.timeout(3000),
      })
      await response.body?.cancel()
      assert(response.status === 403 && !response.headers.has('access-control-allow-origin'), endpoint + ' accepted foreign origin')
    }
    const bad = await fetch(BASE + '/api/v1/actions', { method: 'POST', body: '{', signal: AbortSignal.timeout(3000) })
    assert(bad.status === 400 && (await bad.json()).ok === false, 'malformed JSON not rejected cleanly')
  })
  await test('Automatic load publishes one session and one targeted dry-run per slot before any player input', async () => {
    const desired = (await getJson('/api/v1/harness/desired')).data
    assert(health.sessionId && desired.sessionId === health.sessionId, 'live session id on health and desired')
    const { events } = (await getJson('/api/v1/memory?limit=100')).data
    const auto = events.filter(e => e.sessionId === health.sessionId && ['colony_loaded','harness_sync'].includes(e.type))
    assert(auto.length === 4 && auto[0].type === 'colony_loaded', 'expected load and three slot wakes ' + JSON.stringify(auto))
    const wakes = auto.slice(1)
    assert(new Set(wakes.map(e => e.data.harnessId)).size === 3 && wakes.every(e =>
      e.type === 'harness_sync' && e.data.automatic && e.targetAgentIds?.length === 1 &&
      e.targetAgentIds[0] === e.data.agentId && e.data.wakeId), 'sync leaked to another slot')
    assert(desired.harnesses.every(h => h.connectionState !== 'connected'), 'process detection cannot mark agents online')
  })

  const sse = startSseCollector('ci-agent')
  await new Promise((r) => setTimeout(r, 400))

  let pawns = []
  let firstPawn = null
  let secondPawn = null
  let roomBounds = null

  await test('GET /api/v1/colony returns overview', async () => {
    const { status, data } = await getJson('/api/v1/colony')
    assert(status === 200 && data.ok, 'colony status ok')
    assert(data.colony.colonyId === health.colonyId, 'colonyId matches')
    assert(data.colony.colonistCount >= 1, 'has colonists')
  })

  await test('GET /api/v1/pawns lists colonists with lifecycle/location/inventory', async () => {
    const { status, data } = await getJson('/api/v1/pawns?detailed=true')
    assert(status === 200 && data.ok, 'pawns ok')
    pawns = data.pawns
    const starters = pawns.filter(p => p.lifecycle === 'alive' && p.location === 'on_map' && p.race === 'Human')
    firstPawn = starters.find((p) => p.workPriorities && p.workPriorities.Construction > 0) || starters[0]
    secondPawn = starters.find((p) => p.thingId !== firstPawn.thingId && !p.boundAgentId)
      || starters.find((p) => p.thingId !== firstPawn.thingId)
    assert(firstPawn.thingId && firstPawn.lifecycle === 'alive' && firstPawn.location === 'on_map', 'first pawn alive on_map')
    assert(Array.isArray(firstPawn.inventory), 'has inventory array')
  })

  await test('POST /api/v1/agents/bind registers custom multi-agent user', async () => {
    const { data } = await postJson('/api/v1/agents/bind', {
      agentId: 'ci-agent',
      pawn: firstPawn.thingId,
      displayName: 'GeminiCI',
      chatColor: '#A78BFA',
    })
    assert(data.ok && data.agent.bound && data.agent.found, 'bound ok')
    assert(data.agent.displayName === 'GeminiCI', 'displayName saved')
    assert(!data.agent.characterId && data.agent.systemPrompt?.trim(), 'ordinary pawn missing RimTalk personality')
  })

  await test('Configurable Pawn Multipliers: dynamic stat/health scaling, switch-away revert & isolation', async () => {
    const approx = (a, b, tol = 0.08) => Math.abs(a - b) <= tol

    const initCfg = await getJson('/api/v1/test/multipliers')
    assert(initCfg.status === 200 && initCfg.data.ok && initCfg.data.multipliers.enabled === true && approx(initCfg.data.multipliers.healthScale, 30, 0.01),
      `default multipliers unexpected: ${JSON.stringify(initCfg.data)}`)

    let boundBase
    try {
      // Capture pure 1x baseline with master switch disabled
      await postJson('/api/v1/test/multipliers', { enabled: false })
      const baseList = (await getJson('/api/v1/pawns?detailed=true')).data.pawns
      boundBase = baseList.find((p) => p.thingId === firstPawn.thingId)
      const unboundBase = baseList.find((p) => p.thingId !== firstPawn.thingId && !p.boundAgentId && p.race === 'Human')
      assert(boundBase?.stats && boundBase.healthScale > 0 && Number.isFinite(boundBase.healthScale), `bound baseline invalid: ${JSON.stringify(boundBase)}`)

      // Apply custom multipliers and verify immediate live scaling on bound pawn only
      const custom = {
        enabled: true,
        healthScale: 5.0,
        workSpeed: 2.5,
        moveSpeed: 2.0,
        carryingCapacity: 3.0,
        researchSpeed: 2.0,
        learningSpeed: 2.0,
        incomingDamage: 0.4,
        outgoingDamage: 2.5,
        attackSpeed: 2.0,
        healingAndImmunity: 3.0,
      }
      const setRes = await postJson('/api/v1/test/multipliers', custom)
      assert(setRes.status === 200 && setRes.data.ok, `set multipliers failed: ${JSON.stringify(setRes.data)}`)

      const scaledList = (await getJson('/api/v1/pawns?detailed=true')).data.pawns
      const boundScaled = scaledList.find((p) => p.thingId === firstPawn.thingId)
      assert(boundScaled && boundScaled.stats, 'bound scaled stats missing')
      assert(approx(boundScaled.healthScale, boundBase.healthScale * 5.0, 0.05), `healthScale mismatch: ${boundScaled.healthScale} vs ${boundBase.healthScale * 5.0}`)
      assert(approx(boundScaled.stats.moveSpeed, boundBase.stats.moveSpeed * 2.0, 0.15), `moveSpeed mismatch: ${boundScaled.stats.moveSpeed} vs ${boundBase.stats.moveSpeed * 2.0}`)
      assert(approx(boundScaled.stats.workSpeed, boundBase.stats.workSpeed * 2.5, 0.1), `workSpeed mismatch: ${boundScaled.stats.workSpeed} vs ${boundBase.stats.workSpeed * 2.5}`)
      assert(approx(boundScaled.stats.carryingCapacity, boundBase.stats.carryingCapacity * 3.0, 2.0), `carryingCapacity mismatch: ${boundScaled.stats.carryingCapacity} vs ${boundBase.stats.carryingCapacity * 3.0}`)
      if (boundBase.stats.researchSpeed == null) {
        assert(boundScaled.stats.researchSpeed == null, 'multipliers must not enable disabled research')
      } else if (approx(boundBase.stats.researchSpeed, 0.1, 0.00001)) {
        // Vanilla ResearchSpeed clamps the final result to 0.1. The raw 1x
        // value is unknown here. Compare two above-floor measurements instead.
        const scaled = boundScaled.stats.researchSpeed
        assert(scaled >= 0.09999 && scaled <= 0.50001, 'research value outside clamped range: ' + scaled)
        const probe = async factor => {
          const config = await postJson('/api/v1/test/multipliers', { ...custom, researchSpeed: factor })
          assert(config.data.ok, 'failed to set research probe')
          return (await getJson('/api/v1/agents/ci-agent')).data.agent.pawn.stats.researchSpeed
        }
        const high = await probe(10)
        const higher = await probe(20)
        assert(high > 0.1 && approx(higher, high * 2, 0.02) && approx(scaled, Math.max(0.1, high / 5), 0.01),
          'clamped research ratio mismatch: ' + JSON.stringify({ scaled, high, higher }))
        await postJson('/api/v1/test/multipliers', custom)
      } else {
        assert(approx(boundScaled.stats.researchSpeed, boundBase.stats.researchSpeed * 2.5 * 2.0, 0.25), `researchSpeed mismatch: ${boundScaled.stats.researchSpeed} vs ${boundBase.stats.researchSpeed * 5.0}`)
      }
      assert(approx(boundScaled.stats.learningSpeed, boundBase.stats.learningSpeed * 2.0, 0.1), `learningSpeed mismatch: ${boundScaled.stats.learningSpeed} vs ${boundBase.stats.learningSpeed * 2.0}`)
      assert(approx(boundScaled.stats.incomingDamageFactor, boundBase.stats.incomingDamageFactor * 0.4, 0.05), `incomingDamageFactor mismatch: ${boundScaled.stats.incomingDamageFactor}`)
      assert(approx(boundScaled.stats.meleeDamageFactor, boundBase.stats.meleeDamageFactor * 2.5, 0.05), `meleeDamageFactor mismatch: ${boundScaled.stats.meleeDamageFactor}`)
      assert(approx(boundScaled.stats.rangedCooldownFactor, boundBase.stats.rangedCooldownFactor * 0.5, 0.05), `rangedCooldownFactor mismatch: ${boundScaled.stats.rangedCooldownFactor}`)
      assert(approx(boundScaled.stats.healingFactor, boundBase.stats.healingFactor * 3.0, 0.1), `healingFactor mismatch: ${boundScaled.stats.healingFactor}`)

      if (unboundBase) {
        const unboundScaled = scaledList.find((p) => p.thingId === unboundBase.thingId)
        assert(unboundScaled && approx(unboundScaled.healthScale, unboundBase.healthScale, 0.01),
          `unbound human leaked healthScale: ${unboundScaled?.healthScale}`)
        assert(approx(unboundScaled.stats.workSpeed, unboundBase.stats.workSpeed, 0.05),
          `unbound human leaked workSpeed: ${unboundScaled?.stats.workSpeed} vs ${unboundBase.stats.workSpeed}`)

        // Verify RimAgent base rule: switching agent to another pawn grants multipliers immediately,
        // and switching back reverts the previously bound pawn to 1x immediately.
        const switchIn = await postJson('/api/v1/agents/bind', { agentId: 'ci-agent', pawn: unboundBase.thingId })
        assert(switchIn.data.ok && approx(switchIn.data.agent.pawn.healthScale, unboundBase.healthScale * 5.0, 0.05),
          `switched-in pawn did not gain 5x healthScale: ${JSON.stringify(switchIn.data)}`)

        const switchBack = await postJson('/api/v1/agents/bind', { agentId: 'ci-agent', pawn: firstPawn.thingId })
        assert(switchBack.data.ok, 'switch back to firstPawn failed')
        const afterBackList = (await getJson('/api/v1/pawns?detailed=true')).data.pawns
        const reverted = afterBackList.find((p) => p.thingId === unboundBase.thingId)
        assert(reverted && approx(reverted.healthScale, unboundBase.healthScale, 0.01),
          `switched-away pawn did not revert healthScale to 1x: ${reverted?.healthScale}`)
        assert(approx(reverted.stats.workSpeed, unboundBase.stats.workSpeed, 0.05),
          `switched-away pawn did not revert workSpeed to 1x: ${reverted?.stats.workSpeed} vs ${unboundBase.stats.workSpeed}`)
      }
    } finally {
      const restore = await postJson('/api/v1/test/multipliers', initCfg.data.multipliers)
      assert(restore.data.ok, 'failed to restore test multipliers')
    }
    const restored = (await getJson('/api/v1/agents/ci-agent')).data.agent.pawn
    assert(approx(restored.healthScale, 30 * boundBase.healthScale, 0.05), `restored healthScale expected 30x baseline, got ${restored.healthScale}`)
  })

  await test('POST /api/v1/query supports all 10 structured map queries (incl. research)', async () => {
    const kinds = ['deep_ores', 'power_nets', 'threats', 'animals', 'workbenches', 'craftable_weapons', 'blueprints', 'zones', 'items', 'research']
    for (const kind of kinds) {
      const { status, data } = await postJson('/api/v1/query', { kind, agentId: 'ci-agent', limit: 20 })
      assert(status === 200 && data.ok, `query ${kind} failed: ${JSON.stringify(data)}`)
      if (kind === 'research' && Array.isArray(data.available) && data.available.length > 0) {
        const sr = await postJson('/api/v1/actions', {
          agentId: 'ci-agent',
          action: 'set_research',
          project: data.available[0].def,
        })
        assert(sr.data.ok, `set_research failed: ${JSON.stringify(sr.data)}`)
      }
    }
  })

  await test('POST /api/v1/map/scan returns 2D ASCII grid with pawn @', async () => {
    const { data } = await postJson('/api/v1/map/scan', { agentId: 'ci-agent', radius: 10 })
    assert(data.ok && Array.isArray(data.grid) && data.grid.length > 5, 'grid returned')
    assert(data.grid.some((row) => row.includes('@')), 'grid contains @')
  })

  await test('Reject non-colonist binding and leave the existing pawn intact', async () => {
    const animal = (await postJson('/api/v1/query', { kind: 'animals' })).data.animals[0]
    assert(animal?.thingId, 'quicktest must have a live animal for this check')
    const bind = await postJson('/api/v1/agents/bind', { agentId: 'ci-agent', pawn: animal.thingId })
    assert(!bind.data.ok && bind.data.error.includes('safety_block'), 'animal accepted')
    assert((await getJson('/api/v1/agents/ci-agent')).data.agent.pawn.thingId === firstPawn.thingId, 'failed bind changed pawn')
  })

  await test('Reject unsafe coordinates, materials, bench selection and missing bill index', async () => {
    const scan = await postJson('/api/v1/map/scan', { x: 2147483647, z: -1 })
    assert(scan.status === 200 && scan.data.ok === false, 'bad scan should not throw')
    for (const body of [
      { action: 'place_blueprint', def: 'Steel', x: firstPawn.x, z: firstPawn.z },
      { action: 'build_room', wallStuff: 'nonexistent_material' },
      { action: 'build_room', x: firstPawn.x },
      { action: 'cancel_blueprint' }, { action: 'create_growing_zone' }, { action: 'create_stockpile_zone' },
      { action: 'craft_colony', recipe: 'Bow_Short', workbenchId: 'missing' },
      { action: 'craft_personal', recipe: 'Bow_Short', stuff: 'nonexistent_material' },
      { action: 'remove_bill', workbenchId: 'missing' },
      { action: 'set_schedule', assignment: 'InvalidAssignment', startHour: 1, endHour: 2 },
    ]) {
      const r = await postJson('/api/v1/actions', { agentId: 'ci-agent', ...body })
      assert(r.status === 200 && r.data.ok === false && r.data.error, JSON.stringify({ body, r }))
      if (body.action === 'remove_bill') assert(r.data.error.includes('index'), 'missing index defaulted to 0')
      if (body.action === 'craft_colony') assert(r.data.error.includes('workbenchId'), 'bench id ignored')
    }
  })

  await test('Agent-selected scope, exact parameters, pagination and map edges', async () => {
    const q = async args => (await postJson('/api/v1/query', args)).data
    const mapId = firstPawn.mapId
    const base = { kind: 'research', mapId, includeLocked: true, includeFinished: true, limit: 1 }
    const one = await q(base), two = await q({ ...base, offset: 1 })
    assert(one.mapId === mapId && one.total > 1 && one.hasMore && one.available.length === 1 &&
      two.available[0].def !== one.available[0].def, 'paging: ' + JSON.stringify({ one, two }))
    const filtered = await q({ ...base, keyword: 'ci-no-such-research' })
    assert(filtered.ok && filtered.total === 0, 'research keyword ignored')
    for (const opts of [{ offset: -1 }, { limit: 1.2 }, { mapId: -9999 }, { mapId: 'invalid' }])
      assert(!(await q({ ...base, ...opts })).ok, 'invalid query accepted ' + JSON.stringify(opts))
    const edge = (await postJson('/api/v1/map/scan', { mapId, x: 0, z: 0, radius: 0, includeCells: true })).data
    assert(edge.ok && edge.minX === 0 && edge.maxZ === 0 && edge.grid[0].length === 1, 'map edge lost')
    for (const opts of [{width: 1.5}, {z: null}, {x: 'bad'}, {mapId: -9999}, {preview: 'false'}]) {
      const result = (await postJson('/api/v1/actions', { agentId: 'ci-agent', action: 'build_room', autoSite: true, ...opts })).data
      assert(result.ok === false, 'malformed building request accepted')
    }
  })

  await test('Everyday PawnActions: undrafted move_to + inspect_menu + take_inventory', async () => {
    const mvProbe = await postJson('/api/v1/actions', { agentId: 'ci-agent', action: 'move_to', x: firstPawn.x + 2, z: firstPawn.z, radius: 3, preview: true })
    const cell = mvProbe.data.data?.cells?.candidates?.find(c => c.standable && c.reachable && c.distance > 0)
    assert(mvProbe.data.ok && cell, 'no valid destination in movement preview')
    const mv = await postJson('/api/v1/actions', {
      agentId: 'ci-agent', action: 'move_to', x: cell.x, z: cell.z,
    })
    assert(mv.data.ok && mv.data.data.drafted === false && mv.data.data.x === cell.x && mv.data.data.z === cell.z,
      'wrong destination or changed draft state: ' + JSON.stringify(mv.data))

    // The unfiltered first item may be ancient loot inside a sealed ruin.
    // Query the starter resources and only retry a legitimate reservation/path failure.
    const distance = item => Math.hypot(item.x - firstPawn.x, item.z - firstPawn.z)
    const items = (await postJson('/api/v1/query', { kind: 'items', keyword: 'Steel', limit: 100 })).data.items
      .filter(t => t.def === 'Steel').sort((a, b) => distance(a) - distance(b))
    let picked
    const rejected = []
    for (const sampleItem of items.slice(0, 8)) {
      const menu = await postJson('/api/v1/actions', {
        agentId: 'ci-agent',
        action: 'inspect_menu',
        thingId: sampleItem.thingId,
      })
      assert(menu.data.ok && Array.isArray(menu.data.data?.options), `inspect_menu failed: ${JSON.stringify(menu.data)}`)

      const take = await postJson('/api/v1/actions', {
        agentId: 'ci-agent',
        action: 'take_inventory', unforbid: true,
        thingId: sampleItem.thingId,
        count: 1,
      })
      if (!take.data.ok && take.data.error.includes('no reachable haulable item')) {
        rejected.push(sampleItem.thingId)
        continue
      }
      assert(take.data.ok && take.data.data.accepted && take.data.data.thingId === sampleItem.thingId && take.data.data.count === 1,
        `take_inventory failed: ${JSON.stringify(take.data)}`)
      picked = sampleItem.thingId
      break
    }
    assert(picked, 'no reachable starter steel stack: ' + JSON.stringify(rejected))
  })

  await test('Build & Work: build_room + set_work + prioritize + connect_hidden_power', async () => {
    const br = await postJson('/api/v1/actions', {
      agentId: 'ci-agent',
      action: 'build_room', autoSite: true, wallStuff: 'WoodLog', doorStuff: 'WoodLog',
      width: 5,
      height: 5,
      doorSide: 'South',
      roof: true,
    })
    assert(br.data.ok && br.data.data.walls >= 12 && br.data.data.doors === 1, `build_room failed: ${JSON.stringify(br.data)}`)
    roomBounds = br.data.data

    const sw = await postJson('/api/v1/actions', {
      agentId: 'ci-agent',
      action: 'set_work', allowPartial: true,
      priorities: { Construction: 1, Hauling: 2 },
    })
    assert(sw.data.data?.results?.length === 2 && sw.data.data.results.every(item => item.issue === 'disabled' || item.after === item.requested)
      && sw.data.ok === (sw.data.data.complete && sw.data.data.updated > 0),
      'set_work must account for enabled and disabled work separately')
    const actual = (await getJson('/api/v1/pawns?detailed=true')).data.pawns
      .find(p => p.thingId === firstPawn.thingId).workPriorities
    // Pawn_WorkSettings.GetPriority returns 3 for every active job in the
    // default simple mode. Both values must agree with a single game mode.
    for (const item of sw.data.data.results) assert(actual[item.workType] === item.effective, 'priority differs from effective value')
    const priorities = Object.entries({ Construction: 1, Hauling: 2 })
    const matchesMode = simple => priorities.every(([kind, priority]) =>
      sw.data.data.skippedDisabled.includes(kind) ? !actual[kind] : actual[kind] === (simple ? 3 : priority))
    assert(matchesMode(true) || matchesMode(false), 'work settings differ from receipt: ' + JSON.stringify({ actual, sw }))

    const pr = await postJson('/api/v1/actions', {
      agentId: 'ci-agent',
      action: 'prioritize', autoSelect: true,
      workKind: 'construct',
    })
    assert(pr.data.ok && Boolean(pr.data.data?.job), `prioritize construct failed: ${JSON.stringify(pr.data)}`)

    assert(pr.data.data.job !== 'DeconstructForBlueprint' || !pr.data.data.targetId.startsWith('Blueprint_'),
      'a construction blueprint must not be sent to the building removal driver')

    const pw = await postJson('/api/v1/actions', {
      agentId: 'ci-agent',
      action: 'connect_hidden_power', allowPartial: true,
      x1: roomBounds.minX,
      z1: roomBounds.minZ - 1,
      x2: roomBounds.maxX,
      z2: roomBounds.minZ - 1,
    })
    assert(pw.data.ok && pw.data.data.placed > 0, `connect_hidden_power failed: ${JSON.stringify(pw.data)}`)
  })

  await test('Craft: personal bill or explicit missing workbench response', async () => {
    const wbRes = await postJson('/api/v1/query', { kind: 'workbenches', agentId: 'ci-agent' })
    if (wbRes.data.workbenches && wbRes.data.workbenches.length > 0) {
      const cb = await postJson('/api/v1/actions', {
        agentId: 'ci-agent',
        action: 'craft_personal',
        recipe: 'ShortBow',
        count: 1,
      })
      // Even if ShortBow isn't on that bench, endpoint must respond cleanly
      assert(typeof cb.data.ok === 'boolean', 'craft_personal returned structured response')
    } else {
      const cb = await postJson('/api/v1/actions', {
        agentId: 'ci-agent',
        action: 'craft_personal',
        recipe: 'Bow_Short',
        count: 1,
      })
      assert(cb.data.ok === false && String(cb.data.error || '').includes('no '), `expected missing bench reason: ${JSON.stringify(cb.data)}`)
    }
  })

  await test('Stockpile and rice field creation, read-back, isolated blueprint cancellation', async () => {
    const act = body => postJson('/api/v1/actions', { agentId: 'ci-agent', ...body }).then(r => r.data)
    const x = roomBounds.minX + 1, z = roomBounds.minZ + 1
    const stock = await act({ action: 'create_stockpile_zone', x, z, width: 1, height: 1 })
    assert(stock.ok && stock.data.cells === 1, 'stockpile: ' + JSON.stringify(stock))
    const settings = await act({ action: 'stockpile_settings', zoneId: stock.data.zoneId, preview: true, allowedDefs: ['Steel'] })
    assert(settings.ok && settings.data.preview, 'stockpile preview: ' + JSON.stringify(settings))
    let grow
    // A quicktest can start on a large rock outcrop. Search outward in legal
    // rectangles and only retry the game's explicit "no fertile cells" response.
    const size = (await getJson('/api/v1/colony')).data.colony.mapSize
    const plots = []
    for (let px = 0; px + 15 <= size.x; px += 15) {
      for (let pz = 0; pz + 15 <= size.z; pz += 15) {
        plots.push({ x: px, z: pz, dist: Math.hypot(px + 7 - x, pz + 7 - z) })
      }
    }
    for (const plot of plots.sort((a,b) => a.dist - b.dist)) {
      grow = await act({ action: 'create_growing_zone', x: plot.x, z: plot.z, width: 15, height: 15, plant: 'Plant_Rice', allowPartial: true })
      if (grow.data?.cells > 0) {
        const rejected = grow.data.results.filter(row => row.error)
        assert(grow.ok === (rejected.length === 0) && grow.data.cells + rejected.length === 225, 'incomplete plot not accounted for')
        break
      }
      assert(!grow.ok && grow.data?.cells === 0, 'rice: ' + JSON.stringify(grow))
    }
    assert(grow?.data?.cells > 0, 'no valid rice plot on the map')
    const zones = (await postJson('/api/v1/query', { kind: 'zones' })).data.zones
    assert(zones.some(t => t.type === 'Zone_Stockpile' && t.bounds.minX === x && t.bounds.minZ === z) &&
      zones.some(t => t.type === 'Zone_Growing' && t.label === grow.data.label && t.plant), 'zone query mismatch')
    const pos = { x: x + 1, z: z + 1 }
    const bp = await act({ action: 'place_blueprint', def: 'Stool', stuff: 'WoodLog', ...pos })
    assert(bp.ok && bp.data.thingId, 'stool: ' + JSON.stringify(bp))
    const preview = await act({ action: 'cancel_blueprint', ...pos, preview: true })
    assert(preview.ok && preview.data.cancelled === 0, 'preview unexpectedly cancelled a blueprint')
    const cancel = await act({ action: 'cancel_blueprint', ...pos, radius: 0 })
    assert(cancel.ok && cancel.data.cancelled === 1, 'cancel: ' + JSON.stringify(cancel))
    const again = await act({ action: 'cancel_blueprint', ...pos, radius: 0 })
    assert(!again.ok && again.data.cancelled === 0, 'cancel should not remove adjacent blueprints')
  })

  await test('ColonyActions: inspect_gizmos + unforbid_area + set_schedule', async () => {
    const emptyHost = await postJson('/api/v1/actions', { agentId: 'ci-agent', action:'inspect_gizmos', thingId:'' })
    assert(!emptyHost.data.ok, 'explicit empty ID unexpectedly defaulted to pawn')
    const gz = await postJson('/api/v1/actions', { agentId: 'ci-agent', action: 'inspect_gizmos' })
    assert(gz.data.ok && Array.isArray(gz.data.data?.gizmos), `inspect_gizmos failed: ${JSON.stringify(gz.data)}`)

    const uf = await postJson('/api/v1/actions', { agentId: 'ci-agent', action: 'unforbid_area', x: firstPawn.x, z: firstPawn.z, radius: 15 })
    assert(uf.data.ok, `unforbid_area failed: ${JSON.stringify(uf.data)}`)

    const sc = await postJson('/api/v1/actions', {
      agentId: 'ci-agent',
      action: 'set_schedule',
      startHour: 22,
      endHour: 5,
      assignment: 'Sleep',
    })
    assert(sc.data.ok && sc.data.data.hours.length === 8 && sc.data.data.hours.every(h => h.after === 'Sleep') && sc.data.data.hoursSet === sc.data.data.hours.filter(h => h.before !== h.after).length, `set_schedule failed: ${JSON.stringify(sc.data)}`)
  })

  if (process.env.E2E_BILLS === '1') {
    await test('Real crafting spot, personal and public bills, guarded deletion', async () => {
      const act = body => postJson('/api/v1/actions', { agentId: 'ci-agent', ...body }).then(r => r.data)
      const query = kind => postJson('/api/v1/query', { agentId: 'ci-agent', kind, limit: 100 }).then(r => r.data)
      let x, z, bp
      // The room can be planned around a tree. The interaction square must be
      // usable now, before the colonists have cleared any trees for construction.
      for (const [dx, dz] of [[2,2],[1,2],[3,2],[2,3],[1,3],[3,3],[6,0],[6,1],[6,2],[-2,0],[-2,1],[-2,2]]) {
        x = roomBounds.minX + dx
        z = roomBounds.minZ + dz
        bp = await act({ action: 'place_blueprint', def: 'CraftingSpot', x, z })
        if (bp.ok || !bp.error?.startsWith('cannot place ')) break
      }
      assert(bp.ok, 'crafting spot: ' + JSON.stringify(bp))
      const bench = async () => (await query('workbenches')).workbenches.find(w => w.def === 'CraftingSpot' && w.x === x && w.z === z)
      let w = await bench()
      if (!w) {
        const job = await act({ action: 'prioritize', autoSelect: true, workKind: 'construct', thingId: bp.data.thingId })
        let current = bp.data.thingId, state, pending, assigned = job
        for (let i = 0; !w && i < 90; i++) {
          await new Promise(r => setTimeout(r, 200))
          w = await bench()
          if (w || i % 3 !== 0) continue
          pending = (await query('blueprints')).blueprints.find(b => b.x === x && b.z === z)
          const p = (await getJson('/api/v1/agents/ci-agent')).data.agent.pawn
          state = { x: p.x, z: p.z, job: p.job, tick: (await getJson('/api/v1/health')).data.tick }
          if (pending && (current !== pending.thingId || !assigned.ok || p.idle)) {
            current = pending.thingId
            assigned = await act({ action: 'prioritize', autoSelect: true, workKind: 'construct', thingId: current })
          }
        }
        assert(w, 'construction pending: ' + JSON.stringify({ bp, job, pending, assigned, state }))
      }
      const recipe = (await query('craftable_weapons')).recipes.find(r => r.benches.some(b => b.built && b.def === 'CraftingSpot'))?.recipe
      assert(recipe, 'no craftable weapons at the spot')
      const args = { workbenchId: w.thingId, recipe, count: 3 }
      const mine = await act({ ...args, action: 'craft_personal', storeMode: 'DropOnFloor' })
      const shared = await act({ ...args, action: 'craft_colony' })
      assert(mine.ok && mine.data.storeMode === 'DropOnFloor' && mine.data.restrictedTo === firstPawn.name,
        'personal bill: ' + JSON.stringify(mine))
      assert(shared.ok && shared.data.storeMode === 'BestStockpile', 'public bill: ' + JSON.stringify(shared))
      const del = { action: 'remove_bill', workbenchId: w.thingId }
      assert(!(await act(del)).ok && !(await act({ ...del, index: 0 })).ok && !(await act({ ...del, index: 0, recipe: 'stale' })).ok, 'accepted unsafe delete')
      const before = (await bench()).bills
      assert(before.length === 2 && before.every(b => b.recipe === recipe && b.repeatCount === 3),
        'unexpected bill stack: ' + JSON.stringify(before))
      assert((await act({ ...del, billId: before[1].billId, recipe })).ok && (await bench()).bills.length === 1, 'wrong bill removed')
    })
  }

  await test('Combat: allowNeutral preserves self and player protection in preview and execution', async () => {
    for (const action of ['attack_melee', 'attack_ranged']) {
      for (const [target, protection] of [[firstPawn, 'self'], [secondPawn, 'player']]) {
        const body = { agentId: 'ci-agent', action, targetId: target.thingId, allowNeutral: true }
        const preview = (await postJson('/api/v1/actions', { ...body, preview: true })).data
        assert(preview.ok && preview.data?.protection === protection, action + ' preview: ' + JSON.stringify(preview))
        const attempt = (await postJson('/api/v1/actions', body)).data
        assert(!attempt.ok && attempt.error.includes('safety_block') && attempt.data?.protection === protection,
          action + ' execution: ' + JSON.stringify(attempt))
      }
    }
  })

  await test('Combat: draft + take_cover + retreat + friendly-fire safety_block + undraft', async () => {
    for (const action of ['attack_melee', 'attack_ranged']) {
      const ff = await postJson('/api/v1/actions', { agentId: 'ci-agent', action, targetId: secondPawn.thingId })
      assert(!ff.data.ok && ff.data.error.includes('safety_block'), action + ' accepted friendly target')
      assert((await getJson('/api/v1/agents/ci-agent')).data.agent.pawn.drafted === false, action + ' drafted on refusal')
    }
    const d1 = await postJson('/api/v1/actions', { agentId: 'ci-agent', action: 'draft' })
    assert(d1.data.ok && d1.data.data.drafted === true, 'draft ok')

    try {
      const cv = await postJson('/api/v1/actions', { agentId: 'ci-agent', action: 'take_cover', strategy: 'bestCover', radius: 10 })
      assert(cv.data.ok, `take_cover failed: ${JSON.stringify(cv.data)}`)

      const retreat = { agentId: 'ci-agent', action: 'retreat', strategy: 'base', distance: 8 }
      const center = (await getJson('/api/v1/colony')).data.colony.baseCenter
      const options = (await postJson('/api/v1/actions', { ...retreat, preview: true, limit: 200 })).data
      const cells = options.data?.cells?.candidates
      assert(options.ok && cells?.[0]?.x === center.x && cells[0].z === center.z, 'base preview not centered on base')
      const nearest = cells.find(c => c.reachable)
      const rt = await postJson('/api/v1/actions', retreat)
      assert(nearest && rt.data.ok && rt.data.data.x === nearest.x && rt.data.data.z === nearest.z,
        'unexpected retreat destination: ' + JSON.stringify({ center, nearest, reply: rt.data }))

      const ff = await postJson('/api/v1/actions', {
        agentId: 'ci-agent',
        action: 'attack_melee',
        targetId: secondPawn.thingId,
      })
      assert(!ff.data.ok && String(ff.data.error || '').includes('safety_block'),
        `friendly fire was NOT blocked: ${JSON.stringify(ff.data)}`)
    } finally {
      const d0 = await postJson('/api/v1/actions', { agentId: 'ci-agent', action: 'undraft' })
      assert(d0.data.ok && d0.data.data.drafted === false, 'undraft ok')
    }
  })

  await test('Social & SSE: say + player_chat + real-time SSE + colony memory', async () => {
    const say = await postJson('/api/v1/actions', {
      agentId: 'ci-agent',
      action: 'say',
      room: 'colony', showBubble: true,
      text: 'CI测试语音：显式方法重构验证通过！',
    })
    assert(say.data.ok && say.data.data.bubbleShown === true && say.data.data.rimTalkOverlaySent === true,
      `say/RimTalk failed: ${JSON.stringify(say.data)}`)

    const pc = await postJson('/api/v1/player/chat', {
      text: 'CI玩家测试消息',
      targetAgentId: 'ci-agent',
    })
    assert(pc.data.ok, 'player chat ok')

    await new Promise((r) => setTimeout(r, 500))
    const gotPlayerChat = sse.events.some((e) => e.event === 'player_chat' && e.data?.summary?.includes('CI玩家测试消息'))
    assert(gotPlayerChat, `SSE did not receive player_chat; got: ${sse.events.map((e) => e.event).join(',')}`)

    const mem = await getJson('/api/v1/memory?limit=20')
    assert(mem.data.ok && mem.data.chat.length >= 2, 'memory recorded chat')
  })

  await test('Multi-AI: dual concurrent agents + isolated actions + targeted SSE + inter-agent chat', async () => {
    assert(firstPawn && secondPawn, 'need at least 2 colonists for multi-AI test')

    // 1. Bind two distinct AI agents to two different colonists
    const bA = await postJson('/api/v1/agents/bind', {
      agentId: 'ai-alpha',
      pawn: firstPawn.thingId,
      displayName: 'Gemini娘',
      chatColor: '#A78BFA',
    })
    const bB = await postJson('/api/v1/agents/bind', {
      agentId: 'ai-beta',
      pawn: secondPawn.thingId,
      displayName: '鲸鱼娘',
      chatColor: '#38BDF8',
    })
    assert(bA.data.ok && bB.data.ok, `dual bind failed: ${JSON.stringify({ a: bA.data, b: bB.data })}`)

    // 2. Open two concurrent per-agent SSE streams
    const sseA = startSseCollector('ai-alpha')
    const sseB = startSseCollector('ai-beta')
    await new Promise((r) => setTimeout(r, 350))

    try {
      // 3. Execute independent concurrent actions on both pawns
      const choices = async (agentId,pawn) => {
        const { data } = await postJson('/api/v1/actions', {
          agentId, action: 'move_to', x: pawn.x, z: pawn.z, preview: true, radius: 5, limit: 121,
        })
        assert(data.ok, 'move preview refused ' + JSON.stringify(data))
        return data.data.cells.candidates.filter(c => c.standable && c.reachable && c.distance > 0)
      }
      const [aCells,bCells] = await Promise.all([choices('ai-alpha',firstPawn), choices('ai-beta',secondPawn)])
      const a = aCells[0], b = bCells.find(c => c.x !== a?.x || c.z !== a?.z)
      assert(a && b,'no distinct reachable targets for the concurrent move test')
      const order = (agentId,{x,z}) => postJson('/api/v1/actions', {agentId, action:'move_to',x,z})
      const [actA, actB] = await Promise.all([order('ai-alpha',a),order('ai-beta',b)])
      for (const [response,requested] of [[actA.data,a],[actB.data,b]])
        assert(response.ok && response.data.x === requested.x && response.data.z === requested.z,
          'concurrent move_to rejected or retargeted ' + JSON.stringify({response,requested}))

      // Verify each agent resolves its own distinct pawn
      const [agA, agB] = await Promise.all([
        getJson('/api/v1/agents/ai-alpha'),
        getJson('/api/v1/agents/ai-beta'),
      ])
      assert(agA.data.agent.pawn.thingId === firstPawn.thingId, 'ai-alpha bound to firstPawn')
      assert(agB.data.agent.pawn.thingId === secondPawn.thingId, 'ai-beta bound to secondPawn')

      // 4. Targeted player_chat must ONLY reach the targeted agent
      await postJson('/api/v1/player/chat', { text: '只给Alpha的私聊', targetAgentId: 'ai-alpha' })
      await postJson('/api/v1/player/chat', { text: '只给Beta的私聊', targetAgentId: 'ai-beta' })

      // 5. Inter-agent dialogue: ai-alpha speaks to ai-beta -> ai-beta receives agent_chat, ai-alpha does NOT self-echo
      const talk = await postJson('/api/v1/actions', {
        agentId: 'ai-alpha',
        action: 'say',
        text: '鲸鱼娘，咱们分头搬铁去！',
        targetAgentId: 'ai-beta',
      })
      assert(talk.data.ok, `inter-agent say failed: ${JSON.stringify(talk.data)}`)

      await new Promise((r) => setTimeout(r, 500))

      const aGotAlphaChat = sseA.events.some((e) => e.event === 'player_chat' && e.data?.summary?.includes('只给Alpha的私聊'))
      const aGotBetaChat = sseA.events.some((e) => e.event === 'player_chat' && e.data?.summary?.includes('只给Beta的私聊'))
      const bGotBetaChat = sseB.events.some((e) => e.event === 'player_chat' && e.data?.summary?.includes('只给Beta的私聊'))
      const bGotAlphaChat = sseB.events.some((e) => e.event === 'player_chat' && e.data?.summary?.includes('只给Alpha的私聊'))
      assert(aGotAlphaChat && !aGotBetaChat, `ai-alpha targeted routing wrong: ${JSON.stringify(sseA.events)}`)
      assert(bGotBetaChat && !bGotAlphaChat, `ai-beta targeted routing wrong: ${JSON.stringify(sseB.events)}`)

      const bHeardA = sseB.events.some((e) => e.event === 'agent_chat' && e.data?.summary?.includes('分头搬铁'))
      const aEchoedSelf = sseA.events.some((e) => e.event === 'agent_chat' && e.data?.summary?.includes('分头搬铁'))
      assert(bHeardA && !aEchoedSelf, `inter-agent SSE failed: bHeardA=${bHeardA}, aEchoedSelf=${aEchoedSelf}`)
    } finally {
      sseA.stop()
      sseB.stop()
    }
  })

  await test('Player and agent reject malformed recipients without publishing or broadening delivery', async () => {
    for (const [url, extra] of [['/api/v1/player/chat', {}], ['/api/v1/actions', { agentId: 'ai-alpha', action: 'say' }]]) {
      for (const bad of [{ mentions: [] }, { mentions: null }, { mentions: [' '] }, { mentions: [12] },
        { mentions: ['ai-beta', null] }, { targetAgentId: 'all' }, { targetAgentId: '' }, { room: 'bad-room' }]) {
        const result = await postJson(url, { ...extra, room: 'agents', text: '@ai-beta ci-refused-delivery', ...bad })
        assert(!result.data.ok, url + ' accepted malformed routing ' + JSON.stringify(bad))
      }
      const { data } = await postJson(url, { ...extra, room: 'agents', text: '@ai-alpha ci-explicit-target',
        mentions: ['ai-beta'], targetAgentId: 'all' })
      const chat = data.chat || data.data
      assert(data.ok && chat.targetAgentId === 'ai-beta', url + ' overrode explicit mentions ' + JSON.stringify(data))
    }
    const history = (await getJson('/api/v1/chat?room=agents')).data.messages
    assert(!history.some(m => m.text.includes('ci-refused-delivery')), 'failed chat was published')
    assert(history.filter(m => m.text.includes('ci-explicit-target')).length === 2, 'missing chat or duplicate delivery')
  })

  await test('Two-tier ChatRoom & @mentions: room isolation, multi-@ routing, and bubble policy', async () => {
    const sseA = startSseCollector('ai-alpha')
    const sseB = startSseCollector('ai-beta')
    await new Promise((r) => setTimeout(r, 350))

    try {
      // 1. Agent says in "agents" room -> default pure chatroom (no RimTalk world bubble)
      const agSay = await postJson('/api/v1/actions', {
        agentId: 'ai-alpha',
        action: 'say',
        room: 'agents',
        text: 'AI伙伴群悄悄话：@ai-beta 准备挖钢',
      })
      assert(agSay.data.ok && agSay.data.data.room === 'agents' && agSay.data.data.bubbleShown === false,
        `agents room say failed: ${JSON.stringify(agSay.data)}`)

      // 2. Player @mentions ONLY ai-alpha in agents room -> ai-alpha gets it, ai-beta does NOT
      const pOnlyA = await postJson('/api/v1/player/chat', {
        room: 'agents',
        text: '@ai-alpha 去修发电机',
      })
      assert(pOnlyA.data.ok && pOnlyA.data.chat.room === 'agents', `player @ai-alpha failed: ${JSON.stringify(pOnlyA.data)}`)
      const privateReply = await postJson('/api/v1/actions', {
        agentId: 'ai-alpha', action: 'say', replyToChatId: pOnlyA.data.chat.id, text: '同群回复', mentions: ['玩家'],
      })
      assert(privateReply.data.data.room === 'agents' && privateReply.data.data.bubbleShown === false,
        'reply without a room leaked into the colony')

      const unknown = await postJson('/api/v1/actions', { agentId:'ai-alpha', action:'say', room:'agents', text:'@missing-xyz ci-unknown' })
      assert(!unknown.data.ok, 'unknown @ recipient became a broadcast')
      const preview = await postJson('/api/v1/actions', { agentId:'ai-alpha', action:'say', room:'agents', text:'@missing-xyz ci-preview', mentions:['ai-beta'], preview:true })
      assert(preview.data.ok, 'explicit recipient should win over body')
      const history = (await getJson('/api/v1/chat?room=agents')).data.messages
      assert(!history.some(m => /ci-preview|ci-unknown/.test(m.text)), 'preview or failed chat was published')

      // 3. Player multi-@mentions BOTH ai-alpha and ai-beta in colony room -> BOTH get it
      const pBoth = await postJson('/api/v1/player/chat', {
        room: 'colony',
        text: '@ai-alpha @ai-beta 大群集合开会',
      })
      assert(pBoth.data.ok && pBoth.data.chat.room === 'colony', `player multi-@ failed: ${JSON.stringify(pBoth.data)}`)

      await new Promise((r) => setTimeout(r, 500))

      const aGotOnlyA = sseA.events.some((e) => e.event === 'player_chat' && e.data?.summary?.includes('去修发电机'))
      const bGotOnlyA = sseB.events.some((e) => e.event === 'player_chat' && e.data?.summary?.includes('去修发电机'))
      assert(aGotOnlyA && !bGotOnlyA, `single @mention leaked or missed: a=${aGotOnlyA}, b=${bGotOnlyA}`)

      const aGotBoth = sseA.events.some((e) => e.event === 'player_chat' && e.data?.summary?.includes('大群集合开会'))
      const bGotBoth = sseB.events.some((e) => e.event === 'player_chat' && e.data?.summary?.includes('大群集合开会'))
      assert(aGotBoth && bGotBoth, `multi @mention failed: a=${aGotBoth}, b=${bGotBoth}`)

      const bGotAgentMention = sseB.events.some((e) => e.event === 'agent_chat' && e.data?.summary?.includes('准备挖钢'))
      assert(bGotAgentMention, `agent @mention in agents room not delivered to ai-beta`)

      // 4. Verify strict room isolation on GET /api/v1/chat
      const [agentsChat, colonyChat] = await Promise.all([
        getJson('/api/v1/chat?room=agents&limit=30'),
        getJson('/api/v1/chat?room=colony&limit=30'),
      ])
      assert(agentsChat.data.ok && agentsChat.data.room === 'agents' && Array.isArray(agentsChat.data.members), 'agents chat ok')
      assert(colonyChat.data.ok && colonyChat.data.room === 'colony' && Array.isArray(colonyChat.data.members), 'colony chat ok')
      assert(agentsChat.data.messages.some((m) => m.text.includes('去修发电机')), 'agents room has agents msg')
      assert(!agentsChat.data.messages.some((m) => m.text.includes('大群集合开会')), 'agents room must not leak colony msg')
      assert(colonyChat.data.messages.some((m) => m.text.includes('大群集合开会')), 'colony room has colony msg')
      assert(!colonyChat.data.messages.some((m) => m.text.includes('去修发电机')), 'colony room must not leak agents msg')
    } finally {
      sseA.stop()
      sseB.stop()
    }
  })

  await test('Memory labels and content agree for room=all, agents and colony', async () => {
    for (const room of ['all', 'agents', 'colony']) {
      const m = (await getJson('/api/v1/memory?room=' + room + '&limit=200')).data
      assert(m.room === room && m.chat.length, 'missing or mislabelled room ' + room)
      if (room === 'all') assert(new Set(m.chat.map(c => c.room)).size === 2, 'missing a room')
      else assert(m.chat.every(c => c.room === room), 'wrong room included')
    }
  })

  await test('Built-in Streamable HTTP MCP (/mcp): initialize, tools/list, tools/call & live event wait (zero node.exe)', async () => {
    const mcpPost = async (body, sessionId = '') => {
      const headers = { 'Content-Type': 'application/json', Accept: 'application/json' }
      if (sessionId) headers['Mcp-Session-Id'] = sessionId
      const res = await fetch(`${BASE}/mcp?agentId=mcp-e2e`, {
        method: 'POST',
        headers,
        body: JSON.stringify(body),
        signal: AbortSignal.timeout(15000),
      })
      const txt = await res.text()
      return {
        status: res.status,
        sessionId: res.headers.get('mcp-session-id') || '',
        data: txt ? JSON.parse(txt) : null,
      }
    }

    const init = await mcpPost({
      jsonrpc: '2.0',
      id: 1,
      method: 'initialize',
      params: { protocolVersion: '2025-03-26', capabilities: {}, clientInfo: { name: 'e2e', version: '1.0' } },
    })
    assert(init.status === 200 && init.sessionId && init.data?.result?.serverInfo?.name === 'rimagent-mcp',
      `MCP initialize failed: ${JSON.stringify(init)}`)
    assert(String(init.data?.result?.instructions || '').includes('agents room'), 'MCP instructions include chat rooms')

    const notif = await mcpPost({ jsonrpc: '2.0', method: 'notifications/initialized' }, init.sessionId)
    assert(notif.status === 202, `MCP notification expected 202, got ${notif.status}`)

    const listed = await mcpPost({ jsonrpc: '2.0', id: 2, method: 'tools/list', params: {} }, init.sessionId)
    const toolNames = (listed.data?.result?.tools || []).map((t) => t.name)
    assert(new Set(toolNames).size === 19 && toolNames.includes('rimagent_unbind_pawn') && toolNames.includes('rimagent_debug'), 'unexpected set of tools')
    const mem = await mcpPost({ jsonrpc: '2.0', id: 43, method: 'tools/call',
      params: { name: 'rimagent_memory', arguments: { room: 'all', limit: 200 } } }, init.sessionId)
    assert(JSON.parse(mem.data.result.content[0].text).room === 'all', 'wrong MCP memory label')
    assert(toolNames.includes('rimagent_health') && toolNames.includes('rimagent_chat') && toolNames.includes('rimagent_say'),
      `MCP tools/list missing tools: ${toolNames.join(',')}`)

    const invoke = async (name, args) => (await mcpPost({ jsonrpc: '2.0', id: 404, method: 'tools/call',
      params: { name: 'rimagent_' + name, arguments: args } }, init.sessionId)).data.result
    for (const [tool,args] of [['pawn',{action:'reset_work'}],['build',{action:'debug_set_mode',enabled:true}],
      ['unbind_pawn',{agentId:'ci-agent'}],['work',{action:'reset_work'}],['say',{text:'bad room',room:'oops'}]]) {
      const result = await invoke(tool,args)
      assert(result.isError && JSON.parse(result.content[0].text).ok === false, 'MCP did not flag failure ' + tool)
    }
    const healthCall = await mcpPost({
      jsonrpc: '2.0',
      id: 3,
      method: 'tools/call',
      params: { name: 'rimagent_health', arguments: {} },
    }, init.sessionId)
    const healthPayload = JSON.parse(healthCall.data?.result?.content?.[0]?.text || '{}')
    assert(healthPayload.ok === true && healthPayload.transport === 'streamable-http',
      `MCP rimagent_health failed: ${JSON.stringify(healthPayload)}`)

    // A health probe and an inspection do not count as actual companion activity.
    const slot = (await getJson('/api/v1/harness/desired')).data.harnesses[0]
    const member = async () => (await getJson('/api/v1/chat?room=agents')).data.members.find(m => m.agentId === slot.agentId)
    if (!(await member())) await postJson('/api/v1/agents/bind', { agentId: slot.agentId, pawn: firstPawn.thingId })
    const call = async (id, name, args = {}) => mcpPost({
      jsonrpc: '2.0', id, method: 'tools/call', params: { name, arguments: { agentId: slot.agentId, ...args } },
    }, init.sessionId)
    await call(51, 'rimagent_health')
    await getJson('/api/v1/agents/' + slot.agentId)
    assert((await member())?.isOnline === false, 'a passive health/detail probe must not fake presence')
    await call(52, 'rimagent_wait_for_event', { timeoutSec: 1 })
    assert((await member())?.isOnline === true, 'a completed wait must keep the agent online')
    const after = (await getJson('/api/v1/harness/desired')).data
    assert(after.harnesses[0].connectionState === 'connected', 'presence and dashboard agree')

    // Verify in-process MCP wait_for_event wakes up immediately on targeted player chat
    const registration = await postJson('/api/v1/agents/bind', { agentId: 'mcp-e2e', pawn: firstPawn.thingId })
    assert(registration.data.ok, 'HTTP MCP target registration')
    await expectChatWake(async i => (await mcpPost({
      jsonrpc: '2.0',
      id: 100 + i,
      method: 'tools/call',
      params: { name: 'rimagent_wait_for_event', arguments: { timeoutSec: 2, agentId: 'mcp-e2e' } },
    }, init.sessionId)).data, 'mcp-e2e', '唤醒内置MCP测试')
    const cursor = async () => JSON.parse((await invoke('wait_for_event',{afterSeq:0,timeoutSec:0})).content[0].text)
    const a = await cursor(), b = await cursor()
    assert(a.events.some(e => e.event === 'player_chat') && b.events.some(e => e.data.seq === a.nextSeq), 'cursor consumed a peer event')
    const unbind = await invoke('unbind_pawn', {})
    assert(!unbind.isError && JSON.parse(unbind.content[0].text).changed, 'MCP unbind failed')
  })

  await test('Native Stdio MCP Bridge (RimAgentMcp.exe): proxy-immune live RPC, parallel calls & event wake', async () => {
    const bridgeExe = process.env.E2E_BRIDGE || path.resolve(__dirname, '../../RimAgent/Companion/RimAgentMcp.exe')
    const child = spawn(bridgeExe, ['--url', BASE, '--agent-id', 'stdio-e2e'], {
      stdio: ['pipe', 'pipe', 'pipe'],
      env: {
        ...process.env,
        HTTP_PROXY: 'http://127.0.0.1:19999',
        HTTPS_PROXY: 'http://127.0.0.1:19999',
      },
    })

    const pending = new Map()
    let buf = ''
    child.stdout.setEncoding('utf8')
    child.stdout.on('data', (chunk) => {
      buf += chunk
      let nl
      while ((nl = buf.indexOf('\n')) >= 0) {
        const line = buf.slice(0, nl).trim()
        buf = buf.slice(nl + 1)
        if (!line) continue
        const msg = JSON.parse(line)
        const cb = pending.get(msg.id)
        if (cb) {
          pending.delete(msg.id)
          cb.resolve(msg)
        }
      }
    })

    const sendRpc = (id, method, params, timeoutMs = 15000) => new Promise((resolve, reject) => {
      const timer = setTimeout(() => {
        pending.delete(id)
        reject(new Error(`RimAgentMcp.exe timeout on ${method} (id=${id})`))
      }, timeoutMs)
      pending.set(id, {
        resolve: (m) => { clearTimeout(timer); resolve(m) },
      })
      const payload = params === undefined
        ? { jsonrpc: '2.0', id, method }
        : { jsonrpc: '2.0', id, method, params }
      child.stdin.write(JSON.stringify(payload) + '\n')
    })

    try {
      const init = await sendRpc(1, 'initialize', { protocolVersion: '2025-03-26', capabilities: {}, clientInfo: { name: 'e2e', version: '1.0' } })
      assert(init.result?.serverInfo?.name === 'rimagent-mcp', `stdio init failed: ${JSON.stringify(init)}`)
      child.stdin.write(JSON.stringify({ jsonrpc: '2.0', method: 'notifications/initialized' }) + '\n')

      const [ping, list, healthRpc, col] = await Promise.all([
        sendRpc(2, 'ping', {}),
        sendRpc(3, 'tools/list', {}),
        sendRpc(4, 'tools/call', { name: 'rimagent_health', arguments: {} }),
        sendRpc(5, 'tools/call', { name: 'rimagent_get_colony', arguments: { agentId: 'stdio-e2e' } }),
      ])
      assert(ping.result && typeof ping.result === 'object', `stdio ping failed: ${JSON.stringify(ping)}`)
      assert((list.result?.tools || []).length === 19, `stdio tools/list count wrong: ${JSON.stringify(list)}`)
      const healthJson = JSON.parse(healthRpc.result?.content?.[0]?.text || '{}')
      assert(healthJson.ok === true && healthJson.inGame === true, `stdio health failed: ${JSON.stringify(healthJson)}`)
      const colJson = JSON.parse(col.result?.content?.[0]?.text || '{}')
      assert(colJson.colony?.colonyId === health.colonyId, `stdio get_colony failed: ${JSON.stringify(colJson)}`)

      // A targeted wake needs a registered character. An unknown alias could broadcast.
      const registration = await postJson('/api/v1/agents/bind', { agentId: 'stdio-e2e', pawn: firstPawn.thingId })
      assert(registration.data.ok, 'stdio target registration')
      await expectChatWake(i => sendRpc(100 + i, 'tools/call', {
        name: 'rimagent_wait_for_event', arguments: { agentId: 'stdio-e2e', timeoutSec: 2 },
      }, 10000), 'stdio-e2e', '唤醒原生Stdio桥接测试')
    } finally {
      child.stdin.end()
      await new Promise((r) => {
        const t = setTimeout(() => { try { child.kill() } catch {}; r() }, 3000)
        child.once('exit', () => { clearTimeout(t); r() })
      })
    }
  })

  await test('Harness Desktop Registry API: installed lookup, Streamable HTTP mcpUrl & trigger SSE', async () => {
    const inst = await getJson('/api/v1/harness/installed')
    assert(inst.status === 200 && inst.data.ok && inst.data.apps?.antigravity && inst.data.apps?.dsh && inst.data.apps?.codex,
      `installed lookup failed: ${JSON.stringify(inst.data)}`)

    const rescan = await postJson('/api/v1/harness/rescan', {})
    assert(rescan.status === 200 && rescan.data.ok && rescan.data.apps, `rescan failed: ${JSON.stringify(rescan.data)}`)

    const d1 = await getJson('/api/v1/harness/desired')
    assert(d1.data.ok && d1.data.inGame && Array.isArray(d1.data.harnesses) && d1.data.harnesses.length >= 3,
      `desired harness failed: ${JSON.stringify(d1.data)}`)
    const kinds = d1.data.harnesses.map((h) => h.kind)
    assert(kinds.includes('antigravity') && kinds.includes('dsh') && kinds.includes('codex') && !kinds.includes('claude_code'),
      `expected antigravity + dsh + codex, got: ${kinds.join(',')}`)
    for (const h of d1.data.harnesses) {
      assert(h.integrationMode === 'manual' && h.integrationInstalled === false,
        `expected manual integration without reading profile in test mode for ${h.kind}`)
      const id = encodeURIComponent(h.agentId?.trim() || 'default')
      assert(h.mcpUrl === `http://127.0.0.1:${d1.data.port}/mcp?agentId=${id}`,
        `unexpected manual MCP address for ${h.kind}: ${h.mcpUrl}`)
    }

    const target = d1.data.harnesses.find(h => h.kind === 'antigravity')
    // A dry-run load never grants a wake to an external desktop.
    const report = {
      sessionId: health.sessionId, agentId: target.agentId, harnessId: target.id,
      conversationId: '00000000-0000-0000-0000-000000000042', state: 'running',
    }
    for (const patch of [{}, { sessionId: 'previous-game' }, { sessionId: '' }, { sessionId: undefined },
      { agentId: 'ai-alpha' }, { harnessId: undefined }, { wakeId: 'retired' }]) {
      const reg = await postJson('/api/v1/harness/sessions', { ...report, ...patch })
      assert(reg.status === 409 && !reg.data.ok, 'unsolicited session report accepted ' + JSON.stringify(patch))
    }
    const d2 = await getJson('/api/v1/harness/desired')
    assert(!Object.values(d2.data.sessions).some(s => s.conversationId === report.conversationId),
      'unsolicited session report persisted')

    const watcher = startSseCollector(target.agentId)
    try {
      await new Promise(r => setTimeout(r, 240))
      const trig = await postJson('/api/v1/harness/trigger', { harnessId: target.id })
      assert(trig.data.ok && trig.data.dryRun && trig.data.triggered === 1, 'single slot trigger: ' + JSON.stringify(trig.data))
      await new Promise(r => setTimeout(r, 350))
      assert(watcher.events.some(e => e.event === 'harness_sync' && e.data.data.harnessId === target.id), 'no targeted wake')
      assert(!sse.events.some(e => e.event === 'harness_sync'), 'wake leaked to unrelated listener')
    } finally { watcher.stop() }
  })

  if (process.env.E2E_WITH_GEMINI === '1' || process.env.E2E_WITH_DSW === '1' || process.env.E2E_WITH_GPT === '1') {
    await test('Character Mods: declared IDs, unique bindings and live pawn prompts', async () => {
      const { status, data } = await getJson('/api/v1/characters')
      assert(status === 200 && data.ok && Array.isArray(data.characters), `GET /api/v1/characters failed: ${JSON.stringify(data)}`)

      const wantGemini = process.env.E2E_WITH_GEMINI === '1'
      const wantDsw = process.env.E2E_WITH_DSW === '1'
      const wantGpt = process.env.E2E_WITH_GPT === '1'
      if (!wantGemini) {
        const spare = (await getJson('/api/v1/agents/default')).data.agent
        assert(!spare || !spare.characterId && (spare.pawn ? !data.characters.some(c =>
          c.systemPrompt === spare.systemPrompt) : !spare.systemPrompt),
          'default slot borrowed a named character: ' + (spare?.characterId || '(unknown)'))
      }

      if (wantGemini) {
        const g = data.characters.find((c) => c.characterId === 'gemini')
        assert(g && g.raceDefName === 'GG_GeminiGirl' && g.defaultPawnName === 'gemini' && g.systemPrompt && g.systemPrompt.includes('gemini'), `Gemini character def invalid: ${JSON.stringify(g)}`)
        assert(g.portraitTexPath === 'UI/Portraits/GeminiGirl_Portrait', `Gemini portraitTexPath missing: ${JSON.stringify(g)}`)
      }
      if (wantDsw) {
        const d = data.characters.find((c) => c.characterId === 'deepseek')
        assert(d && d.raceDefName === 'DSW_WhaleGirl' && d.defaultPawnName === 'deepseek' && d.systemPrompt && d.systemPrompt.includes('deepseek'), `DSW character def invalid: ${JSON.stringify(d)}`)
        assert(d.portraitTexPath === 'UI/Portraits/DSWhaleGirl_Portrait', `DSW portraitTexPath missing: ${JSON.stringify(d)}`)
      }
      if (wantGpt) {
        const gp = data.characters.find((c) => c.characterId === 'gpt')
        assert(gp && gp.raceDefName === 'GPT_DragonGirl' && gp.defaultPawnName === 'gpt' && gp.preferredHarnessKind === 'codex' && gp.systemPrompt && gp.systemPrompt.includes('gpt'), `GPT character def invalid: ${JSON.stringify(gp)}`)
        assert(gp.portraitTexPath === 'UI/Portraits/GPTDragonGirl_Portrait', `GPT portraitTexPath missing: ${JSON.stringify(gp)}`)
      }

      // Wait up to 15s for arrival drop pod(s) to spawn and auto-bind default agent(s)
      const expectedBindings = []
      if (wantGemini) expectedBindings.push({ agentId: 'default', race: 'GG_GeminiGirl', expectedName: 'gemini', keyword: 'gemini' })
      if (wantDsw) expectedBindings.push({ agentId: 'deepseek', race: 'DSW_WhaleGirl', expectedName: 'deepseek', keyword: 'deepseek' })
      if (wantGpt) expectedBindings.push({ agentId: 'gpt', race: 'GPT_DragonGirl', expectedName: 'gpt', keyword: 'gpt' })

      const deadline = Date.now() + 15000
      let allMatched = false
      let lastSnap = null
      while (Date.now() < deadline) {
        const results = await Promise.all(expectedBindings.map((eb) => getJson(`/api/v1/agents/${encodeURIComponent(eb.agentId)}`)))
        lastSnap = results.map((r) => r.data)
        allMatched = expectedBindings.every((eb, idx) => {
          const ag = results[idx].data?.agent
          const p = ag?.pawn
          if (!ag || !ag.bound || !ag.found || !p) return false
          const hasBeauty2 = Array.isArray(p.traits) && p.traits.some((t) => t.def === 'Beauty' && t.degree === 2)
          return p.race === eb.race
            && p.name === eb.expectedName
            && p.gender === 'Female'
            && p.raceLabel === '人工智能'
            && p.lifeExpectancy >= 999999
            && Math.abs((p.healthScale || 0) - 30) < 0.01
            && (process.env.E2E_WITHOUT_BIOTECH === '1' ? p.xenotypeDef == null : p.xenotypeDef === 'RimAgent_AI_Xenotype')
            && hasBeauty2
            && String(ag.systemPrompt || '').includes(eb.keyword)
        })
        if (allMatched) break
        await new Promise((r) => setTimeout(r, 800))
      }
      assert(allMatched, `Character mod auto-binding / unified AI traits check failed: ${JSON.stringify(lastSnap)}`)

      const nicknames = { gemini: '猫猫', gpt: '白龙娘', deepseek: '鲸鱼' }
      for (const { expectedName, agentId } of expectedBindings) {
        const ping = await postJson('/api/v1/player/chat', { room: 'agents', text: '@' + expectedName + ' 在吗' })
        assert(ping.data.chat.targetAgentId === agentId, 'character id shadowed by another profile: ' + JSON.stringify(ping.data))
        const nickname = await postJson('/api/v1/player/chat', { room: 'agents', text: '@' + nicknames[expectedName] + ' 在吗' })
        assert(nickname.data.chat.targetAgentId === agentId, 'character nickname misrouted for ' + expectedName + ': ' + JSON.stringify(nickname.data.chat))
      }

      // Verify character mod pawns obey dynamic healthScale adjustment from Mod Settings (no longer hardcoded to 30x)
      await postJson('/api/v1/test/multipliers', { healthScale: 7.5 })
      const resized = await Promise.all(expectedBindings.map((eb) => getJson(`/api/v1/agents/${encodeURIComponent(eb.agentId)}`)))
      for (const r of resized) {
        const hs = r.data?.agent?.pawn?.healthScale
        assert(Math.abs((hs || 0) - 7.5) < 0.05, `character pawn did not scale to 7.5x: ${JSON.stringify(r.data?.agent?.pawn)}`)
      }
      await postJson('/api/v1/test/multipliers', { healthScale: 30.0 })

      // Verify RimAgent single base rule + character-mod opt-in policy:
      // 1) By default (keepMultipliersWhenUnbound=false), unbinding reverts the character pawn to 1x.
      // 2) When the character mod sets keepMultipliersWhenUnbound=true, the unbound pawn keeps 30x.
      // 3) Setting it back to false reverts the unbound pawn to 1x again.
      const primary = expectedBindings[0]
      const primaryBefore = (await getJson(`/api/v1/agents/${encodeURIComponent(primary.agentId)}`)).data?.agent
      const charPawnId = primaryBefore?.pawn?.thingId
      const charId = primary.expectedName
      assert(charPawnId, 'primary character pawn thingId missing')
      const charDef = data.characters.find((c) => c.characterId === charId)
      assert(charDef && charDef.keepMultipliersWhenUnbound === false, `expected default keepMultipliersWhenUnbound=false: ${JSON.stringify(charDef)}`)

      const aliases = (await getJson('/api/v1/colony')).data.colony.agents
        .filter(a => a.pawnThingId === charPawnId && a.agentId !== primary.agentId)
      assert(aliases.every(a => a.agentId === charId), 'unrelated slot bound to primary: ' + JSON.stringify(aliases))
      const unbindRes = await postJson('/api/v1/agents/unbind', { agentId: primary.agentId })
      assert(unbindRes.data.ok, `unbind ${primary.agentId} failed`)
      for (const a of aliases) {
        const stillBound = (await getJson('/api/v1/agents/' + a.agentId)).data.agent.pawn
        assert(stillBound.thingId === charPawnId && Math.abs(stillBound.healthScale - 30) < 0.05,
          'remaining alias lost multipliers')
        assert((await postJson('/api/v1/agents/unbind', { agentId: a.agentId })).data.ok, 'alias unbind')
      }
      const pawnsAfterUnbind = (await getJson('/api/v1/pawns?detailed=true')).data.pawns
      const charAfterUnbind = pawnsAfterUnbind.find((p) => p.thingId === charPawnId)
      assert(charAfterUnbind && Math.abs((charAfterUnbind.healthScale || 0) - 1.0) < 0.05,
        `character pawn with default policy did not revert to 1x on unbind: ${JSON.stringify(charAfterUnbind)}`)

      const optInRes = await postJson('/api/v1/test/character-policy', { characterId: charId, keepMultipliersWhenUnbound: true })
      assert(optInRes.data.ok && optInRes.data.character?.keepMultipliersWhenUnbound === true,
        `opt-in character policy failed: ${JSON.stringify(optInRes.data)}`)
      const pawnsAfterOptIn = (await getJson('/api/v1/pawns?detailed=true')).data.pawns
      const charAfterOptIn = pawnsAfterOptIn.find((p) => p.thingId === charPawnId)
      assert(charAfterOptIn && Math.abs((charAfterOptIn.healthScale || 0) - 30.0) < 0.05,
        `character pawn with keepMultipliersWhenUnbound=true did not retain 30x: ${JSON.stringify(charAfterOptIn)}`)

      const optOutRes = await postJson('/api/v1/test/character-policy', { characterId: charId, keepMultipliersWhenUnbound: false })
      assert(optOutRes.data.ok && optOutRes.data.character?.keepMultipliersWhenUnbound === false,
        `opt-out character policy failed: ${JSON.stringify(optOutRes.data)}`)
      const pawnsAfterOptOut = (await getJson('/api/v1/pawns?detailed=true')).data.pawns
      const charAfterOptOut = pawnsAfterOptOut.find((p) => p.thingId === charPawnId)
      assert(charAfterOptOut && Math.abs((charAfterOptOut.healthScale || 0) - 1.0) < 0.05,
        `character pawn reverted to false did not drop back to 1x: ${JSON.stringify(charAfterOptOut)}`)

      const rebindRes = await postJson('/api/v1/agents/bind', { agentId: primary.agentId, pawn: charPawnId })
      assert(rebindRes.data.ok && Math.abs((rebindRes.data.agent?.pawn?.healthScale || 0) - 30.0) < 0.05,
        `rebind character pawn did not restore 30x: ${JSON.stringify(rebindRes.data)}`)
    })
  }

  await test('Reject unsafe or invalid targets across remaining actions and verify work reset', async () => {
    const missing = { thingId: 'ci-missing-thing', targetId: 'ci-missing-pawn' }
    const human = { targetId: firstPawn.thingId }
    const outside = { x: -1, z: -1 }
    const unbound = { agentId: 'ci-unbound' }
    const debugStatus = async () => (await postJson('/api/v1/actions', { action: 'debug_status', agentId: 'ci-agent' })).data
    const status = await debugStatus()
    assert(status.ok && typeof status.data.devMode === 'boolean' && typeof status.data.permanentlyDisabled === 'boolean',
      'missing developer mode status')
    const modePreview = (await postJson('/api/v1/actions', { action:'debug_set_mode', agentId:'ci-agent', enabled:!status.data.devMode, preview:true })).data
    assert(modePreview.ok && modePreview.data.preview && (await debugStatus()).data.devMode === status.data.devMode, 'preview changed developer mode')
    const modeResult = (await postJson('/api/v1/actions', { action: 'debug_set_mode', agentId: 'ci-agent',
      mapId: firstPawn.mapId, enabled: status.data.devMode })).data
    assert(modeResult.ok && modeResult.data.mapId === firstPawn.mapId && modeResult.data.devMode === status.data.devMode &&
      modeResult.data.consoles?.every(c => c.mapId === firstPawn.mapId) &&
      (!modeResult.data.console || modeResult.data.console.mapId === firstPawn.mapId),
      'unexpected map in debug_set_mode: ' + JSON.stringify(modeResult))
    const dialog = (await postJson('/api/v1/actions', { action: 'inspect_dialog', agentId: 'ci-agent' })).data
    assert(dialog.data?.state !== 'open' && !dialog.data?.options?.length, 'must not expose arbitrary player windows')
    const cases = [
      ['debug_build', { def: 'CommsConsole', ...outside, preview: true }, /bounds|outside/],
      ['stockpile_settings', {zoneId: -1}, /zone|stockpile/i],
      ['debug_set_mode', { enabled: 'invalid' }, /enabled must be (a )?boolean/],
      ['debug_build_comms', { ...outside, preview: true }, /out of bounds/],
      ['exec_dialog', { dialogId: 'ci-expired', index: 0, labelKeyword: 'missing' }, /dialog|interact|menu|window/i],
      ['haul_to', { ...missing, ...outside }, /destination cell invalid/],
      ['wear_apparel', missing, /no reachable apparel/],
      ['drop_apparel', { keyword: 'ci-missing-apparel' }, /not wearing apparel/],
      ['drop_inventory', missing, /not found in pawn inventory/],
      ['eat_food', unbound, /no pawn bound/],
      ['sleep_in_bed', unbound, /no pawn bound/],
      ['rescue_colonist', missing, /no downed/],
      ['tend_colonist', missing, /no colonist/],
      ['exec_menu', missing, /not found/],
      ['connect_power', { x1: -1, z1: -1, x2: 0, z2: 0 }, /out of bounds/],
      ['designate', { ...outside, kind: 'Deconstruct' }, /out of bounds/],
      ['flick', missing, /not found/],
      ['hunt', human, /not a huntable wild animal/],
      ['equip_weapon', missing, /no reachable weapon/],
      ['drop_weapon', unbound, /no pawn bound/],
      ['invoke_gizmo', {}, /specify index/],
      ['set_research', { project: 'ci-no-such-research' }, /no currently startable/],
      ['forbid_area', outside, /out of bounds/],
      ['claim_building', missing, /not found/],
      ['uninstall_building', missing, /not found/],
      ['tame_animal', human, /not a tameable wild animal/],
      ['slaughter_animal', human, /not a tamed colony animal/],
    ]
    const errors = []
    for (const [action, params, reason] of cases) {
      const { data } = await postJson('/api/v1/actions', { action, agentId: 'ci-agent', ...params })
      if (data.ok !== false || !reason.test(data.error || '')) errors.push([action, data])
    }
    const after = await debugStatus()
    assert(after.ok && after.data.devMode === status.data.devMode &&
      after.data.console?.thingId === status.data.console?.thingId, 'invalid debug requests changed the game')
    const implicit = (await postJson('/api/v1/actions', { action: 'reset_work', agentId: 'ci-agent' })).data
    assert(!implicit.ok, 'implicit global reset accepted')
    const reset = (await postJson('/api/v1/actions', { action: 'reset_work', priority: 3, agentId: 'ci-agent' })).data
    assert(reset.ok && reset.data.updated > 0, 'reset_work: ' + JSON.stringify(reset))
    const snapshot = (await getJson('/api/v1/agents/ci-agent')).data.agent.pawn
    assert(!snapshot.drafted && snapshot.workPriorities.Construction === 3, 'work reset or draft state mismatch')
    assert(!errors.length, 'unexpected action results: ' + JSON.stringify(errors))
  })
  if (process.env.E2E_BILLS === '1') {
    await test('All 54 distinct action handlers answered (includes explicit refusals)', async () => {
      console.log('[ACTIONS] ' + JSON.stringify(Object.fromEntries([...actionResults].sort())))
      assert(actionResults.size === 54, 'unexpected number of exercised actions: ' + actionResults.size)
    })
  }

  await test('DSH replaces old listeners and rejects their receipts without affecting other harnesses', async () => {
    const ac = new AbortController()
    const header = 'X-RimAgent-Dsh-Listener'
    const subscribe = async () => {
      const res = await fetch(BASE + '/api/v1/events/stream', {
        headers: { [header]: 'subscribe' }, signal: AbortSignal.any([ac.signal, AbortSignal.timeout(15000)]),
      })
      const id = res.headers.get(header)
      assert(res.ok && id, 'missing stream id')
      return { [header]: id }
    }
    const check = async (headers, owner) => {
      const { data } = await getJson('/api/v1/harness/desired', headers)
      const slot = data.harnesses.find(h => h.kind === 'dsh')
      assert(slot.configuredEnabled && slot.enabled === owner, 'wrong DSH listener assigned')
      assert(data.harnesses.filter(h => h.kind !== 'dsh').every(h => h.enabled === h.configuredEnabled),
        'DSH stream affected another harness')
      return { agentId: slot.agentId, harnessId: slot.id, conversationId: 'test-listener', sessionId: data.sessionId, wakeId: slot.wakeId }
    }
    try {
      const url = '/api/v1/harness/sessions'
      const report = await check({}, false)
      const first = await subscribe()
      await check(first, true)
      const next = await subscribe()
      assert(next[header] !== first[header], 'stream ids must rotate')
      await check(first, false)
      await check({}, false)
      await check(next, true)
      for (const stale of [{}, first]) {
        assert((await postJson(url, report, stale)).status === 409, 'retired listener could report')
      }
      assert((await postJson(url, { ...report, sessionId: '' }, next)).status === 409, 'missing load accepted')
      assert((await postJson(url, report, next)).status === 409, 'listener registered a session without a pending wake')
    } finally { ac.abort() }
  })

  const signal = key => path.join(process.env.RIMAGENT_DATA_DIR, 'persona-' + key + '.txt')
  async function runProbe(start, finish) {
    writeFileSync(signal(start), '', { flag: 'wx' })
    const until = Date.now() + 45000
    while (Date.now() < until) {
      if (existsSync(signal('error'))) throw new Error(readFileSync(signal('error'), 'utf8'))
      if (existsSync(signal(finish))) return readFileSync(signal(finish), 'utf8')
      await new Promise(r => setTimeout(r, 100))
    }
    throw new Error('Persona probe timeout: ' + finish)
  }
  async function personaRpc(agentId, name = 'rimagent_get_colony') {
    const rpc = await postJson('/mcp?agentId=' + agentId, {
      jsonrpc: '2.0', id: 51, method: 'tools/call', params: { name, arguments: { agentId, timeoutSec: 1 } },
    })
    return JSON.parse(rpc.data.result.content[0].text)
  }

  let persona, preset
  if (process.env.E2E_PERSONA === '1') {
    await test('Native RimTalk persona editor, discard and save, targeted refresh, pawn switch and unbind', async () => {
      preset = (await getJson('/api/v1/characters')).data.characters.find(c => c.characterId === 'gpt').systemPrompt
      const bind = async (agentId, pawn) => {
        const { data } = await postJson('/api/v1/agents/bind', { agentId, pawn })
        assert(data.ok && data.agent.pawn.thingId === pawn, 'binding failed')
        return data.agent
      }
      const initial = await personaRpc('gpt')
      assert(initial.myAgent.systemPrompt === preset, 'missing character preset')
      assert(!initial.colony.characterMods.some(c => c.systemPrompt), 'overview leaked static prompts')
      await personaRpc('persona-other')
      persona = JSON.parse(await runProbe('start', 'ready'))
      if (initial.colony.characterMods.length > 1)
        assert(persona.secondId && persona.secondId !== persona.characterId, 'missing cross-character roll test')
      const events = async id => (await personaRpc(id, 'rimagent_wait_for_event')).events || []
      const changed = e => e.event === 'persona_changed'
      assert((await events('gpt')).some(changed), 'missing save notification')
      const otherEvents = await events('persona-other')
      assert(!otherEvents.some(changed), 'wrong slot notified')
      assert(otherEvents.some(e => e.event === 'heartbeat' && e.data.summary === 'ci-live-heartbeat'),
        'live heartbeat missing')
      const history = (await getJson('/api/v1/memory?limit=200&agentId=persona-other')).data
      assert(history.ok && !history.events.some(e => e.type === 'heartbeat'), 'heartbeat displaced a history row')
      const { characterId, ordinaryId, characterText, ordinaryText } = persona
      assert((await personaRpc('gpt')).myAgent.systemPrompt === characterText, 'MCP ignored edit')
      await bind('persona-alias', characterId)
      assert((await personaRpc('persona-alias')).myAgent.systemPrompt === characterText, 'alias ignored edit')
      const ordinary = await bind('gpt', ordinaryId)
      assert(ordinary.systemPrompt === ordinaryText && !ordinary.characterId, 'original character leaked into ordinary pawn')
      assert((await events('gpt')).some(changed), 'missing switch notification')
      assert((await bind('persona-alt', ordinaryId)).systemPrompt === ordinaryText, 'persona did not follow pawn')
      await postJson('/api/v1/agents/unbind', { agentId: 'gpt' })
      const detached = (await personaRpc('gpt')).myAgent
      assert(!detached.bound && !detached.systemPrompt && !detached.characterId, 'stale persona after unbind')
      assert((await bind('gpt', characterId)).systemPrompt === characterText, 'lost edit after rebind')
      const config = readFileSync(path.join(process.env.RIMAGENT_DATA_DIR, 'config.json'), 'utf8')
      assert(!config.includes(ordinaryText) && !config.includes(characterText.split('\n')[0]), 'copied player text to RimAgent')
    })
  }

  if (process.env.E2E_RELOAD === '1') {
    await test('Same-save reload twice: retire old session, sync once, reject stale reports', async () => {
      const seen = new Set([health.sessionId])
      let previous = health.sessionId
      for (let i = 0; i < 2; ++i) {
        const reload = await postJson('/api/v1/test/reload', {})
        assert(reload.data.ok, 'CI reload refused or save failed')
        let next
        const deadline = Date.now() + 60000
        while (Date.now() < deadline) {
          await new Promise(r => setTimeout(r, 300))
          try {
            const probe = (await getJson('/api/v1/health')).data
            if (probe.inGame && probe.sessionId && !seen.has(probe.sessionId)) { next = probe; break }
          } catch {}
        }
        assert(next?.colonyId === health.colonyId, 'same save did not become ready with a fresh session')
        await new Promise(r => setTimeout(r, 700))
        const slot = (await getJson('/api/v1/harness/desired')).data.harnesses.find(h => h.kind === 'antigravity')
        const stale = await postJson('/api/v1/harness/sessions', {
          sessionId: previous, agentId: slot.agentId, harnessId: slot.id, conversationId: 'obsolete',
        })
        assert(stale.status === 409, 'previous load wrote through')
        const snapshot = (await getJson('/api/v1/harness/desired')).data
        assert(snapshot.sessionId === next.sessionId && snapshot.sessions[slot.agentId]?.conversationId !== 'obsolete',
          'wrong desired load or stale session was persisted')
        const count = (event, id) => sse.events.filter(e => e.event === event && e.data.sessionId === id).length
        assert(count('colony_unloaded', previous) === 1, 'missing or duplicate unload event')
        const unload = sse.events.find(e => e.event === 'colony_unloaded' && e.data.sessionId === previous)
        const loaded = sse.events.find(e => e.event === 'colony_loaded' && e.data.sessionId === next.sessionId)
        assert(unload.data.seq < loaded?.data.seq, 'event sequence went backwards on reload')
        const replay = startSseCollector('ci-replay', { 'Last-Event-ID': String(unload.data.seq) })
        try {
          await new Promise(r => setTimeout(r, 350))
          assert(replay.events.some(e => e.event === 'colony_loaded' && e.data.sessionId === next.sessionId),
            'reconnect after unload missed next colony_loaded')
          assert(!replay.events.some(e => e.data.sessionId === previous), 'previous session replayed')
        } finally { replay.stop() }
        const syncEvents = (await getJson('/api/v1/memory?limit=30')).data.events.filter(e => e.sessionId === next.sessionId && e.type === 'harness_sync')
        assert(count('colony_loaded', next.sessionId) === 1 && count('harness_sync', next.sessionId) === 0 &&
          syncEvents.length === 3 && new Set(syncEvents.map(e => e.data.harnessId)).size === 3,
          'missing or repeated automatic sync after reload')
        assert(snapshot.harnesses.every(h => h.connectionState !== 'connected'), 'previous load leaked online status')
        if (persona) {
          assert((await personaRpc('gpt')).myAgent.systemPrompt === persona.characterText, 'character edit lost on reload')
          assert((await personaRpc('persona-alt')).myAgent.systemPrompt === persona.ordinaryText, 'ordinary edit lost on reload')
          if (persona.secondId) {
            const list = (await getJson('/api/v1/colony')).data.colony.agents
            const second = list.find(a => a.pawnThingId === persona.secondId)
            assert(second && (await personaRpc(second.agentId)).myAgent.systemPrompt === persona.randomText,
              'explicitly saved roll lost on another character')
          }
        }
        previous = next.sessionId
        seen.add(previous)
      }
    })
  }

  if (persona) {
    await test('Clear in RimTalk and read restored preset from RimAgent', async () => {
      assert(await runProbe('clear', 'done') === 'PASS', 'native clear failed')
      assert((await personaRpc('gpt')).myAgent.systemPrompt === preset, 'preset not restored')
      assert((await personaRpc('persona-alt')).myAgent.systemPrompt === persona.ordinaryText, 'cleared another pawn')
    })
  }

  sse.stop()
  console.log(`\n[E2E] Summary: ${passed} passed, ${failed} failed`)
  process.exit(failed > 0 ? 1 : 0)
}

main().catch((err) => {
  console.error('[E2E] Fatal:', err)
  process.exit(1)
})
