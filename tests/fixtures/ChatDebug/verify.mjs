// Use only with the site fixture in a disposable quicktest instance.
import {spawn} from 'node:child_process'
import {createInterface} from 'node:readline'
import {setTimeout as delay} from 'node:timers/promises'
import assert from 'node:assert/strict'
import {basename,dirname} from 'node:path'

const {E2E_BRIDGE, RIMAGENT_DATA_DIR, RIMAGENT_PORT} = process.env
assert(E2E_BRIDGE && RIMAGENT_DATA_DIR)
const run = basename(dirname(RIMAGENT_DATA_DIR))
assert(run.startsWith('rimagent-chat-fixture-'))
assert(/^\d{4,5}$/.test(RIMAGENT_PORT) && Number(RIMAGENT_PORT) !== 28080)
const children = []
function client(agentId) {
  const bridge = spawn(E2E_BRIDGE, [], {
    windowsHide:true, stdio:['pipe','pipe','inherit'],
    env:{...process.env, RIMAGENT_ID:agentId, RIMAGENT_URL:'http://127.0.0.1:' + RIMAGENT_PORT},
  })
  children.push(bridge)
  const lines = createInterface({input:bridge.stdout})[Symbol.asyncIterator]()
  let id = 0
  return async (tool,args = {}) => {
    bridge.stdin.write(JSON.stringify({jsonrpc:'2.0',id:++id,method:'tools/call',
      params:{name:'rimagent_' + tool,arguments:args}}) + '\n')
    const reply = JSON.parse((await lines.next()).value)
    assert.equal(reply.id,id)
    if (reply.error && tool === 'health') {
      console.log('Waiting for game initialization', reply.error.message)
      return {inGame:false}
    }
    assert.equal(reply.error,undefined)
    return JSON.parse(reply.result.content[0].text)
  }
}
const primary = client('default')
const gpt = client('gpt')
const end = Date.now() + 180000
async function until(fn,description) {
  do {
    const value = await fn()
    if(value) return value
    await delay(400)
  } while(Date.now()<end)
  throw Error('Timed out waiting for ' + description)
}
async function debug(c,args) {
  const result = await c('debug',args)
  assert.equal(result.ok,true,JSON.stringify(result))
  return result.data
}

async function status(c,enabled) {
  const state = await debug(c,{action:'debug_status'})
  assert.equal(state.devMode,enabled)
  assert.equal(state.permanentlyDisabled,false)
  for(const key of ['authorized','decisionMode','playerMessages','buildUsed','chatScope','sessionId'])
    assert(!Object.hasOwn(state,key),'Unexpected debug status field ' + key)
  return state
}

async function setMode(c,enabled) {
  const state = await debug(c,{action:'debug_set_mode',enabled})
  assert.equal(state.devMode,enabled)
  for(const observer of [primary,gpt]) await status(observer,enabled)
}

function placement(site,preview) {
  return {action:'debug_build_comms',x:site.x,z:site.z,rot:'South',preview}
}

async function preview(c,site) {
  const data = await debug(c,placement(site,true))
  assert(data.preview && data.x===site.x && data.z===site.z,JSON.stringify(data))
  assert.equal(data.hasPowerConnection,false)
  assert(data.transmitterId == null)
}

async function reject(c,site,preview,pattern) {
  const result = await c('debug',placement(site,preview))
  assert.equal(result.ok,false,JSON.stringify(result))
  assert.match(result.error,pattern)
}

async function build(site) {
  // Use the same caller for both builds to catch accidental per-agent quotas.
  const built = await debug(primary,placement(site,false))
  assert(built.thingId,JSON.stringify(built))
  for(const observer of [primary,gpt]) {
    const state = await status(observer,false)
    assert.equal(state.console.thingId,built.thingId)
    assert.equal(state.console.x,site.x)
    assert.equal(state.console.z,site.z)
    assert.equal(state.console.powered,false)
    assert.equal(state.console.usable,false)
  }
  console.log('Built',built.thingId,site,'off-grid and restored developer mode')
  return built.thingId
}

try {
  const health = await until(async()=>{const h=await primary('health');return h.inGame && h},'game')
  assert(health.sessionId)
  // Only act in this process's isolated quicktest copy, even if the port was reused.
  const fixture = await until(async()=>{
    const memory = await primary('memory',{room:'all',limit:100})
    assert(!memory.chat?.some(m=>m.role==='player'),'Expected a fresh game without player messages')
    return memory.events?.find(e=>e.type==='fixture_debug_sites' && e.sessionId===health.sessionId && e.data?.run===run)
  },'fixture_debug_sites for ' + run)
  const [first,second] = fixture.data.sites
  assert.notDeepEqual(first,second)
  assert.equal((await gpt('health')).sessionId,health.sessionId)

  for(const c of [primary,gpt]) {
    assert((await status(c,false)).console == null)
    await preview(c,first)
    await reject(c,{x:-1,z:-1},true,/out of bounds/)
    await preview(c,second)
    await reject(c,{x:-1,z:-1},false,/out of bounds/)
    await preview(c,first)
    assert((await status(c,false)).console == null)
  }
  console.log('Both clients retried invalid positions and previewed both sites without a power grid')
  const firstId = await build(first)
  await reject(gpt,first,false,/occupied cell/)
  await preview(primary,second)
  const secondId = await build(second)
  assert.notEqual(firstId,secondId)
  await reject(primary,second,false,/occupied cell/)
  await reject(gpt,first,true,/occupied cell/)
  await setMode(gpt,true)
  await setMode(primary,false)
  await setMode(primary,true)
  await setMode(gpt,false)
  assert.equal((await status(primary,false)).console.thingId,secondId)
  console.log('PASS no player chat, repeated previews, retries, two direct builds, occupied cells and mode changes')
} finally {
  for(const child of children) child.stdin.end()
}
