// RimAgent v2 Native DSH Desktop Auto-Connect Cordis Plugin (Desktop App only)
// Manual configuration uses an existing DSH workspace. Explicit RimAgent setup
// can register its own game-created directory without changing other workspaces.
// Runs inside DeepSeek Harness Desktop's own runtime (zero external node.exe required).
// Watches RimAgent SSE (http://127.0.0.1:28080/api/v1/events/stream) and automatically
// consumes scoped wake requests from the selected RimAgent slot.

import fs from 'node:fs'
import os from 'node:os'
import path from 'node:path'

export const name = 'rimagent-dsh-autoconnect'
export const inject = ['sessionController', 'agents', 'workspaceRegistry']

const syncReasons = {
  sse_connected: 'sse_connected',
  harness_sync: '手动/自动同步 Harness',
  harness_retry: '重新接入存档',
}

function hasId(value) {
  return typeof value === 'string' && value.trim() !== ''
}

function sleep(ms, signal) {
  return new Promise((resolve) => {
    if (signal?.aborted) return resolve()
    const t = setTimeout(() => {
      signal?.removeEventListener('abort', onAbort)
      resolve()
    }, ms)
    const onAbort = () => { clearTimeout(t); resolve() }
    signal?.addEventListener('abort', onAbort, { once: true })
  })
}

function syncPawnPrompt(agentId) {
  return `游戏操作仅用 RimAgent MCP 工具，勿用终端或脚本绕过接口。可通过 \`mcp__rimagent__rimagent_get_colony(agentId="${agentId}")\` 查看当前绑定与 myAgent.systemPrompt，记忆与事件可按需查询。persona_changed 或绑定变动后以当前小人为准，不沿用旧人设。人设仅用于游戏扮演。结合玩家意图自行决定是否行动、回复或监听。`
}

function buildBootstrapPrompt(colonyName, colonyId, slot, reason) {
  const agentId = slot.agentId.trim()
  return [
    `【RimAgent 自动接入 · ${reason}】已进入殖民地「${colonyName}」（colonyId=${colonyId}，agentId=${agentId}）。`,
    syncPawnPrompt(agentId),
  ].join('\n')
}

function buildResumePrompt(colonyName, colonyId, slot, reason) {
  const agentId = slot.agentId.trim()
  return [
    `【RimAgent 存档续接 · ${reason}】殖民地「${colonyName}」（colonyId=${colonyId}，agentId=${agentId}）。`,
    syncPawnPrompt(agentId),
  ].join('\n')
}

export function apply(ctx, config) {
  const baseUrl = String(config?.rimagentUrl || 'http://127.0.0.1:28080').replace(/\/$/, '')
  const configuredWorkspacePath = String(config?.workspacePath || '').trim()
  const abortController = new AbortController()
  const signal = abortController.signal
  const listenerHeader = 'X-RimAgent-Dsh-Listener'
  let listenerHeaders = {}
  const syncByKey = new Map() // Last delivery and acknowledgement per colony, slot and agent.
  const inFlightKeys = new Set()
  const dshHome = process.env.DSH_HOME || path.join(os.homedir(), '.dsh')

  // Cordis owns effect disposers. A listener on a plain 'dispose' event
  // survives profile reloads on the desktop runtime and keeps polling.
  const stop = () => abortController.abort()
  if (typeof ctx.effect === 'function') ctx.effect(() => stop, 'rimagent.sse')
  else ctx.on('dispose', stop)

  function getWorkspaceRegistry() {
    return ctx.workspaceRegistry || ctx.get?.('workspaceRegistry') || null
  }

  async function resolveWorkspace() {
    const target = configuredWorkspacePath || path.join(dshHome, 'rimagent-workspace')
    const registry = getWorkspaceRegistry()
    if (typeof registry?.resolveByPath !== 'function') throw new Error('DSH workspace registry unavailable')
    let workspace = await registry.resolveByPath(target)
    if (workspace == null && config?.createRimAgentWorkspace === true &&
        path.isAbsolute(target) && path.basename(target) === 'dsh-workspace' &&
        path.basename(path.dirname(target)) === 'RimAgent') {
      // The game already created this directory. Never create a folder or follow
      // a junction into the player's own project on behalf of a missing workspace.
      if (!fs.lstatSync(target).isDirectory() || path.relative(target, fs.realpathSync(target)) !== '') {
        throw new Error('Expected the dedicated RimAgent workspace directory')
      }
      signal.throwIfAborted()
      workspace = await registry.create(target, 'RimAgent')
    }
    // An unscoped create can put the game in the player's current project.
    if (!workspace?.id) throw new Error('Set workspacePath to an existing DSH workspace')
    if (config?.createRimAgentWorkspace === true && typeof workspace.path === 'string' &&
        path.relative(target, workspace.path) !== '') throw new Error('DSH returned a different workspace')
    return workspace
  }

  function isSessionArchived(sessionId) {
    if (!sessionId) return false
    const registry = getWorkspaceRegistry()
    if (!registry) return false
    try {
      return Array.isArray(registry.archivedSessionIds) && registry.archivedSessionIds.includes(sessionId)
    } catch {
      return false
    }
  }

  async function rimGet(p) {
    const res = await fetch(`${baseUrl}${p}`, { headers: listenerHeaders, signal: AbortSignal.any([signal, AbortSignal.timeout(8000)]) })
    if (!res.ok) throw new Error(`GET ${p} HTTP ${res.status}`)
    return await res.json()
  }

  async function rimPost(p, body) {
    const res = await fetch(`${baseUrl}${p}`, {
      method: 'POST',
      headers: { ...listenerHeaders, 'Content-Type': 'application/json' },
      body: JSON.stringify(body),
      signal: AbortSignal.any([signal, AbortSignal.timeout(8000)]),
    })
    if (!res.ok) throw new Error(`POST ${p} HTTP ${res.status}`)
    return await res.json()
  }

  function findExistingSession(items, id, workspace) {
    // Only the game's saved ID grants access. A title is just a player-editable label.
    if (!hasId(id)) return null
    const item = items.find(it => (it?.sessionId || it?.id) === id)
    const live = ctx.agents?.get?.(id)
    if (!Array.isArray(workspace.sessionIds) || !workspace.sessionIds.includes(id) ||
        isSessionArchived(id) || item?.blank === true || (!item && !live)) {
      throw new Error('Saved DSH session unavailable in the selected workspace. No substitute selected.')
    }
    return { id, running: Boolean(live?.status === 'running' || item?.running) }
  }

  async function reportSession(sync) {
    const result = await rimPost('/api/v1/harness/sessions', sync.receipt)
    if (!result?.ok) throw new Error('RimAgent rejected session report')
    sync.reported = true
  }

  async function sendPrompt(sessionId, prompt, action) {
    signal.throwIfAborted()
    const result = await ctx.sessionController.prompt({
      sessionId,
      requestId: `rimagent-${action}-${Date.now()}`,
      content: [{ type: 'text', text: prompt }],
    }, signal)
    if (result === false || result?.ok === false || result?.accepted === false) {
      throw new Error('DSH declined the prompt')
    }
  }

  async function syncSlot(desired, slot, eventName) {
    if (signal.aborted) return
    const colonyId = desired.colonyId
    const colonyName = desired.colonyName || 'RimWorld 殖民地'
    const agentId = slot.agentId.trim()
    const key = JSON.stringify([colonyId, slot.id, agentId])
    const title = `RimAgent · ${colonyName} (${agentId}) [${colonyId}]`
    const reason = slot.wakeReason || syncReasons[eventName]
    const loadId = desired.sessionId
    const saved = Object.entries(desired.sessions || {}).find(([id]) => id.toLowerCase() === agentId.toLowerCase())?.[1]
    let sync = syncByKey.get(key)
    if (!sync || sync.loadId !== loadId || sync.wakeId !== slot.wakeId) {
      sync = { loadId, wakeId: slot.wakeId, receipt: null, reported: false, pendingBoot: '' }
      syncByKey.set(key, sync)
    }
    if (inFlightKeys.has(key)) return
    inFlightKeys.add(key)

    try {
      if (saved && saved.harnessId !== slot.id) throw new Error('Agent already belongs to a different harness slot')
      // A lost acknowledgement retries the receipt, never the prompt.
      if (sync.receipt) {
        if (!sync.reported) await reportSession(sync)
        return
      }

      const accept = async (conversationId, state) => {
        sync.pendingBoot = ''
        sync.receipt = { agentId, harnessId: slot.id, conversationId, state, sessionId: loadId, wakeId: slot.wakeId }
        sync.reported = false
        await reportSession(sync)
      }

      const workspace = await resolveWorkspace()
      // A failed list request is not an empty sidebar. Let the next event retry it.
      const listed = await ctx.sessionController.list({}, signal)
      if (!Array.isArray(listed?.items)) throw new Error('DSH did not return a session list')
      const savedId = saved?.state === 'new_requested' ? null : saved?.conversationId
      let existing = findExistingSession(listed.items, savedId, workspace)
      if (!existing && sync.pendingBoot && sync.pendingWorkspaceId === workspace.id &&
          (workspace.sessionIds?.includes(sync.pendingBoot) ||
           !listed.items.some(it => (it?.sessionId || it?.id) === sync.pendingBoot)) &&
          !isSessionArchived(sync.pendingBoot)) {
        // create() succeeded before a prompt rejection. The new row may still be hidden.
        existing = { id: sync.pendingBoot, blank: true }
      }

      if (sync.pendingBoot && !existing) throw new Error('Could not verify pending DSH session')
      if (existing?.running && !slot.notifyBusy && !slot.wakeManual) {
        await accept(existing.id, 'running')
        return
      }

      if (existing && existing.id) {
        const prompt = existing.blank
          ? buildBootstrapPrompt(colonyName, colonyId, slot, reason)
          : buildResumePrompt(colonyName, colonyId, slot, reason)
        await sendPrompt(existing.id, prompt, 'resume')
        await accept(existing.id, existing.blank ? 'created' : 'resumed')
        return
      }

      if (slot.allowNewSession === false) throw new Error('No matching DSH session and creation is off')
      // Only name new sessions. Existing blank tabs belong to the player.
      const priorIds = new Set(listed.items.map(it => it?.sessionId || it?.id))
      for (const id of workspace.sessionIds || []) priorIds.add(id)
      signal.throwIfAborted()
      const created = await ctx.sessionController.create({ workspaceId: workspace.id })
      const sessionId = created?.sessionId
      if (!sessionId) throw new Error('DSH did not return a session ID')
      if (priorIds.has(sessionId)) throw new Error('DSH returned an existing session for create')
      sync.pendingBoot = sessionId
      sync.pendingWorkspaceId = workspace.id

      signal.throwIfAborted()
      try {
        await ctx.sessionController.rename({ sessionId, title })
      } catch {}

      const prompt = buildBootstrapPrompt(colonyName, colonyId, slot, reason)
      await sendPrompt(sessionId, prompt, 'boot')
      await accept(sessionId, 'created')
    } catch (err) {
      if (!signal.aborted) {
        console.warn(`[rimagent-dsh-autoconnect] syncSlot(${key}) failed:`, err?.message || err)
      }
    } finally {
      inFlightKeys.delete(key)
    }
  }

  function matchesEventTarget(ev, agentId) {
    const matches = id => String(id || '').toLowerCase() === agentId.toLowerCase()
    if (matches(ev.excludeAgentId) || (ev.agentId && !matches(ev.agentId)) ||
        (ev.data.agentId && !matches(ev.data.agentId))) return false
    return !ev.targetAgentIds?.length || ev.targetAgentIds.some(matches)
  }

  async function syncAllDesired(eventName, eventFilter = null) {
    if (signal.aborted) return
    if (eventName !== 'sse_connected' && (!hasId(eventFilter?.sessionId) || !hasId(eventFilter?.colonyId) ||
        !hasId(eventFilter?.data?.harnessId) || !hasId(eventFilter?.data?.wakeId))) return
    try {
      const desired = await rimGet('/api/v1/harness/desired')
      if (!desired?.ok || !desired.inGame || desired.testMode || !hasId(desired.colonyId) || !hasId(desired.sessionId)) return
      if (eventFilter && (eventFilter.sessionId !== desired.sessionId || eventFilter.colonyId !== desired.colonyId)) return
      // The game exposes pending wakes only to the current listener. A newly
      // connected stream can catch up even when it missed the original event.
      for (const slot of desired.harnesses || []) {
        if (!slot?.enabled || slot.kind !== 'dsh' || !hasId(slot.id) || !hasId(slot.agentId) || !hasId(slot.wakeId)) continue
        if (!desired.autoStartHarness && !slot.wakeManual) continue
        if (eventFilter && (eventFilter.data.harnessId !== slot.id || eventFilter.data.wakeId !== slot.wakeId ||
            !matchesEventTarget(eventFilter, slot.agentId.trim()))) continue
        await syncSlot(desired, slot, eventName)
      }
    } catch {
      // RimWorld not running yet
    }
  }

  async function watchLoop() {
    while (!signal.aborted) {
      try {
        const res = await fetch(`${baseUrl}/api/v1/events/stream`, {
          signal, headers: { [listenerHeader]: 'subscribe' },
        })
        if (!res.ok || !res.body) {
          await sleep(4000, signal)
          continue
        }

        const id = res.headers?.get(listenerHeader)
        if (!hasId(id)) {
          await res.body.cancel()
          await sleep(4000, signal)
          continue
        }
        listenerHeaders = { [listenerHeader]: id }
        await syncAllDesired('sse_connected')

        const reader = res.body.getReader()
        const dec = new TextDecoder()
        let buf = ''
        while (!signal.aborted) {
          const { done, value } = await reader.read()
          if (done) break
          buf += dec.decode(value, { stream: true })
          const frames = buf.split('\n\n')
          buf = frames.pop() || ''
          for (const frame of frames) {
            if (!frame.trim() || frame.startsWith(':')) continue
            let evName = ''
            let dataStr = ''
            for (const line of frame.split('\n')) {
              if (line.startsWith('event:')) evName = line.slice(6).trim()
              else if (line.startsWith('data:')) dataStr += line.slice(5).trim()
            }
            if (!dataStr || (evName !== 'harness_sync' && evName !== 'harness_retry')) continue
            try {
              await syncAllDesired(evName, JSON.parse(dataStr))
            } catch {}
          }
        }
      } catch {
        // RimWorld closed or starting
      }
      await sleep(4000, signal)
    }
  }

  watchLoop().catch(() => {})
}
