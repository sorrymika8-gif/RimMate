// Run with node --test tests/gameplay-contract.test.mjs. No RimWorld process,
// installed client, real save, or external service is used.
import assert from 'node:assert/strict'
import { spawn } from 'node:child_process'
import { readFileSync } from 'node:fs'
import { createServer } from 'node:http'
import { once } from 'node:events'
import { createInterface } from 'node:readline'
import { test } from 'node:test'
import { fileURLToPath } from 'node:url'

const file = path => new URL('../' + path, import.meta.url)
const read = path => readFileSync(file(path), 'utf8')
const catalog = read('RimAgent/Source/Transport/McpToolCatalog.cs')
const quoted = s => Array.from(s.matchAll(/"([\w]+)"/g), m => m[1])
const sorted = a => [...a].sort()
const native = new Map()
// Compare the declared types, enum members, required names and read-only hints.
// The native bridge and HTTP endpoint compile the same catalog.
for (const section of catalog.split(/\bToolDef\(\s*"/).slice(1)) {
  const name = section.split('"')[0]
  const props = {}
  for (const [, key, type, rest] of section.matchAll(/\{\s*"(\w+)", Prop\("(\w+)"([^\r\n]*)/g)) {
    const values = rest.match(/new string\[\] \{([^}]+)\}/)
    props[key] = { type, enum: values ? quoted(values[1]) : undefined, items: rest.match(/Prop\("(\w+)"\)/)?.[1] }
  }
  const required = section.match(/^\s*new string\[\] \{([^}]+)\}/m)
  native.set(name, { props, required: required ? quoted(required[1]) : [], readOnly: /^\s*true,\s*$/m.test(section) })
}

test('every action and query in the native catalog reaches a game handler and vice versa', () => {
  const actions = Array.from(read('RimAgent/Source/Actions/ActionRouter.cs')
    .matchAll(/(?:case |action == )"(\w+)"/g), m => m[1])
  const kinds = Array.from(read('RimAgent/Source/Perception/ColonyQuery.cs')
    .matchAll(/"(\w+)" => Query/g), m => m[1])
  const entries = [...native.values()].flatMap(t => t.props.action?.enum || [])
  assert.deepEqual(sorted(actions), sorted([...entries, 'say', 'prioritize']))
  assert.deepEqual(sorted(kinds), sorted(native.get('rimagent_query').props.kind.enum))
  assert.equal(actions.length, 54)
  assert.equal(kinds.length, 10)
})

async function start(t, agentId, multiple = false) {
  const character = { characterId: 'one', preferredAgentId: 'one', systemPrompt: 'Unique fixture persona' }
  const characters = multiple ? [character, { characterId: 'two', preferredAgentId: 'two', systemPrompt: 'Other fixture persona' }] : [character]
  const agent = { agentId, bound: true, pawn: { thingId: 'pawn-A' }, systemPrompt: 'Edited by player' }
  const paths = [], writes = [], streams = []
  const server = createServer(async (req, res) => {
    const path = new URL(req.url, 'http://127.0.0.1').pathname
    paths.push(req.url)
    if (path === '/api/v1/events/stream') {
      streams.push(res)
      res.writeHead(200, { 'content-type': 'text/event-stream' })
      res.write('event: connected\r\ndata: {"sessionId":"first"}\r\n\r\n')
      return
    }
    if (req.method === 'POST') {
      let body = ''
      for await (const chunk of req) body += chunk
      writes.push(JSON.parse(body))
    }
    res.writeHead(200, { 'content-type': 'application/json' })
    if (path === '/api/v1/agents/' + agentId) return res.end(JSON.stringify({ ok: true, agent }))
    res.end(JSON.stringify(path === '/api/v1/characters' ? { characters } : { ok: true }))
  })
  server.listen(0, '127.0.0.1')
  await once(server, 'listening')
  const child = spawn(process.execPath, [fileURLToPath(file('RimAgentMCP/server.js'))], {
    env: { ...process.env, USERPROFILE: '', RIMAGENT_ID: agentId, RIMAGENT_URL: 'http://127.0.0.1:' + server.address().port },
    windowsHide: true,
  })
  t.after(() => {
    child.kill()
    server.close()
    server.closeAllConnections()
  })
  const replies = createInterface({ input: child.stdout })[Symbol.asyncIterator]()
  let seq = 0
  async function rpc(method, params) {
    const id = ++seq
    child.stdin.write(JSON.stringify({ jsonrpc: '2.0', id, method, params }) + '\n')
    const { value } = await replies.next()
    const msg = JSON.parse(value)
    assert.equal(msg.id, id)
    assert.equal(msg.error, undefined)
    return msg.result
  }
  const call = async (name, args = {}) => JSON.parse((await rpc('tools/call', { name, arguments: args })).content[0].text)
  const init = await rpc('initialize')
  await call('rimagent_health')
  assert.equal(streams.length, 1)
  return { paths, writes, streams, stream: streams[0], call, rpc, init, agent }
}

test('Node stdio and native catalog expose the same 19 tools and parameters', { timeout: 10000 }, async t => {
  const { rpc, init, paths, writes, call } = await start(t, 'one')
  assert.doesNotMatch(init.instructions, /Unique fixture persona/)
  assert.match(init.instructions, /myAgent\.systemPrompt/)
  assert.match(init.instructions, /persona_changed/)
  assert.equal(paths.includes('/api/v1/characters'), false)
  assert.equal(init.serverInfo.version, catalog.match(/ServerVersion = "([^"]+)"/)[1])
  const { tools } = await rpc('tools/list')
  assert.equal(tools.length, 19)
  assert.deepEqual(sorted(tools.map(x => x.name)), sorted(native.keys()))
  const debug = tools.find(t => t.name === 'rimagent_debug').inputSchema
  assert.deepEqual(sorted(Object.keys(debug.properties)), ['action', 'agentId', 'def', 'enabled', 'mapId', 'preview', 'rot', 'stuff', 'stuffPolicy', 'thingId', 'x', 'z'])
  assert.deepEqual(debug.required, ['action'])
  for (const { name, inputSchema, annotations } of tools) {
    const { props, required, readOnly } = native.get(name)
    const actual = {}
    for (const [key, def] of Object.entries(inputSchema.properties)) {
      actual[key] = { type: def.type, enum: def.enum, items: def.items?.type }
    }
    assert.deepEqual(actual, props, name)
    assert.deepEqual(inputSchema.required || [], required, name)
    assert.equal(annotations.readOnlyHint, readOnly, name)
    assert.equal(annotations.destructiveHint, !readOnly && !['rimagent_wait_for_event','rimagent_say'].includes(name), name)
  }
  const bill = { action: 'remove_bill', index: 2, workbenchId: 'test', recipe: 'fixture' }
  await call('rimagent_craft', bill)
  assert.equal(paths.at(-1), '/api/v1/actions')
  assert.deepEqual(writes.at(-1), { ...bill, agentId: 'one' })
})

test('targeting and follow-up dialogue survive stdio; debug actions are isolated', { timeout: 10000 }, async t => {
  const { call, writes } = await start(t, 'one')
  for (const [name, args] of [
    ['rimagent_colony', { action: 'invoke_gizmo', thingId: 'pawn', index: 7, x: 108, z: 115 }],
    ['rimagent_pawn', { action: 'exec_dialog', dialogId: 'current', index: 3, labelKeyword: '断开连接' }],
    ['rimagent_debug', { action: 'debug_status' }],
    ['rimagent_debug', { action: 'debug_set_mode', enabled: true }],
    ['rimagent_debug', { action: 'debug_build_comms', preview: true, x: 42, z: 42 }],
    ['rimagent_debug', { action: 'debug_build_comms', x: 42, z: 42 }],
    ['rimagent_debug', { action: 'debug_build_comms', x: 48, z: 42, rot: 'North' }],
  ]) {
    assert.equal((await call(name, args)).ok, true)
    assert.deepEqual(writes.at(-1), { ...args, agentId: 'one' })
  }
  const before = writes.length
  assert.equal((await call('rimagent_build', { action: ' Debug_set_mode ', enabled: true })).ok, false)
  assert.equal((await call('rimagent_debug', { action: 'move_to' })).ok, false)
  assert.equal((await call('rimagent_debug', { action: 'debug_status', agentId: 'two' })).ok, false)
  assert.equal(writes.length, before)
})

test('current pawn, edits, cleared role and unbind survive Node stdio without static instructions', { timeout: 10000 }, async t => {
  const { agent, call, stream, paths } = await start(t, 'one')
  const current = async () => (await call('rimagent_get_colony')).myAgent
  assert.deepEqual(await current(), agent)
  agent.systemPrompt = 'New text from either RimTalk entry'
  stream.write('event: persona_changed\ndata: {"sessionId":"first","seq":1}\n\n')
  const batch = await call('rimagent_wait_for_event', { timeoutSec: 2 })
  assert.equal(batch.events[0].event, 'persona_changed')
  assert.deepEqual(await current(), agent)
  agent.pawn = { thingId: 'pawn-B' }
  agent.systemPrompt = ''
  assert.deepEqual(await current(), agent)
  Object.assign(agent, { pawn: null, bound: false })
  assert.deepEqual(await current(), agent)
  assert.equal(paths.filter(path => path === '/api/v1/agents/one').length, 4)
  assert.equal(paths.includes('/api/v1/characters'), false)
})

test('default stays unassigned when two installed roles have their own names', { timeout: 10000 }, async t => {
  const { init } = await start(t, 'default', true)
  assert.doesNotMatch(init.instructions, /fixture persona/)
})

test('an explicit slot receives edits between its first pawn lookup and event wait', { timeout: 10000 }, async t => {
  const { paths, streams, call } = await start(t, 'one')
  const other = { agentId: 'two' }
  await call('rimagent_get_colony', other)
  assert.ok(paths.includes('/api/v1/events/stream?agentId=two'))
  streams[1].write('event: persona_changed\ndata: {"sessionId":"first","seq":1}\n\n')
  const batch = await call('rimagent_wait_for_event', { ...other, timeoutSec: 2 })
  assert.equal(batch.agentId, other.agentId)
  assert.equal(batch.events[0].event, 'persona_changed')
  assert.equal((await call('rimagent_health')).bufferedEvents, 0)
})

test('an unrelated agent receives no persona, and reloading discards stale messages', { timeout: 10000 }, async t => {
  const { stream, call, init } = await start(t, 'unrelated')
  assert.doesNotMatch(init.instructions, /Unique fixture persona/)
  const emit = (event, sessionId, seq) => 'event: ' + event + '\r\ndata: ' + JSON.stringify({ sessionId, seq }) + '\r\n\r\n'
  stream.write(emit('player_chat', 'first', 1) + emit('colony_unloaded', 'first', 2) +
    emit('colony_loaded', 'next', 3) + emit('player_chat', 'first', 4) + emit('player_chat', 'next', 5))
  const batch = await call('rimagent_wait_for_event', { timeoutSec: 2 })
  assert.equal(batch.triggered, true)
  assert.deepEqual(batch.events.map(e => e.data.seq), [3, 5])
  stream.end()
  for (let i = 0; i < 20; ++i) {
    if (!(await call('rimagent_health')).sseConnected) return
    await new Promise(resolve => setTimeout(resolve, 10))
  }
  assert.fail('a clean SSE EOF must mark the channel disconnected')
})
