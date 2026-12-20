// Windows only. Compile a private bridge copy, then drive it through stdio
// against a disposable loopback server. No game files or client profiles used.
import assert from 'node:assert/strict'
import { spawn, execFileSync } from 'node:child_process'
import { once } from 'node:events'
import { mkdtempSync, writeFileSync, rmSync, rmdirSync } from 'node:fs'
import { createServer } from 'node:http'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { createInterface } from 'node:readline'
import { after, before, test } from 'node:test'
import { fileURLToPath } from 'node:url'

const windows = process.platform === 'win32'
const opts = { timeout: 15000, skip: !windows }
let root, exe
const registry = 'system_prompts.json'
const md = 'system_prompt_default.md'
const stale = 'system_prompt_gemini.md'
before(() => {
  if (!windows) return
  root = mkdtempSync(join(tmpdir(), 'rimagent-bridge-'))
  exe = join(root, 'Bridge.exe')
  const fx = join(process.env.SystemRoot, 'Microsoft.NET', 'Framework64', 'v4.0.30319')
  execFileSync(join(fx, 'csc.exe'), [
    '/nologo', '/target:exe', '/platform:anycpu', '/optimize+', '/utf8output', '/codepage:65001',
    '/out:' + exe,
    ...['System.dll', 'System.Core.dll', 'System.Net.Http.dll'].map(x => '/r:' + join(fx, x)),
    ...['Bridge/RimAgentMcpBridge.cs', 'Source/Transport/McpToolCatalog.cs'].map(x =>
      fileURLToPath(new URL('../RimAgent/' + x, import.meta.url))),
  ], { cwd: root, windowsHide: true, stdio: 'inherit' })
})
after(() => {
  if (!root) return
  for (const name of ['Bridge.exe', registry, md, stale]) rmSync(join(root, name), { force: true })
  rmdirSync(root)
})

async function fixture(t, handler = (_, res) => res.writeHead(503).end()) {
  const log = []
  const server = createServer(async (req, res) => {
    let raw = ''
    for await (const chunk of req) raw += chunk
    const message = JSON.parse(raw)
    log.push(message)
    handler(message, res, log.length)
  })
  server.listen(0, '127.0.0.1')
  await once(server, 'listening')
  t.after(() => {
    server.close()
    server.closeAllConnections()
  })
  function bridge(agentId = 'gpt') {
    const p = spawn(exe, ['--url', 'http://127.0.0.1:' + server.address().port, '--agent-id', agentId, '--data-dir', root],
      { cwd: root, windowsHide: true, stdio: ['pipe', 'pipe', 'inherit'] })
    const closed = once(p, 'close')
    t.after(async () => { p.kill(); await closed })
    const reader = createInterface({ input: p.stdout })[Symbol.asyncIterator]()
    let id = 0
    return async (name, args = {}) => {
      const payload = name === 'initialize' || name === 'tools/list'
        ? { method: name }
        : { method: 'tools/call', params: { name, arguments: args } }
      p.stdin.write(JSON.stringify({ jsonrpc: '2.0', id: ++id, ...payload }) + '\n')
      const reply = JSON.parse((await reader.next()).value)
      assert.equal(reply.id, id)
      assert.equal(reply.error, undefined)
      return reply.result
    }
  }
  return { log, bridge }
}
const data = result => JSON.parse(result.content[0].text)
const ok = (m, res) => res.end(JSON.stringify({ jsonrpc: '2.0', id: m.id, result: {
  content: [{ type: 'text', text: '{"ok":true}' }],
} }))

test('stdio writes are attempted once after a lost reply, HTTP failure or malformed response', opts, async t => {
  const { log, bridge } = await fixture(t, (m, res) => {
    switch (m.params.name) {
      case 'rimagent_craft': return res.socket.destroy()
      case 'rimagent_say': return res.writeHead(503).end()
      case 'rimagent_bind_pawn': return res.writeHead(410).end()
      case 'rimagent_build': return res.end('{"jsonrpc":')
      case 'rimagent_work': return res.end('{"id":-1,"result":{}}')
      case 'rimagent_pawn': return ok(m, res)
      default: return res.writeHead(504).end()
    }
  })
  const call = bridge()
  for (const name of ['rimagent_craft', 'rimagent_say', 'rimagent_bind_pawn', 'rimagent_build', 'rimagent_work',
    'rimagent_combat', 'rimagent_prioritize', 'rimagent_colony', 'rimagent_debug', 'unknown_future_tool']) {
    const result = await call(name, name === 'rimagent_craft' ? { action: 'remove_bill', workbenchId: 'test', index: 0 } : {})
    assert.equal(log.filter(m => m.params.name === name).length, 1, name)
    assert.equal(result.isError, true)
    assert.equal(data(result).outcomeUnknown, true)
    assert.match(data(result).error, /check .*before retrying/i)
    assert.equal(data(result).rimworldRunning, undefined)
  }
  assert.deepEqual(data(await call('rimagent_pawn')), { ok: true })
  assert.equal(log.length, 11)
})

test('stdio retries safe reads, keeps offline health and does not repeat event consumption', opts, async t => {
  const { log, bridge } = await fixture(t, (m, res, count) => {
    if (m.params.name === 'rimagent_query' && count === 2) return ok(m, res)
    res.writeHead(503).end()
  })
  const call = bridge()
  assert.equal(data(await call('rimagent_query')).ok, true)
  assert.equal(log.length, 2)
  const health = await call('rimagent_health')
  assert.equal(health.isError, undefined)
  assert.equal(data(health).rimworldRunning, null)
  assert.equal(data(health).reachable, false)
  assert.equal(data(health).transport, 'stdio-bridge')
  assert.equal(log.length, 4)
  assert.equal(data(await call('rimagent_wait_for_event')).disconnected, true)
  assert.equal(log.length, 5)
})

test('live stdio relays persona changes and fresh pawn details without caching them', opts, async t => {
  const myAgent = { agentId: 'custom', pawn: { thingId: 'a' }, systemPrompt: '第一版人设' }
  const { bridge } = await fixture(t, (m, res) => {
    const payload = m.params.name === 'rimagent_wait_for_event'
      ? { triggered: true, events: [{ type: 'persona_changed' }] }
      : { myAgent }
    res.end(JSON.stringify({ jsonrpc: '2.0', id: m.id, result: {
      content: [{ type: 'text', text: JSON.stringify(payload) }],
    } }))
  })
  const call = bridge('custom')
  const current = async () => data(await call('rimagent_get_colony')).myAgent
  assert.deepEqual(await current(), myAgent)
  myAgent.systemPrompt = '第二版\n包含换行和 "引号"。'
  assert.equal(data(await call('rimagent_wait_for_event')).events[0].type, 'persona_changed')
  assert.deepEqual(await current(), myAgent)
  Object.assign(myAgent, { pawn: null, systemPrompt: '' })
  assert.deepEqual(await current(), myAgent)
})

test('offline stdio never pins an exported persona, even for a matching agent or alias', opts, async t => {
  const { bridge } = await fixture(t)
  const gpt = bridge('GPT'), gemini = bridge('gemini'), defaultClient = bridge('default')
  const instructions = (await defaultClient('initialize')).instructions
  assert.match(instructions, /myAgent\.systemPrompt/)
  assert.match(instructions, /persona_changed/)
  writeFileSync(join(root, md), 'Legacy default')
  writeFileSync(join(root, stale), 'Stale copy')
  assert.equal((await defaultClient('initialize')).instructions, instructions)
  assert.equal((await gemini('initialize')).instructions, instructions)
  const dragon = { characterId: 'gpt', preferredAgentId: 'gpt', effectiveAgentId: 'default', systemPrompt: 'Dragon fixture' }
  writeFileSync(join(root, registry), JSON.stringify({ characters: [dragon] }))
  for (const client of [gpt, gemini, defaultClient]) {
    const value = (await client('initialize')).instructions
    assert.doesNotMatch(value, /Dragon fixture|Stale copy|Legacy default/)
    assert.match(value, /myAgent\.systemPrompt/)
  }
  assert.equal((await gemini('tools/list')).tools.length, 19)
})
