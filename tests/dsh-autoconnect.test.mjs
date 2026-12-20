// Run with node --test tests/dsh-autoconnect.test.mjs. No DSH, disk writes or live HTTP.
import assert from 'node:assert/strict'
import fs from 'node:fs'
import path from 'node:path'
import { test } from 'node:test'
import { apply } from '../RimAgentMCP/dsh-autoconnect.mjs'

const slot = { id: 'dsh-main', kind: 'dsh', enabled: true, agentId: 'deepseek', wakeId: 'wake1' }
const existing = { agentId: 'deepseek', harnessId: slot.id, conversationId: 'chat1', state: 'resumed' }
const receipt = { ...existing, sessionId: 'load1', wakeId: slot.wakeId }
const dedicatedPath = path.resolve('simulated', 'RimAgent', 'dsh-workspace')
const managedConfig = { workspacePath: dedicatedPath, createRimAgentWorkspace: true }

async function start(t, initial = {}, config = {}) {
  const desired = {
    ok: true, autoStartHarness: true, inGame: false, colonyId: 'home', sessionId: 'load1',
    harnesses: [{ ...slot }], sessions: {}, ...initial,
  }
  const prompts = [], reports = [], warnings = [], reportResults = [], items = [], listenerIds = []
  const createRequests = [], renames = [], workspaceWrites = [], lookups = []
  const workspace = { id: 'ws', sessionIds: [] }
  workspace.attachSession = sid => workspaceWrites.push(['attach', sid])
  const registry = {
    resolveByPath: p => { lookups.push(p); return workspace },
    list: () => [{ id: 'personal', sessionIds: [] }, workspace],
    create: p => { workspaceWrites.push(['create', p]); return workspace },
  }
  let now = 100000, creates = 0, dispose, deliver
  const controller = {
    async list() { return { items } },
    async create(req) {
      createRequests.push(req)
      const sessionId = 'chat' + (++creates)
      workspace.sessionIds.push(sessionId)
      items.push({ sessionId })
      return { sessionId }
    },
    async prompt(req) { prompts.push(req) },
    async rename({ sessionId, title }) {
      renames.push(sessionId)
      items.find(it => it.sessionId === sessionId).title = title
    },
  }
  const ctx = {
    on(event, cb) { if (event === 'dispose') dispose = cb },
    sessionController: controller,
    workspaceRegistry: registry,
    agents: new Map(),
  }

  // Reaching read() means the previous event, including all awaited calls, has finished.
  let ready = Promise.withResolvers()
  const reader = {
    read: () => new Promise(resolve => {
      deliver = resolve
      ready.resolve()
    }),
  }
  const send = async (event, data = {}, advance = 0) => {
    now += advance
    ready = Promise.withResolvers()
    const frame = `event: ${event}\ndata: ${JSON.stringify(data)}\n\n`
    deliver({ done: false, value: new TextEncoder().encode(frame) })
    await ready.promise
  }
  const wake = (event = 'harness_sync', overrides = {}, advance = 0) => {
    const { id, agentId, wakeId } = desired.harnesses[0]
    return send(event, {
      sessionId: desired.sessionId, colonyId: desired.colonyId, agentId, targetAgentIds: [agentId],
      data: { harnessId: id, agentId, wakeId }, ...overrides,
    }, advance)
  }
  t.mock.method(Date, 'now', () => now)
  t.mock.method(fs, 'mkdirSync', p => workspaceWrites.push(['mkdir', p]))
  t.mock.method(fs, 'existsSync', () => false)
  t.mock.method(console, 'warn', (...args) => warnings.push(args))
  t.mock.method(globalThis, 'fetch', async (url, options) => {
    const header = 'X-RimAgent-Dsh-Listener'
    listenerIds.push(options.headers?.[header])
    if (url.endsWith('/events/stream')) return {
      ok: true, headers: new Headers({ [header]: 'listener-1' }), body: { getReader: () => reader },
    }
    if (url.endsWith('/harness/desired')) return { ok: true, json: () => structuredClone(desired) }
    if (url.endsWith('/harness/sessions')) {
      const report = JSON.parse(options.body)
      reports.push(report)
      const result = reportResults.shift()
      if (result instanceof Error) throw result
      // Persist the binding like the game. Keep the wake visible to exercise
      // client deduplication even when the desired snapshot lags the receipt.
      if (result?.ok !== false) {
        const { wakeId, ...binding } = report
        desired.sessions[report.agentId] = binding
      }
      return { ok: true, json: () => result ?? { ok: true } }
    }
    throw new Error('Unexpected fetch')
  })
  apply(ctx, { rimagentUrl: 'https://rimagent.invalid', workspacePath: '/fake/workspace', ...config })
  t.after(() => {
    dispose()
    deliver?.({ done: true })
    assert.deepEqual(workspaceWrites, [], 'the plugin may not create or change workspaces')
  })
  await ready.promise
  return { desired, send, wake, controller, prompts, reports, reportResults, warnings, items, workspace, listenerIds,
    registry, createRequests, renames, lookups, get creates() { return creates } }
}

test('Bootstrap and resume read the current pawn and ignore stale character hints', async t => {
  const legacy = { ...slot, targetPawnHint: 'old-pawn', characterDisplayName: 'old-name', systemPrompt: 'old-persona' }
  const sim = await start(t, { harnesses: [legacy] })
  sim.desired.inGame = true
  await sim.wake()
  sim.desired.sessionId = 'load2'
  await sim.wake()
  assert.deepEqual(sim.reports.map(r => r.state), ['created', 'resumed'])
  for (const { content } of sim.prompts) {
    const { text } = content[0]
    assert.match(text, /rimagent_get_colony\(agentId="deepseek"\)/)
    assert.match(text, /myAgent\.systemPrompt/)
    assert.match(text, /persona_changed/)
    assert.doesNotMatch(text, /old-(?:name|pawn|persona)|rimagent_bind_pawn/)
  }
})

test('Explicit setup registers only the game-created directory once and reuses its session', async t => {
  const sim = await start(t, {}, managedConfig)
  const registrations = []
  t.mock.method(fs, 'lstatSync', p => ({ isDirectory: () => p === dedicatedPath }))
  t.mock.method(fs, 'realpathSync', p => p)
  sim.registry.resolveByPath = () => registrations.length ? sim.workspace : null
  sim.registry.create = (dir, name) => {
    registrations.push({ dir, name })
    return sim.workspace
  }
  sim.desired.inGame = true
  await sim.wake()
  sim.desired.sessionId = 'load2'
  await sim.wake()
  assert.deepEqual(registrations, [{ dir: dedicatedPath, name: 'RimAgent' }])
  assert.deepEqual(sim.createRequests, [{ workspaceId: 'ws' }])
  assert.deepEqual(sim.reports.map(r => r.state), ['created', 'resumed'])
  assert.deepEqual(sim.warnings, [])
})

for (const [label, config] of [
  ['manual', { workspacePath: dedicatedPath }],
  ['string flag', { ...managedConfig, createRimAgentWorkspace: 'true' }],
  ['relative path', { ...managedConfig, workspacePath: path.join('RimAgent', 'dsh-workspace') }],
  ['personal directory', { ...managedConfig, workspacePath: path.resolve('personal', 'dsh-workspace') }],
  ['different child', { ...managedConfig, workspacePath: path.resolve('RimAgent', 'other') }],
]) {
  test(`No workspace registration for ${label}`, async t => {
    const sim = await start(t, {}, config)
    const lookup = t.mock.method(fs, 'lstatSync', () => ({ isDirectory: () => true }))
    t.mock.method(fs, 'realpathSync', p => p)
    sim.registry.resolveByPath = () => null
    sim.desired.inGame = true
    await sim.wake()
    assert.equal(lookup.mock.callCount(), 0)
    assert.equal(sim.creates, 0)
    assert.equal(sim.warnings.length, 1)
  })
}

test('Explicit setup rejects missing, non-directory and linked paths, with no personal workspace fallback', async t => {
  const sim = await start(t, {}, managedConfig)
  let mode
  t.mock.method(fs, 'lstatSync', () => {
    if (mode === 'missing') throw new Error('ENOENT')
    return { isDirectory: () => mode !== 'file' }
  })
  t.mock.method(fs, 'realpathSync', () => path.resolve('personal'))
  sim.registry.resolveByPath = () => null
  sim.desired.inGame = true
  for (mode of ['missing', 'file', 'junction']) await sim.wake('harness_retry')
  assert.equal(sim.creates, 0)
  assert.equal(sim.warnings.length, 3)
})

test('DSH registry errors or a different project stop setup without unscoped session creation', async t => {
  const sim = await start(t, {}, managedConfig)
  t.mock.method(fs, 'lstatSync', () => ({ isDirectory: () => true }))
  t.mock.method(fs, 'realpathSync', p => p)
  const create = t.mock.method(sim.registry, 'create', () => { throw new Error('busy') })
  sim.desired.inGame = true
  sim.registry.resolveByPath = () => { throw new Error('registry unavailable') }
  await sim.wake()
  sim.registry.resolveByPath = () => ({ id: 'personal', path: path.resolve('personal') })
  await sim.wake('harness_retry')
  sim.registry.resolveByPath = () => null
  await sim.wake('harness_retry')
  assert.equal(create.mock.callCount(), 1)
  assert.equal(sim.creates, 0)
  assert.equal(sim.warnings.length, 3)
})

test('Missing workspace never falls back to a personal project. A configured path can be resolved on retry', async t => {
  const sim = await start(t, {}, { workspacePath: '/custom/AI project', workspaceTitle: 'Do not rename' })
  const resolve = sim.registry.resolveByPath
  sim.desired.inGame = true
  sim.registry.resolveByPath = () => null
  await sim.wake()
  sim.registry.resolveByPath = () => ({ sessionIds: [] })
  await sim.wake('harness_retry')
  assert.equal(sim.creates, 0)
  assert.equal(sim.prompts.length, 0)
  assert.equal(sim.reports.length, 0)
  assert.equal(sim.warnings.length, 2)
  sim.registry.resolveByPath = resolve
  await sim.wake('harness_retry')
  assert.deepEqual(sim.lookups, ['/custom/AI project'])
  assert.deepEqual(sim.createRequests, [{ workspaceId: 'ws' }])
  assert.equal(sim.prompts.length, 1)
})

test('A saved id and a matching title in another workspace cannot take over a personal conversation or blank tab', async t => {
  const sim = await start(t, { colonyName: 'Home', sessions: { deepseek: { ...existing, conversationId: 'other' } } })
  sim.desired.inGame = true
  sim.workspace.sessionIds.push('blank')
  sim.items.push({ sessionId: 'blank', blank: true }, { sessionId: 'other', title: 'RimAgent · Home (deepseek)' })
  await sim.wake()
  assert.deepEqual(sim.createRequests, [])
  assert.deepEqual(sim.renames, [])
  assert.deepEqual(sim.prompts, [])
  assert.equal(sim.warnings.length, 1)
  assert.deepEqual(sim.items[0], { sessionId: 'blank', blank: true })
})

test('Resume a manually renamed saved session without changing its title', async t => {
  const sim = await start(t, { sessions: { deepseek: existing } })
  sim.desired.inGame = true
  sim.workspace.sessionIds.push('chat1')
  sim.items.push({ sessionId: 'chat1', title: 'My colony notes' })
  await sim.wake()
  assert.equal(sim.creates, 0)
  assert.deepEqual(sim.renames, [])
  assert.deepEqual(sim.prompts.map(p => p.sessionId), ['chat1'])
  assert.equal(sim.items[0].title, 'My colony notes')
})

test('An unbound slot never adopts an exact title match, even in its own workspace', async t => {
  const sim = await start(t, { colonyName: 'Home' })
  sim.desired.inGame = true
  sim.registry.archivedSessionIds = ['archived']
  const title = 'RimAgent · Home (deepseek) [home]'
  sim.workspace.sessionIds.push('blank', 'archived', 'own')
  sim.items.push({ sessionId: 'blank', title, blank: true }, { sessionId: 'archived', title, running: true },
    { sessionId: 'other', title, running: true }, { sessionId: 'own', title })
  await sim.wake()
  assert.equal(sim.creates, 1)
  assert.deepEqual(sim.renames, ['chat1'])
  assert.deepEqual(sim.prompts.map(p => p.sessionId), ['chat1'])
  assert.deepEqual(sim.reports, [{ ...receipt, state: 'created' }])
})

test('Invalid slot, blank, archived or unavailable saved IDs do not fall back to a different session', async t => {
  const sim = await start(t, { colonyName: 'Home' })
  sim.desired.inGame = true
  sim.registry.archivedSessionIds = ['archived']
  sim.workspace.sessionIds.push('blank', 'archived', 'chat1')
  sim.items.push({ sessionId: 'blank', blank: true }, { sessionId: 'archived', running: true },
    { sessionId: 'chat1', title: 'RimAgent · Home (deepseek) [home]' })
  for (const override of [{ harnessId: '' }, { harnessId: 'other' }, { conversationId: 'blank' },
    { conversationId: 'archived' }, { conversationId: 'missing' }]) {
    sim.desired.sessions.deepseek = { ...existing, ...override }
    await sim.wake()
  }
  assert.equal(sim.warnings.length, 5)
  assert.equal(sim.creates, 0)
  assert.deepEqual(sim.prompts, [])
  assert.deepEqual(sim.reports, [])
})

test('A saved selection or explicit new session replaces the last delivery, even on the same load', async t => {
  const sim = await start(t, { inGame: true })
  sim.workspace.sessionIds.push('chosen')
  sim.items.push({ sessionId: 'chosen', title: 'Player choice' })
  sim.desired.sessions.deepseek = { ...existing, conversationId: 'chosen' }
  sim.desired.harnesses[0].wakeId = 'wake2'
  await sim.wake()
  sim.desired.sessions.deepseek = { ...existing, state: 'new_requested' }
  sim.desired.harnesses[0].wakeId = 'wake3'
  await sim.wake()
  sim.desired.sessionId = 'load2'
  sim.desired.sessions = {}
  sim.desired.harnesses[0].wakeId = 'wake4'
  await sim.wake()
  assert.deepEqual(sim.prompts.map(p => p.sessionId), ['chat1', 'chosen', 'chat2', 'chat3'])
  assert.deepEqual(sim.renames, ['chat1', 'chat2', 'chat3'])
  assert.deepEqual(sim.warnings, [])
})

test('If DSH returns a pre-existing blank id from create, do not rename or prompt it', async t => {
  const sim = await start(t)
  sim.desired.inGame = true
  sim.workspace.sessionIds.push('blank')
  sim.items.push({ sessionId: 'blank', blank: true })
  sim.controller.create = async () => ({ sessionId: 'blank' })
  await sim.wake()
  assert.deepEqual(sim.renames, [])
  assert.deepEqual(sim.prompts, [])
  assert.deepEqual(sim.reports, [])
  assert.equal(sim.warnings.length, 1)
})

test('Legacy, unscoped and forged connection events cannot trigger a pending wake', async t => {
  const sim = await start(t)
  sim.desired.inGame = true
  for (const name of ['colony_loaded', 'player_chat', 'sse_connected']) await sim.wake(name)
  for (const name of ['harness_sync', 'harness_retry']) {
    await sim.send(name)
    await sim.send(name, null)
    for (const override of [{ sessionId: undefined }, { colonyId: undefined }, { data: null },
      { data: { harnessId: slot.id } }, { data: { wakeId: slot.wakeId } }, { data: { harnessId: slot.id, wakeId: ' ' } }]) {
      await sim.wake(name, override)
    }
  }
  assert.deepEqual(sim.listenerIds, ['subscribe', 'listener-1'])
  assert.deepEqual(sim.lookups, [])
  assert.deepEqual(sim.prompts, [])
  assert.deepEqual(sim.reports, [])
})

test('No work for an inactive listener or a snapshot missing a current load or pending wake', async t => {
  const sim = await start(t, { inGame: true, harnesses: [{ ...slot, wakeId: undefined }] })
  for (const override of [{ wakeId: undefined }, { wakeId: '' }, { wakeId: ' ' }, { enabled: false },
    { id: '' }, { agentId: '' }]) {
    sim.desired.harnesses = [{ ...slot, ...override }]
    await sim.wake('harness_retry', { data: { harnessId: slot.id, wakeId: slot.wakeId } })
  }
  sim.desired.harnesses = [{ ...slot }]
  sim.desired.sessionId = ''
  await sim.wake('harness_sync', { sessionId: 'load1' })
  assert.deepEqual(sim.lookups, [])
  assert.deepEqual(sim.prompts, [])
  assert.deepEqual(sim.reports, [])
})

test('Only targeted, current-load retries boot DSH. A fast reload resumes the same conversation.', async t => {
  const sim = await start(t)
  sim.desired.inGame = true
  await sim.wake('harness_retry', { sessionId: 'old', targetAgentIds: ['deepseek'] })
  await sim.wake('harness_retry', { colonyId: 'away' })
  await sim.wake('harness_retry', { targetAgentIds: ['gpt'] })
  await sim.wake('harness_sync', { targetAgentIds: ['default'] })
  await sim.wake('harness_sync', { agentId: 'gpt' })
  await sim.wake('harness_sync', { excludeAgentId: 'DeepSeek' })
  await sim.wake('harness_retry', { data: { harnessId: slot.id, wakeId: 'expired' } })
  await sim.wake('harness_retry', { data: { harnessId: 'different', wakeId: slot.wakeId } })
  await sim.wake('harness_retry', { data: { harnessId: slot.id, wakeId: slot.wakeId, agentId: 'gpt' } })
  assert.equal(sim.creates, 0)
  await sim.wake('harness_retry', { sessionId: 'load1', targetAgentIds: ['gpt', 'DeepSeek'] })
  await sim.wake('harness_sync', { data: { automatic: true } })
  await sim.wake()
  assert.deepEqual(sim.reports, [{ ...receipt, state: 'created' }])
  sim.desired.sessionId = 'load2'
  sim.desired.harnesses[0].wakeId = 'wake2'
  await sim.wake('harness_sync', { sessionId: 'load2' }, 200)
  await sim.wake('harness_retry', { sessionId: 'load2' }, 30000)
  await sim.wake('harness_retry', { sessionId: 'load2' }, 60000)
  assert.equal(sim.creates, 1)
  assert.equal(sim.prompts.length, 2)
  assert.deepEqual(sim.reports[1], { ...existing, sessionId: 'load2', wakeId: 'wake2' })
  assert.equal(sim.reports.length, 2)
  assert.deepEqual(sim.warnings, [])
})

test('Disabled auto-start only allows targeted manual sync', async t => {
  const sim = await start(t, { autoStartHarness: false, inGame: true })
  await sim.wake()
  await sim.wake('harness_retry', { targetAgentIds: ['deepseek'] })
  assert.equal(sim.creates, 0)
  sim.desired.harnesses[0].wakeManual = true
  await sim.wake('harness_sync', { targetAgentIds: ['deepseek'] })
  assert.equal(sim.creates, 1)
  await sim.send('player_chat', { agentId: 'gpt' }, 5000)
  assert.equal(sim.prompts.length, 1)
  await sim.send('player_chat', { agentId: 'deepseek' })
  assert.equal(sim.prompts.length, 1)
  sim.desired.autoStartHarness = true
  Object.assign(sim.desired.harnesses[0], { wakeManual: false, wakeId: 'wake2', wakeReason: '玩家聊天室发言' })
  await sim.send('player_chat', { agentId: 'deepseek' })
  assert.equal(sim.prompts.length, 1)
  await sim.wake()
  assert.match(sim.prompts[1].content[0].text, /玩家聊天室发言/)
  sim.items[0].running = true
  sim.desired.harnesses[0].wakeId = 'wake3'
  await sim.wake('harness_sync', {}, 5000)
  assert.equal(sim.prompts.length, 2)
  assert.deepEqual(sim.reports.at(-1), { ...receipt, state: 'running', wakeId: 'wake3' })
  assert.deepEqual(sim.warnings, [])
})

test('Scoped wake ID deduplicates retries, respects disabled automation and accepts manual delivery', async t => {
  const h = { ...slot, wakeId: 'one', wakeReason: 'player_chat #1' }
  const sim = await start(t, { harnesses: [h], inGame: true, autoStartHarness: false })
  const data = { harnessId: h.id, wakeId: h.wakeId }
  await sim.wake('harness_sync', { data })
  assert.equal(sim.creates, 0)
  h.wakeManual = true
  await sim.wake('harness_sync', { data })
  await sim.wake('harness_retry', { data })
  assert.equal(sim.prompts.length, 1)
  assert.equal(sim.reports[0].wakeId, 'one')
  sim.items[0].running = true
  h.wakeId = data.wakeId = 'two'
  await sim.wake('harness_sync', { data })
  assert.equal(sim.prompts.length, 2)
  assert.doesNotMatch(sim.prompts[1].content[0].text, /timeoutSec=|limit=15|打个招呼/)
})

test('Ambiguous title cannot replace an ID and session creation is optional', async t => {
  const sim = await start(t, { colonyName: 'Home', harnesses: [{ ...slot, allowNewSession: false }] })
  sim.desired.inGame = true
  for (const sessionId of ['a', 'b']) {
    sim.items.push({ sessionId, title: 'RimAgent · Home (deepseek) [home]' })
    sim.workspace.sessionIds.push(sessionId)
  }
  await sim.wake()
  sim.items.length = 0
  await sim.wake('harness_retry')
  assert.equal(sim.warnings.length, 2)
  assert.equal(sim.prompts.length, 0)
  assert.equal(sim.creates, 0)
})

test('A late SSE connection starts only the enabled DSH slot and ignores a duplicate load', async t => {
  const sim = await start(t, {
    inGame: true,
    harnesses: [{ ...slot }, { ...slot, enabled: false, agentId: 'off' }, { ...slot, kind: 'codex', agentId: 'gpt' }],
  })
  await sim.send('colony_loaded', { sessionId: 'load1' }, 30000)
  await sim.wake('harness_sync', { sessionId: 'load1' }, 30000)
  sim.desired.testMode = true
  sim.desired.harnesses[0].wakeId = 'wake2'
  await sim.wake()
  assert.equal(sim.creates, 1)
  assert.equal(sim.prompts.length, 1)
  assert.deepEqual(sim.reports, [{ ...receipt, state: 'created' }])
  assert.deepEqual(sim.warnings, [])
})

test('Plugin reload skips acknowledged wakes. A new wake resumes a saved session on the same load.', async t => {
  const sim = await start(t, { inGame: true, harnesses: [{ ...slot, wakeId: '' }],
    sessions: { deepseek: { ...existing, sessionId: 'load1' } } })
  await sim.wake('harness_retry', { data: { harnessId: slot.id, wakeId: 'delivered' } }, 60000)
  assert.equal(sim.creates, 0)
  assert.deepEqual(sim.lookups, [])
  sim.desired.harnesses[0].wakeId = slot.wakeId
  sim.items.push({ sessionId: 'chat1' })
  sim.workspace.sessionIds.push('chat1')
  await sim.wake('harness_retry')
  assert.equal(sim.creates, 0)
  assert.equal(sim.prompts.length, 1)
  assert.deepEqual(sim.reports, [receipt])
})

test('A rejected bootstrap reuses the hidden session. Failed reports retry without repeating prompts.', async t => {
  const sim = await start(t)
  sim.desired.inGame = true
  const prompt = sim.controller.prompt
  sim.controller.prompt = async () => ({ accepted: false })
  await sim.wake()
  assert.equal(sim.creates, 1)
  assert.equal(sim.reports.length, 0)
  sim.controller.prompt = prompt
  sim.items.length = 0
  sim.workspace.sessionIds.length = 0
  sim.reportResults.push(new Error('HTTP unavailable'), { ok: false })
  await sim.wake('harness_retry', {}, 30000)
  await sim.wake('harness_retry', {}, 60000)
  await sim.wake('harness_retry', {}, 120000)
  assert.equal(sim.creates, 1)
  assert.equal(sim.prompts.length, 1)
  assert.equal(sim.prompts[0].sessionId, 'chat1')
  assert.deepEqual(sim.reports, Array(3).fill({ ...receipt, state: 'created' }))
  assert.equal(sim.warnings.length, 3)
})

test('Transient list and resume failures retry the existing session without creating a duplicate', async t => {
  const sim = await start(t, { sessions: { deepseek: existing } })
  sim.desired.inGame = true
  sim.items.push({ sessionId: 'chat1' })
  sim.workspace.sessionIds.push('chat1')
  const { list, prompt } = sim.controller
  sim.controller.list = async () => { throw new Error('not ready') }
  await sim.wake()
  sim.controller.list = list
  sim.controller.prompt = async () => { throw new Error('busy') }
  await sim.wake('harness_retry', {}, 30000)
  assert.equal(sim.reports.length, 0)
  sim.controller.prompt = prompt
  await sim.wake('harness_retry', {}, 60000)
  assert.equal(sim.creates, 0)
  assert.equal(sim.prompts.length, 1)
  assert.deepEqual(sim.reports, [receipt])
  assert.equal(sim.warnings.length, 2)
})

test('Cordis profile reload cancels each old event stream before the next mount', async t => {
  const streams = []
  const effects = []
  const ctx = {
    effect(factory) { effects.push(factory()) },
    on() { throw new Error('desktop should register an effect') },
  }
  t.mock.method(globalThis, 'fetch', async (url, { signal }) => {
    assert.ok(url.endsWith('/events/stream'))
    streams.push(signal)
    return new Promise((resolve, reject) => {
      signal.addEventListener('abort', () => reject(signal.reason), { once: true })
    })
  })
  for (let i = 0; i < 3; i++) {
    apply(ctx, { rimagentUrl: 'https://rimagent.invalid' })
    assert.equal(streams.filter(s => !s.aborted).length, 1)
    await effects.pop()()
    assert.ok(streams.every(s => s.aborted))
  }
  assert.equal(streams.length, 3)
})

test('DSH uses the id returned by its stream for both desired work and session receipts', async t => {
  const sim = await start(t, { inGame: true })
  assert.equal(sim.reports.length, 1)
  assert.deepEqual(sim.listenerIds, ['subscribe', 'listener-1', 'listener-1'])
})

test('A stream without a listener ID is closed before requesting work', async t => {
  let dispose
  const requests = []
  const ctx = { effect(factory) { dispose = factory() } }
  const cancelled = Promise.withResolvers()
  t.mock.method(globalThis, 'fetch', async url => {
    requests.push(url)
    return { ok: true, headers: new Headers(), body: { cancel: cancelled.resolve } }
  })
  apply(ctx, { rimagentUrl: 'https://rimagent.invalid' })
  t.after(() => dispose())
  await cancelled.promise
  assert.deepEqual(requests, ['https://rimagent.invalid/api/v1/events/stream'])
})
