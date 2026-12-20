// Real, opt-in test on a disposable copy of 鼠托邦, never the player's save.
// Only this project's packaged RimAgentMcp.exe talks to the running game.
// Set E2E_BRIDGE, RIMAGENT_PORT and RIMAGENT_DATA_DIR to the isolated launch.
// Pass the expected session id to guard against accidental use on a different map.
import assert from 'node:assert/strict'
import { spawn } from 'node:child_process'
import { createInterface } from 'node:readline'
import { setTimeout as delay } from 'node:timers/promises'

let [sessionId] = process.argv.slice(2)
const { E2E_BRIDGE, RIMAGENT_PORT, RIMAGENT_DATA_DIR } = process.env
assert(E2E_BRIDGE && RIMAGENT_DATA_DIR && /^\d{4,5}$/.test(RIMAGENT_PORT))
const isolated = sessionId === '--isolated-autostart' && RIMAGENT_PORT === '28447' && /[\\/]decision-refactor[\\/]mouse-\d+[\\/]RimAgent$/.test(RIMAGENT_DATA_DIR)
assert(isolated || /^[a-f0-9]{32}$/.test(sessionId))
const child = spawn(E2E_BRIDGE, [], {
  windowsHide: true, stdio: ['pipe', 'pipe', 'inherit'],
  env: { ...process.env, RIMAGENT_ID: 'gpt', RIMAGENT_URL: 'http://127.0.0.1:' + RIMAGENT_PORT },
})
const replies = createInterface({ input: child.stdout })[Symbol.asyncIterator]()
let seq = 0
async function rpc(method, params) {
  const id = ++seq
  child.stdin.write(JSON.stringify({ jsonrpc: '2.0', id, method, params }) + '\n')
  const reply = JSON.parse((await replies.next()).value)
  assert.equal(reply.id, id)
  assert.equal(reply.error, undefined)
  return reply.result
}
async function raw(tool, args = {}) {
  const result = await rpc('tools/call', { name: 'rimagent_' + tool, arguments: args })
  return JSON.parse(result.content[0].text)
}
async function guard() {
  const h = await raw('health')
  assert(h.ok && h.inGame && h.sessionId === sessionId && h.colonyName === '鼠托邦', JSON.stringify(h))
}
async function call(tool, args, reject) {
  await guard()
  const r = await raw(tool, args)
  if (reject) {
    assert.equal(r.ok, false, JSON.stringify(r))
    assert.match(r.error, reject)
    console.log('Rejected', args.action, r.error)
    return
  }
  if (r.ok === false) throw Error(r.error)
  return r.data ?? r
}
const debug = (action, args = {}, reject) => call('debug', { action, ...args }, reject)
const status = thingId => debug('debug_status', thingId ? {thingId} : {})
const pawn = (action, args = {}, reject) => call('pawn', { action, ...args }, reject)
const colony = (action, args = {}, reject) => call('colony', { action, ...args }, reject)
const self = async () => (await call('get_colony')).myAgent.pawn
async function until(fn, description, ms = 30000) {
  const end = Date.now() + ms
  do {
    const result = await fn()
    if (result) return result
    await delay(400)
  } while (Date.now() < end)
  throw Error('Timed out waiting for ' + description)
}

async function testAbility() {
  const original = (await call('get_colony')).myAgent
  const casters = (await call('list_pawns')).pawns.filter(p => ['珂莉姆', '柯莉姆'].includes(p.name))
  assert.equal(casters.length,1,'expected exactly one caster in the QA save')
  const [k] = casters
  assert(original.pawn && !original.pawn.drafted && k && k.mapId === 37 && !k.drafted && !k.boundAgentId)
  const bind = args => call('bind_pawn', args)
  const gizmos = async () => (await colony('inspect_gizmos', {thingId:k.thingId})).gizmos
  const ability = g => g.label.includes('鸣霄') && g.kind === 'Command_Ability'
  const toggle = g => g.label.includes('鸣霄') && g.kind === 'toggle'
  const draft = action => call('combat',{action})
  await bind({pawn:k.thingId})
  try {
    assert.equal((await self()).thingId,k.thingId)
    const draftPreview = await call('combat',{action:'draft',preview:true})
    assert(draftPreview.preview && !draftPreview.drafted && draftPreview.requested)
    await call('combat',{action:'retreat',strategy:'away',targetId:'qa-missing-pawn'}, /reference targetId/)
    await call('combat',{action:'attack_melee',targetId:original.pawn.thingId,allowNeutral:true}, /safety_block/)
    assert.equal((await self()).drafted,false,'preview or rejected order changed draft status')
    await draft('draft')
    const movement = await pawn('move_to',{x:115,z:124,preview:true,radius:1,limit:1})
    assert(movement.cells.total>1 && movement.cells.nextOffset===1 && movement.cells.candidates[0].reachable)
    await pawn('move_to',{x:115,z:124})
    await until(async () => {
      const p = await self()
      return p.x===115 && p.z===124 && p.drafted
    }, 'safe casting position')
    const before = await gizmos()
    const g = before.find(ability)
    const t = before.find(toggle)
    assert(g && t && !g.disabled && g.ability.remainingCharges>0 && g.ability.effectRadius<5)
    const cast = (params, reject) => colony('invoke_gizmo',
      {thingId:k.thingId, labelKeyword:g.label, ...params},reject)
    const target = {x:105,z:126}
    await cast({...target,labelKeyword:'鸣霄',preview:true},/ambiguous/)
    await cast({...target,index:g.index,labelKeyword:g.label+'-stale',preview:true}, /no longer matches/)
    await cast({...target,index:t.index,labelKeyword:t.label,preview:true}, /does not accept/)
    await cast({targetId:original.pawn.thingId,index:g.index,preview:true,allowNeutral:true}, /safety_block/)
    await cast({...target,thingId:original.pawn.thingId,index:g.index,preview:true}, /safety_block/)
    const preview = await cast({...target,index:g.index,preview:true})
    assert.equal(preview.ability.def,g.ability.def)
    assert.equal(preview.ability.targeting,'local')
    if (t.invokable) {
      const button = await cast({index:t.index,labelKeyword:t.label,preview:true})
      assert.equal(button.thingId,k.thingId)
    }
    const preflight = await gizmos()
    assert.equal(preflight.find(toggle)?.active,t.active)
    assert.equal(preflight.find(ability)?.ability.lastCastTick,g.ability.lastCastTick)
    assert.equal(preflight.find(ability)?.ability.remainingCharges,g.ability.remainingCharges)
    const map = await call('scan_map',{...target,radius:5})
    assert(map.grid.every(row=>/^\.+$/.test(row)), 'target area must be clear')
    const animals = await call('query',{kind:'animals',limit:100})
    const pawns = (await call('list_pawns')).pawns
    assert(!animals.hasMore && animals.total===animals.animals.length && [...animals.animals,...pawns].every(p=>
      p.spawned === false || (p.mapId!==undefined && p.mapId!==37) || Math.hypot(p.x-target.x,p.z-target.z)>6),
      'pawn or animal in target area')
    const order = await cast({...target,index:g.index})
    assert(order.order?.orderId && (order.queued || order.activated || order.order.state==='pending_verification'))
    const after = await until(async () => {
      const current = await gizmos()
      const a = current.find(ability)?.ability
      assert.equal(current.find(toggle)?.active,t.active)
      return a && a.lastOrder?.orderId === order.order.orderId && a.lastOrder.activated &&
        a.lastCastTick > g.ability.lastCastTick &&
        a.remainingCharges === g.ability.remainingCharges-1 && !a.casting && a
    }, 'one completed cast with a charge spent',10000)
    console.log('Cast',g.label,target,g.ability.remainingCharges,'->',after.remainingCharges,'at',after.lastCastTick)
  } finally {
    const p = await self()
    if (p.thingId === k.thingId) {
      try { if(p.drafted) await draft('undraft') }
      finally {
        await bind({pawn:original.pawn.thingId, displayName:original.displayName, chatColor:original.chatColor})
      }
    }
    assert.equal((await self()).thingId,original.pawn.thingId)
    assert.equal((await call('list_pawns')).pawns.find(p=>p.thingId===k.thingId)?.drafted,false)
  }
}

async function testComms() {
  await debug('debug_set_mode', { agentId: 'other', enabled: true }, /connected agent|agent_id_mismatch/)
  await call('build', { action: 'debug_set_mode', enabled: true }, /dedicated|action is not in rimagent_build/)
  assert.equal((await debug('debug_set_mode', { enabled: false })).devMode, false)
  await debug('debug_build_comms', { x: 139, z: 156, preview: true }, /occupied|footprint/)
  assert.equal((await status()).devMode, false)
  assert.equal((await debug('debug_set_mode', { enabled: true })).devMode, true)
  console.log('Mode off/on, failed preview and tool isolation checks passed')
  // The QA colony has a research room and an outdoor clearing away from the power grid.
  // Only request previews here. The console for the actual call is placed below.
  let offGrid
  for (const [x,z] of [[147,148],[105,126],[108,124],[111,125]]) {
    await guard()
    const check = await raw('debug',{action:'debug_build',def:'CommsConsole',x,z,preview:true})
    if (check.ok && check.data.preview && check.data.hasPowerConnection === false) {
      offGrid = check.data
      break
    }
  }
  assert(offGrid,'off-grid console preview must succeed at a clear site')
  assert.equal((await status()).console,undefined)
  console.log('Off-grid preview accepted',offGrid.x,offGrid.z)
  // This scenario needs power for the call, even though building off-grid is legal.
  let site
  for (const x of [141,140,139,138,137,136,135,142,143]) {
    for (const rot of ['North','South','East','West']) {
      await guard()
      const check = await raw('debug',{action:'debug_build_comms',x,z:151,rot,preview:true})
      if (check.ok && check.data.preview && check.data.hasPowerConnection && check.data.interactionStandable && !check.data.blocksWindTurbine) {
        site = {x,z:151,rot}
        break
      }
    }
    if (site) break
  }
  assert(site, 'no safe site with a nearby power connection')
  assert.equal((await debug('debug_build_comms', {...site, preview:true})).hasPowerConnection, true)
  const built = await debug('debug_build_comms', site)
  console.log('Built', built)
  assert(built.thingId)
  await debug('debug_build_comms', {...site, preview:true}, /occupied|footprint/)
  const consoleState = await until(async () => {
    const c = (await status(built.thingId)).console
    return c?.thingId === built.thingId && c.usable && c.powered && c
  }, 'powered comms console', 45000)
  console.log('Powered', consoleState)
  const {thingId} = consoleState
  const menuCell = {thingId, x:consoleState.x, z:consoleState.z}
  await pawn('inspect_menu',{...menuCell,x:consoleState.x+1},/no longer at/)
  const calls = (await pawn('inspect_menu', menuCell)).options.filter(o => o.factionDef === 'OutlanderRoughPig')
  assert.equal(calls.length, 1)
  const target = calls[0]
  console.log('Selected',target)
  assert(!target.disabled && target.commTargetId)
  const option = {...menuCell, index:target.index, labelKeyword:target.label, commTargetId:target.commTargetId}
  await pawn('exec_menu',{...menuCell,index:target.index,preview:true}, /labelKeyword/)
  await pawn('exec_menu',{...option,labelKeyword:target.label+'-stale',preview:true}, /option changed/)
  const contactPreview = await pawn('exec_menu',{...option,preview:true})
  assert(contactPreview.preview && contactPreview.commTargetId===target.commTargetId)
  await pawn('exec_menu',{...option,commTargetId:'qa-stale-contact'}, /unambiguous target|target changed/)
  const started = await pawn('exec_menu',option)
  assert.equal(started.commTargetId,target.commTargetId)
  assert(['open','pending'].includes(started.state), JSON.stringify(started))
  console.log('Order',started)
  const greeting = await until(async () => {
    const r = await pawn('inspect_dialog')
    return r.state === 'open' && r.interactive && r
  }, 'the faction to answer')
  console.log('Answer',greeting)
  assert(greeting.text && greeting.factionDef===target.factionDef && greeting.factionName===target.factionName)
  assert.equal(greeting.commTargetId,target.commTargetId)
  const devOptions = greeting.options.filter(o=> /debug|调试/i.test(o.label))
  assert(devOptions.length > 0 && devOptions.every(o=>o.debug && !o.blockedReason), 'in-game developer options should remain available')
  const quit = greeting.options.find(o => o.disconnect && o.resolveTree && !o.hasAction && !o.hasLink && !o.disabled)
  assert(quit)
  const pick = {dialogId:greeting.dialogId,index:quit.index,labelKeyword:quit.label}
  await pawn('exec_dialog', {...pick,dialogId:'stale'}, /stale/)
  const closePreview = await pawn('exec_dialog',{...pick,preview:true})
  assert(closePreview.preview && closePreview.disconnect)
  const closed = await pawn('exec_dialog',pick)
  console.log('Ended',closed)
  assert.equal(closed.state,'closed')
  assert.equal(closed.goodwill,greeting.goodwill)
  await pawn('exec_dialog',pick,/interaction|dialog/i)
  assert.equal(closed.goodwill,target.goodwill)
}

try {
  await rpc('initialize', {protocolVersion:'2025-03-26', capabilities:{}, clientInfo:{name:'rimagent-qa',version:'1'}})
  const tools = (await rpc('tools/list',{})).tools
  assert(tools.some(t=>t.name==='rimagent_debug'))
  if (isolated) {
    const health = await until(async () => {
      const h = await raw('health')
      return h.ok && h.inGame && h
    }, 'RimAgent QA connection', 180000)
    assert.equal(health.colonyId, 'b4abb8cba45ad496')
    assert.equal(health.colonyName, '鼠托邦')
    sessionId = health.sessionId
    assert(/^[a-f0-9]{32}$/.test(sessionId))
  }
  await guard()
  const {colony:save} = await call('get_colony')
  await call('memory',{limit:15})
  assert(save.mapId===37 && !save.paused && !save.threatCount)
  const current = await status()
  assert(!current.permanentlyDisabled && typeof current.devMode === 'boolean' && !current.console,
    'requires a fresh test copy with developer mode available')
  try {
    await testAbility()
    await testComms()
  } finally {
    if ((await status()).devMode !== current.devMode)
      await debug('debug_set_mode',{enabled:current.devMode})
    assert.equal((await status()).devMode,current.devMode)
  }
  console.log('PASS both scenarios via RimAgent MCP',sessionId)
} finally {
  child.stdin.end()
}
