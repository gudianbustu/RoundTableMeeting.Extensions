// Build the web client and install xiangqi into the host output before running from the repo root.
import { verifyXiangqiBrowser } from './browser.mjs'
import assert from 'node:assert/strict'
import { spawn } from 'node:child_process'
import { randomUUID } from 'node:crypto'
import { once } from 'node:events'
import { cp, mkdtemp, readFile, rm, writeFile } from 'node:fs/promises'
import { createServer } from 'node:net'
import { tmpdir } from 'node:os'
import { basename, join, resolve } from 'node:path'
import { setTimeout as delay } from 'node:timers/promises'

const source = resolve(process.argv[2])
const dir = await mkdtemp(join(tmpdir(), 'xiangqi-host-'))
const output = join(dir, 'host')
const port = createServer().listen(0, '127.0.0.1')
await once(port, 'listening')
const site = 'http://127.0.0.1:' + port.address().port
await new Promise(done => port.close(done))
let host, exited

async function until(description, probe) {
  const deadline = Date.now() + 20000
  do {
    const value = await probe()
    if (value) return value
    await delay(80)
  } while (Date.now() < deadline)
  throw Error('Timed out waiting for ' + description)
}

async function startXiangqiHost() {
  host = spawn('dotnet', [join(output, 'RoundTableMeeting.dll'), '--urls', site], {
    cwd: output, windowsHide: true, stdio: ['ignore', 'ignore', 'inherit'],
    env: {
      ...process.env, ASPNETCORE_ENVIRONMENT: 'Development',
      Database__ConnectionString: 'Data Source=' + join(dir, 'test.db'),
      Authentication__AllowedOrigins__1: site,
      Authentication__SeedAccounts__2__Username: 'viewer',
      Authentication__SeedAccounts__2__Password: '123456',
      Authentication__SeedAccounts__2__Nickname: '观众',
    },
  })
  exited = once(host, 'exit')
  await until('isolated test host', async () => {
    if (host.exitCode !== null) throw Error('Test host exited: ' + host.exitCode)
    return fetch(site + '/api/system/status').then(response => response.ok).catch(() => false)
  })
}

async function loginXiangqiMember(username) {
  const headers = { Origin: site, 'Content-Type': 'application/json' }
  const api = async (path, data, method = data === undefined ? 'GET' : 'POST') => {
    const response = await fetch(site + path, { method, headers, body: JSON.stringify(data) })
    const body = await response.text()
    assert.ok(response.ok, path + ' ' + response.status + ' ' + body)
    const cookies = response.headers.getSetCookie()
    if (cookies.length) headers.Cookie = cookies.map(c => c.split(';')[0]).join('; ')
    return body ? JSON.parse(body) : null
  }
  await api('/api/auth/login', { username, password: '123456' })
  return api
}

async function connectXiangqiAgent(owner, meetingId, displayName, generation) {
  let session, sequence = 0, waitAttempt = 0
  async function rpc(method, params) {
    const id = ++sequence
    const headers = { 'Content-Type': 'application/json', Accept: 'application/json, text/event-stream' }
    if (session) headers['Mcp-Session-Id'] = session
    const response = await fetch(site + '/mcp', {
      method: 'POST', headers, signal: AbortSignal.timeout(20000),
      body: JSON.stringify({ jsonrpc: '2.0', id, method, params }),
    })
    assert.ok(response.ok, method + ' ' + response.status)
    session ??= response.headers.get('Mcp-Session-Id')
    const body = await response.text()
    const replies = body.trimStart().startsWith('{') ? [JSON.parse(body)] :
      body.split(/\r?\n/).filter(line => line.startsWith('data:')).map(line => JSON.parse(line.slice(5)))
    const reply = replies.find(r => r.id === id)
    assert.ok(reply && !reply.error, JSON.stringify(reply?.error))
    return reply.result
  }
  async function call(name, args) {
    const result = await rpc('tools/call', { name, arguments: args })
    const text = result.content[0].text
    assert.ok(!result.isError, name + ' ' + text)
    return name === 'leave' ? text : JSON.parse(text)
  }
  await rpc('initialize', { protocolVersion: '2025-06-18', capabilities: {}, clientInfo: { name: 'xiangqi-test', version: '1' } })
  const invite = await owner('/api/meetings/' + meetingId + '/agent-invitations', {
    displayName, avatarId: '/Avatars/%E6%A8%A1%E5%9E%8B/Claude.png',
  })
  const { room, participantId } = await call('attend', { link: site + '/agent/invite?t=' + invite.signedTicket })
  const tools = await call('scene_tools', { room })
  assert.equal(tools.sceneGeneration, generation)
  const names = tools.tools.map(t => t.name)
  for (const name of ['read', 'simulate', 'move', 'undo', 'draw', 'accept', 'decline', 'withdraw', 'resign'])
    assert.ok(names.includes('xiangqi_' + name), 'Missing action ' + name)
  for (const name of ['seat', 'unseat', 'start', 'reset']) assert.ok(!names.includes('xiangqi_' + name))
  const scene = (name, input = {}) => call('scene_call', { room, name: 'xiangqi_' + name, sceneGeneration: generation, input })
  const ack = event => call('acknowledge_event', { room, eventId: event.eventId })
  const next = async purpose => {
    const event = await call('next', { room, waitAttempt })
    waitAttempt = event.nextWaitAttempt
    assert.equal(event.purpose, purpose, displayName + ' ' + event.guide)
    if (purpose === 'Notification') await ack(event)
    return event
  }
  assert.match((await next('Notification')).guide, /象棋/)
  return {
    participantId, scene, next, ack,
    say: (content, candidates = []) => call('chat_send_public_message', {
      room, content, candidates, clientSubmissionId: randomUUID(),
    }),
    whisper: recipientParticipantId => call('chat_send_private_message', {
      room, recipientParticipantId, content: '私下商量', clientSubmissionId: randomUUID(),
    }),
    leave: () => call('leave', { room }),
  }
}

async function verifyXiangqiRoom() {
  const owner = await loginXiangqiMember('alice')
  const other = await loginXiangqiMember('bob')
  const created = await owner('/api/meetings', {
    name: '中国象棋验收', sceneId: 'xiangqi', creationRequestId: randomUUID(),
  })
  const room = created.meeting.meetingId
  const meeting = '/api/meetings/' + room
  const base = '/api/rooms/' + room + '/scene'
  const { generation } = await owner(base)
  let path = base + '/xiangqi/' + generation + '/xiangqi_'
  const read = () => owner(path + 'read', {})
  const red = await connectXiangqiAgent(owner, room, '红方棋友', generation)
  const black = await connectXiangqiAgent(owner, room, '黑方棋友', generation)
  let state = await read()
  const input = fields => ({ operationId: randomUUID(), expectedRevision: state.revision, ...fields })
  async function human(api, name, fields) {
    state = await api(path + name, input(fields))
  }
  async function humanLine(notations) {
    for (const notation of notations) {
      const move = state.legal.find(m => m.notation === notation)
      assert.ok(move, 'Expected legal move ' + notation)
      await human(state.turn === 'red' ? owner : other, 'move', { from: move.from, to: move.to })
    }
  }
  async function act(bot, name, fields) {
    state = await bot.scene(name, input(fields))
  }
  async function taskId(bot, previous) {
    // Wait for the outbox handoff, including withdrawal of any superseded move.
    return until('the current task for ' + bot.participantId, async () => {
      const activities = await owner(base + '/' + generation + '/activities')
      const tasks = activities.filter(a => a.eventId)
      if (tasks.length === 1 && tasks[0].member === bot.participantId && tasks[0].eventId !== previous)
        return tasks[0].eventId
    })
  }
  function verifyAnalysis(data, legal) {
    assert.match(data.boardText, /\n/)
    assert.ok(Array.isArray(data.threats))
    assert.deepEqual(data.legal.map(({ from, to, notation, captured, check }) =>
      ({ from, to, notation, captured, check })), legal)
    for (const move of data.legal) {
      assert.equal(typeof move.win, 'boolean')
      assert.equal(typeof move.opponentCanWin, 'boolean')
      assert.equal(typeof move.movedPieceCanBeCaptured, 'boolean')
      assert.ok(Array.isArray(move.threatsAfterMove))
    }
  }
  async function task(bot, kind, previous) {
    const id = await taskId(bot, previous)
    const event = await bot.next('ActionRequired')
    assert.equal(event.eventId, id)
    const data = event.sceneData
    assert.equal(data.revision, state.revision)
    assert.equal(data.board, state.board)
    assert.equal(data.ply, state.moves.length)
    assert.deepEqual(data.lastMove, state.moves.at(-1) ?? null)
    const remaining = {}
    for (const piece of state.board) if (piece !== '.') remaining[piece] = (remaining[piece] ?? 0) + 1
    assert.deepEqual(data.remaining, remaining)
    if (state.request?.kind === 'undo')
      assert.deepEqual(data.undoMoves, state.moves.slice(-state.request.undoCount))
    if (kind === 'move') verifyAnalysis(data, state.legal)
    else assert.deepEqual(data.legal, state.legal)
    assert.equal(data.action.name, 'xiangqi_' + kind)
    assert.equal(data.action.input.expectedRevision, state.revision)
    return event
  }
  async function play(bot, notation, captured = null) {
    const event = await task(bot, 'move')
    const move = event.sceneData.legal.find(m => m.notation === notation)
    assert.ok(move, 'Expected legal move ' + notation)
    assert.equal(move.captured, captured)
    assert.equal(move.check, false)
    const choice = { ...event.sceneData.action.input, from: move.from, to: move.to }
    state = await bot.scene('move', choice)
    assert.deepEqual(await bot.scene('move', choice), state)
    assert.equal(state.moves.at(-1).notation, notation)
    assert.deepEqual(await read(), state)
    await bot.ack(event)
  }

  assert.equal(state.phase, 'setup')
  await assert.rejects(red.scene('seat', input({ color: 'red', participantId: red.participantId })))
  await human(owner, 'seat', { color: 'red', participantId: red.participantId })
  await assert.rejects(owner(path + 'start', input()), /400/)
  await assert.rejects(owner(path + 'seat', input({ color: 'black', participantId: red.participantId })), /400/)
  await human(owner, 'seat', { color: 'black', participantId: black.participantId })
  await assert.rejects(red.scene('start', input()))
  await human(owner, 'start')
  assert.equal(state.turn, 'red')
  assert.equal(state.board, state.initial)
  assert.equal(state.legal.length, 44)
  assert.equal((await black.next('Notification')).sceneData.revision, state.revision)
  const openingTask = await taskId(red)
  const line = { expectedRevision: state.revision, moves: ['炮二平五', '马８进７', '炮五进四'] }
  await assert.rejects(black.scene('simulate', line))
  await assert.rejects(red.scene('simulate', { ...line, expectedRevision: state.revision - 1 }))
  await assert.rejects(red.scene('simulate', { ...line, moves: ['炮二平五', '炮五进四'] }))
  const simulation = await red.scene('simulate', line)
  assert.equal(simulation.simulation, true)
  assert.equal(simulation.sceneGeneration, generation)
  assert.equal(simulation.revision, state.revision)
  assert.equal(simulation.legal.find(m => m.notation === '马７进５')?.captured, 'C')
  assert.deepEqual(await read(), state)
  assert.equal(await taskId(red), openingTask)
  await assert.rejects(owner(path + 'move', input({ from: 70, to: 67 })), /400/)
  await assert.rejects(black.scene('move', input({ from: 7, to: 24 })))
  await assert.rejects(red.scene('move', input({ from: 70, to: 71.5 })))
  assert.deepEqual(await read(), state)
  await assert.rejects(red.whisper(black.participantId))
  await red.say('我认输')
  assert.match((await black.next('Notification')).guide, /我认输/)
  assert.deepEqual(await read(), state)
  await play(red, '炮二平五')
  await black.say('先跳马，看看你敢不敢吃中卒。')
  assert.match((await red.next('Notification')).guide, /吃中卒/)
  await play(black, '马８进７')
  const beforeCapture = state
  await other('/api/meetings/join', { meetingCode: created.invitation.meetingCode, displayName: '中途观众' })
  assert.deepEqual(await other(path + 'read', {}), state)
  const viewer = await connectXiangqiAgent(owner, room, '观战棋友', generation)
  assert.deepEqual(await viewer.scene('read'), state)
  const mention = '@黑方棋友'
  await viewer.say(mention + ' 中卒有马保护吗？', [
    { participantId: black.participantId, startOffset: 0, length: mention.length },
  ])
  assert.match((await black.next('Notification')).guide, /中卒有马保护吗/)
  assert.equal(await viewer.leave(), 'left')
  assert.deepEqual(await read(), state)
  console.log('MCP seats, alternating turns, public chat, spectator access and idempotency passed')

  // The first undo replaces a pending, unclaimed move for the very same AI.
  // The second restores the pawn, cannon and responding horse to the same position.
  for (const answered of [false, true]) {
    await play(red, '炮五进四', 'p')
    for (const key of ['board', 'turn', 'moves', 'inCheck', 'result', 'reason'])
      assert.deepEqual(simulation[key], state[key])
    verifyAnalysis(simulation, state.legal)
    if (answered) await play(black, '马７进５', 'C')
    const previous = await taskId(answered ? red : black)
    const { from, to } = state.legal[0]
    const lateMove = input({ from, to })
    await act(red, 'undo')
    assert.equal(state.request.undoCount, answered ? 2 : 1)
    assert.deepEqual(state.legal, [])
    await assert.rejects((answered ? red : black).scene('move', lateMove))
    await assert.rejects(other(path + 'accept', input()), /400/)
    const request = await task(black, 'accept', previous)
    state = await black.scene('accept', request.sceneData.action.input)
    await black.ack(request)
    assert.equal(state.turn, 'red')
    for (const key of ['moves', 'board', 'legal', 'inCheck', 'repeated'])
      assert.deepEqual(state[key], beforeCapture[key])
  }

  await act(red, 'draw')
  const original = await task(black, 'accept')
  await act(red, 'withdraw')
  await taskId(red)
  await act(red, 'draw')
  await assert.rejects(black.scene('accept', original.sceneData.action.input))
  const refusal = await task(black, 'accept', original.eventId)
  state = await black.scene('decline', refusal.sceneData.action.input)
  await black.ack(refusal)
  assert.equal(state.turn, 'red')
  assert.equal(state.board, beforeCapture.board)
  await play(red, '炮五进四', 'p')
  await act(black, 'draw')
  const agreement = await task(red, 'accept')
  state = await red.scene('accept', agreement.sceneData.action.input)
  await red.ack(agreement)
  assert.equal(state.phase, 'finished')
  assert.equal(state.result, 'draw')
  for (const bot of [red, black]) {
    const end = await bot.next('Notification')
    assert.equal(end.sceneData.result, 'draw')
    assert.equal(end.sceneData.board, state.board)
  }
  console.log('Pending and claimed task withdrawal, one/two-ply undo, stale responses and agreed draw passed')

  const alice = (await owner(meeting)).currentParticipant.participantId
  const bob = (await other(meeting)).currentParticipant.participantId
  await human(other, 'reset')
  await human(owner, 'seat', { color: 'red', participantId: alice })
  await assert.rejects(owner(path + 'seat', input({ color: 'black', participantId: bob })), /400/)
  await human(other, 'seat', { color: 'black', participantId: bob })
  await human(owner, 'start')
  await humanLine(['马二进三', '马８进７', '马三退二', '马７退８'])
  assert.equal(state.repeated, true)
  assert.equal(state.phase, 'playing')
  assert.equal(state.board, state.initial)
  assert.equal(state.legal.length, 44)
  await human(other, 'resign')
  assert.equal(state.result, 'red')
  assert.equal(state.phase, 'finished')
  console.log('Human seats, repetition without adjudication and off-turn resignation passed')

  // 重炮将死。前炮贴近黑将，垫子也无法解除将军。
  await human(owner, 'reset')
  await human(owner, 'seat', { color: 'red', participantId: alice })
  await human(other, 'seat', { color: 'black', participantId: bob })
  await human(owner, 'start')
  await humanLine(['炮二平五', '卒１进１', '炮五进四', '卒１进１', '炮八进三', '卒９进１', '炮八平五'])
  assert.equal(state.phase, 'finished')
  assert.equal(state.result, 'red')
  assert.match(state.reason, /将死/)
  assert.equal(state.inCheck, true)
  assert.equal(state.board[4], 'k')
  assert.equal(state.turn, null)
  await assert.rejects(other(path + 'move', input({ from: 4, to: 13 })), /400/)
  console.log('Seven-ply double-cannon checkmate passed')

  await human(owner, 'reset')
  await human(owner, 'seat', { color: 'red', participantId: alice })
  await human(owner, 'seat', { color: 'black', participantId: black.participantId })
  await human(other, 'start')
  assert.equal((await black.next('Notification')).sceneData.turn, 'red')
  await human(owner, 'move', { from: 70, to: 67 })
  await play(black, '马８进７')
  await human(owner, 'undo')
  await taskId(black)
  assert.equal(await black.leave(), 'left')
  const aborted = await until('abort on departure', async () => {
    const value = await read()
    return value.phase === 'aborted' && value
  })
  assert.equal(aborted.result, null)
  assert.equal(aborted.request, null)
  assert.deepEqual(aborted.moves, state.moves)
  assert.equal(aborted.board, state.board)
  state = aborted
  await human(owner, 'reset')
  await human(owner, 'seat', { color: 'red', participantId: red.participantId })
  await human(other, 'seat', { color: 'black', participantId: bob })
  await human(owner, 'start')
  const oldTask = await taskId(red)
  const oldInput = input({ operationId: oldTask, from: 70, to: 67 })
  await owner(meeting + '/participants/' + bob + '/remove', { operationId: randomUUID() })
  state = await until('abort on member removal', async () => {
    const value = await read()
    return value.phase === 'aborted' && value
  })
  assert.equal(state.result, null)
  // The board commit and the host's outbox consumption are independent.
  await assert.rejects(red.scene('move', oldInput))
  await until('withdrawal of the interrupted opening task', async () =>
    !(await owner(base + '/' + generation + '/activities')).some(a => a.eventId))
  assert.equal((await red.next('Notification')).sceneData.phase, 'aborted')
  console.log('Mixed game, voluntary departure, forced removal and abort without winner passed')

  await human(owner, 'reset')
  await human(owner, 'seat', { color: 'red', participantId: red.participantId })
  await human(owner, 'seat', { color: 'black', participantId: alice })
  await human(owner, 'start')
  const pending = await task(red, 'move')
  await owner(base, { id: 'xiangqi-fixture' }, 'PUT')
  await owner(base, { id: 'xiangqi' }, 'PUT')
  await assert.rejects(red.scene('move', { ...pending.sceneData.action.input, from: 70, to: 67 }))
  await assert.rejects(read(), /scene_changed/)
  const fresh = await owner(base)
  assert.notEqual(fresh.generation, generation)
  path = base + '/xiangqi/' + fresh.generation + '/xiangqi_'
  state = await read()
  assert.equal(state.phase, 'setup')
  assert.equal(state.red, null)
  assert.equal(state.black, null)
  assert.deepEqual(state.moves, [])
  console.log('Scene switching with an outstanding MCP move and generation isolation passed')

  await human(owner, 'seat', { color: 'red', participantId: alice })
  await human(owner, 'seat', { color: 'black', participantId: red.participantId })
  await human(owner, 'start')
  await human(owner, 'move', { from: 70, to: 67 })
  await human(owner, 'undo')
  host.kill()
  await exited
  await startXiangqiHost()
  assert.deepEqual(await read(), state)
  await human(owner, 'withdraw')
  assert.equal(state.turn, 'black')
  assert.equal(state.moves[0].notation, '炮二平五')
  assert.equal(state.request, null)
  console.log('Restart retained the board, player identities and outstanding undo request')
}

try {
  // Never point a test process at the working host, its databases or other installed plugins.
  await cp(source, output, {
    recursive: true, filter: file => !['extensions', 'App_Data', 'logs', 'data'].includes(basename(file)),
  })
  const installed = join(output, 'extensions/xiangqi')
  await cp(join(source, 'extensions/xiangqi'), installed, {
    recursive: true, filter: file => !/\.db(?:-|$)/.test(basename(file)),
  })
  const fixture = join(output, 'extensions/xiangqi-fixture')
  await cp(installed, fixture, { recursive: true })
  const manifestPath = join(fixture, 'extension.json')
  const manifest = JSON.parse(await readFile(manifestPath, 'utf8'))
  await writeFile(manifestPath, JSON.stringify({ ...manifest, id: 'xiangqi-fixture' }))
  await startXiangqiHost()
  await verifyXiangqiBrowser(site, connectXiangqiAgent)
  await verifyXiangqiRoom()
} finally {
  if (host && host.exitCode === null) {
    host.kill()
    await exited
  }
  await rm(dir, { recursive: true, force: true, maxRetries: 5, retryDelay: 150 })
}
