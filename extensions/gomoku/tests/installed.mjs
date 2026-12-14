// Run from the market root with a pristine assembled site directory as argv[2].
import assert from 'node:assert/strict'
import { spawn } from 'node:child_process'
import { randomUUID } from 'node:crypto'
import { once } from 'node:events'
import { cp, mkdtemp, readFile, rm, writeFile } from 'node:fs/promises'
import { createServer } from 'node:net'
import { tmpdir } from 'node:os'
import { basename, join, resolve } from 'node:path'
import { setTimeout as delay } from 'node:timers/promises'
import { chromium, expect } from '@playwright/test'

const dir = await mkdtemp(join(tmpdir(),'gomoku-host-'))
const output = join(dir,'host')
const reserve = createServer().listen(0,'127.0.0.1')
await once(reserve,'listening')
const site = 'http://127.0.0.1:' + reserve.address().port
await new Promise(done => reserve.close(done))
const headers = {Origin:site}
let host, exited, browser
async function api(context, path, data, method = data === undefined ? 'GET' : 'POST') {
  const response = await context.request.fetch(site+path,{method,headers,data})
  assert.ok(response.ok(), path + ' ' + response.status() + ' ' + (response.ok() ? '' : await response.text()))
  const body = await response.text()
  return body ? JSON.parse(body) : null
}
function checkBoard(event,moves,result=null) {
  const {board,turn,lastMove,stones:{black,white}} = event.sceneData
  assert.deepEqual(event.sceneData.moves,moves)
  assert.equal(event.sceneData.phase,result ? 'finished' : 'playing')
  assert.equal(event.sceneData.result,result)
  assert.equal(turn,result ? null : moves.length%2 ? 'white' : 'black')
  const last = moves.at(-1)
  assert.deepEqual(lastMove,last ? {color:last.color,x:last.x,y:last.y,ply:moves.length} : null)
  for (const [side,stones] of Object.entries({black,white}))
    assert.deepEqual(stones,moves.filter(m=>m.color===side).map(({x,y})=>({x,y})))
  assert.deepEqual(board.columns.trim().split(/\s+/),['y',...'ABCDEFGHIJKLMNO'])
  const rows = board.rows
  assert.equal(rows.length,15)
  const expected = Array.from({length:15},()=>Array(15).fill('.'))
  for (const {x,y,color} of moves) expected[y-1][x-1] = color==='black' ? 'X' : 'O'
  for (const [i,line] of rows.entries())
    assert.deepEqual(line.trim().split(/\s+/),[String(i+1),...expected[i]])
  if (moves.length) {
    const {x,y} = moves.at(-1)
    assert.ok(event.guide.includes('ABCDEFGHIJKLMNO'[x-1]+String(y)))
  }
}
async function ai(owner, roomId, name) {
  let session, seq = 0
  async function rpc(method,params) {
    const id = ++seq
    const res = await fetch(site+'/mcp',{method:'POST',headers:{'Content-Type':'application/json',Accept:'application/json, text/event-stream',
      ...(session ? {'Mcp-Session-Id':session} : {})},signal:AbortSignal.timeout(20000),body:JSON.stringify({jsonrpc:'2.0',id,method,params})})
    assert.ok(res.ok,method + ' ' + res.status)
    session ??= res.headers.get('Mcp-Session-Id')
    const body = await res.text()
    const replies = body.trimStart().startsWith('{') ? [JSON.parse(body)] : body.split(/\r?\n/).filter(l=>l.startsWith('data:')).map(l=>JSON.parse(l.slice(5)))
    const reply = replies.find(r=>r.id===id)
    assert.ok(reply && !reply.error,JSON.stringify(reply?.error))
    return reply.result
  }
  async function call(name,args) {
    const result = await rpc('tools/call',{name,arguments:args})
    assert.ok(!result.isError,result.content[0].text)
    return JSON.parse(result.content[0].text)
  }
  await rpc('initialize',{protocolVersion:'2025-06-18',capabilities:{},clientInfo:{name:'gomoku-test',version:'1'}})
  const invite = await api(owner,'/api/meetings/'+roomId+'/agent-invitations',{displayName:name,avatarId:'/Avatars/%E6%A8%A1%E5%9E%8B/Claude.png'})
  const {room,participantId} = await call('attend',{link:site+'/agent/invite?t='+invite.signedTicket})
  const tools = await call('scene_tools',{room})
  assert.deepEqual(tools.tools.map(t=>t.name).filter(name=>name.startsWith('gomoku_')).sort(),['gomoku_move','gomoku_read','gomoku_resign','gomoku_simulate'])
  const scene = (name,input) => call('scene_call',{room,name,input,sceneGeneration:tools.sceneGeneration})
  await assert.rejects(scene('gomoku_start',{}))
  const welcome = await call('next',{room,waitAttempt:0})
  assert.equal(welcome.purpose,'Notification')
  assert.match(welcome.guide,/连续五枚及以上/)
  assert.doesNotMatch(welcome.guide,/gomoku_|expectedRevision|你执/)
  await call('acknowledge_event',{room,eventId:welcome.eventId})
  let waitAttempt = welcome.nextWaitAttempt
  async function next() {
    const event = await call('next',{room,waitAttempt})
    waitAttempt = event.nextWaitAttempt
    return event
  }
  return {participantId,read:()=>scene('gomoku_read',{}),submit:input=>scene('gomoku_move',input),
    async hearOpponent(text) {
      const event = await next()
      assert.equal(event.purpose,'Notification')
      assert.ok(event.guide.includes(text), `期待棋手公屏消息「${text}」，实际收到：${event.guide}`)
      assert.match(event.guide,/chat_send_public_message/)
      await call('acknowledge_event',{room,eventId:event.eventId})
    },
    async result(final) {
      const event = await next()
      assert.equal(event.purpose,'Notification')
      assert.ok(event.guide.includes(final.result==='white'?'终局：白方胜':'终局：黑方胜'))
      checkBoard(event,final.moves,final.result)
      assert.deepEqual(event.sceneData,final)
      assert.ok(final.lines.length > 0)
      await call('acknowledge_event',{room,eventId:event.eventId})
    },
    async move(x,y,moves) {
    let event = await next()
    if (event.purpose==='Notification') {
      assert.match(event.guide,/你执白，.*对手.*目标/)
      checkBoard(event,[])
      assert.equal(event.sceneData.action,undefined)
      await call('acknowledge_event',{room,eventId:event.eventId})
      event = await next()
    }
    assert.equal(event.purpose,'ActionRequired')
    if (!moves.length) assert.match(event.guide,/你执黑，.*对手.*目标/)
    checkBoard(event,moves)
    const {action,analysis,...snapshot} = event.sceneData
    assert.match(event.guide,/gomoku_simulate/)
    assert.ok(Array.isArray(analysis.black.patterns) && Array.isArray(analysis.white.patterns))
    assert.ok(Array.isArray(analysis.moves))
    assert.deepEqual(snapshot,await scene('gomoku_read',{}))
    assert.equal(action.input.expectedRevision,snapshot.revision)
    assert.equal(action.input.operationId,event.eventId)
    if (!moves.length) {
      const expectedRevision = snapshot.revision
      const trial = await scene('gomoku_simulate',{expectedRevision,moves:['E8','E6','F8','F6','G8','H6','A1','I6']})
      assert.equal(trial.simulation,true)
      assert.deepEqual(trial.analysis.mustBlock,['G6'])
      assert.equal(trial.analysis.moves.find(m=>m.position==='H8').opponentCanWin,true)
      await assert.rejects(scene('gomoku_simulate',{expectedRevision,moves:['H8','H8']}))
      await assert.rejects(scene('gomoku_simulate',{expectedRevision:expectedRevision-1,moves:['H8']}))
      assert.deepEqual(snapshot,await scene('gomoku_read',{}))
    }
    const args = {room,...action,input:{...action.input,x,y}}
    const result = await call('scene_call',args)
    assert.deepEqual(await call('scene_call',args),result)
    await call('acknowledge_event',{room,eventId:event.eventId})
  }}
}
async function startHost() {
  host = spawn('dotnet',[join(output,'RoundTableMeeting.dll'),'--urls',site],{cwd:output,windowsHide:true,stdio:'ignore',env:{
    ...process.env,ASPNETCORE_ENVIRONMENT:'Development',Database__ConnectionString:'Data Source='+join(dir,'test.db'),
    Authentication__AllowedOrigins__1:site,Authentication__SeedAccounts__2__Username:'viewer',
    Authentication__SeedAccounts__2__Password:'123456',Authentication__SeedAccounts__2__Nickname:'Viewer'}})
  exited = once(host,'exit')
  for(let i=0;i<100;i++) {
    if (host.exitCode !== null) throw Error('Host exited: '+host.exitCode)
    if (await fetch(site+'/api/system/status').then(r=>r.ok).catch(()=>false)) return
    await delay(200)
  }
  throw Error('Test host did not become ready')
}
try {
  const source = resolve(process.argv[2])
  await cp(source,output,{recursive:true,filter:file=>!['App_Data','logs','counter'].includes(basename(file)) && !/\.db(?:-|$)/.test(basename(file))})
  // The scene switch test needs a second catalog entry even on a minimal host.
  const alternate = join(output,'extensions/gomoku-fixture')
  await cp(join(output,'extensions/gomoku'),alternate,{recursive:true,filter:file=>basename(file)!=='.market-managed'})
  const manifestPath = join(alternate,'extension.json')
  const manifest = JSON.parse(await readFile(manifestPath,'utf8'))
  headers['X-Scene-Version'] = manifest.version
  await writeFile(manifestPath,JSON.stringify({...manifest,id:'gomoku-fixture'}))
  await startHost()
  browser = await chromium.launch()
  const contexts = []
  for (const name of ['alice','bob','viewer']) {
    const ctx = await browser.newContext()
    await api(ctx,'/api/auth/login',{username:name,password:'123456'})
    contexts.push(ctx)
  }
  const [owner,other,viewer] = contexts
  for (const mode of ['human-human','human-agent','agent-agent']) {
    const created = await api(owner,'/api/meetings',{name:'五子棋 '+mode,sceneId:'gomoku',creationRequestId:randomUUID()})
    const room = created.meeting.meetingId
    for (const [ctx,displayName] of [[other,'白方玩家'],[viewer,'观战者']])
      await api(ctx,'/api/meetings/join',{meetingCode:created.invitation.meetingCode,displayName})
    const agents = []
    for (let i=0;i<mode.split('-').filter(p=>p==='agent').length;i++) agents.push(await ai(owner,room,'AI '+(i+1)))
    const base = '/api/rooms/'+room+'/scene'
    const status = await api(owner,base)
    const actionPath = base+'/gomoku/'+status.generation+'/'
    await assert.rejects(api(other,base,{id:'gomoku-fixture'},'PUT'),/403/)
    const empty = await api(owner,actionPath+'gomoku_read',{})
    assert.equal(empty.revision,0)
    if (agents.length) assert.deepEqual(await agents[0].read(),empty)
    const pages = await Promise.all(contexts.map(ctx=>ctx.newPage()))
    await Promise.all(pages.map(p=>p.goto(site+'/meetings/'+room)))
    const [black,white,observer] = pages.map(p=>p.frameLocator('iframe').last())
    for (const [i,color] of ['black','white'].entries()) {
      const frame = i===0 ? black : white
      const card = frame.locator('.seat').nth(i)
      if (mode.split('-')[i] === 'human') await card.getByText('自己入场').click()
      else await card.getByRole('combobox').selectOption(agents[mode==='agent-agent'?i:0].participantId)
    }
    const toggle=pages[2].locator('.workspace-members-toggle')
    const list=observer.getByRole('complementary',{name:'会议侧栏'})
    await toggle.click()
    await expect(list).toBeVisible()
    await expect(list.locator('.participant-list-item-name > .participant-badge:last-child').filter({hasText:/^黑方$/})).toHaveCount(1)
    await expect(list.locator('.participant-list-item-name > .participant-badge:last-child').filter({hasText:/^白方$/})).toHaveCount(1)
    await expect(list.locator('.participant-list-item-name > .participant-badge:last-child').filter({hasText:/^观战$/})).not.toHaveCount(0)
    await expect(list.getByRole('tab',{name:'对话'})).toBeVisible()
    await expect(list.getByText('我',{exact:true})).toBeVisible()
    await expect(list.getByText('创建者',{exact:true})).toBeVisible()
    await list.getByRole('button',{name:'退出会议',exact:true}).click()
    const leaveDialog=pages[2].getByRole('dialog',{name:'退出会议'})
    await expect(leaveDialog).toBeVisible()
    await leaveDialog.getByRole('button',{name:/取\s*消/}).click()
    await expect(leaveDialog).toBeHidden()
    await toggle.click()
    await expect(list).toHaveCount(0)
    if (mode === 'human-agent') {
      await expect(black.getByRole('button',{name:'开始对局'})).toBeEnabled()
      await expect(observer.getByRole('button',{name:'开始对局'})).toBeEnabled()
      await black.getByRole('button',{name:'离开棋位'}).click()
      const start = observer.getByRole('button',{name:'开始对局'})
      await expect(start).toBeDisabled()
      await observer.getByRole('button',{name:'移出 AI'}).click()
      await black.locator('.seat').first().getByText('自己入场').click()
      const whiteSeat = white.locator('.seat').last()
      await whiteSeat.getByRole('combobox').selectOption(agents[0].participantId)
    }
    await observer.getByRole('button',{name:'开始对局'}).click()
    const read = () => api(owner,actionPath+'gomoku_read',{})
    await expect.poll(async () => (await read()).phase).toBe('playing')
    const input = {operationId:randomUUID(),expectedRevision:(await read()).revision,x:1,y:1}
    await assert.rejects(api(viewer,actionPath+'gomoku_move',input),/400/)
    if (mode === 'human-agent') await assert.rejects(agents[0].submit(input))
    if (mode === 'agent-agent') {
      for (const invalid of [{x:16},{y:0},{x:1.25},{expectedRevision:2}])
        await assert.rejects(agents[0].submit({...input,...invalid}))
      assert.equal((await agents[0].read()).revision,3)
    }
    const whiteWins = mode==='human-agent'
    const played = []
    for (let n=0;n<(whiteWins?10:9);n++) {
      const i = n%2, x = whiteWins && i===0 && n===8 ? 8 : Math.floor(n/2)+1, y = i+1
      if (mode==='human-human' && n===0) {
        // Delay the invalidation read and return the snapshot from before the move.
        await expect(black.getByRole('button',{name:'1,1 空',exact:true})).toBeEnabled()
        const beforeMove = await read()
        let release, delivered
        const resume = new Promise(resolve=>{release=resolve})
        const finished = new Promise(resolve=>{delivered=resolve})
        const pattern = '**/gomoku_read'
        await pages[0].route(pattern,async route=>{
          await resume
          await route.fulfill({json:beforeMove})
          delivered()
        },{times:1})
        try {
          await black.getByRole('button',{name:'1,1 空',exact:true}).click()
          await expect(black.locator('.point.black')).toHaveCount(1)
        } finally { release() }
        await Promise.race([finished,delay(6000).then(()=>{throw Error('Expected board change event')})])
        await expect(black.locator('.heading')).toContainText('轮到白方')
      } else if (mode.split('-')[i] === 'agent') await agents[mode==='agent-agent'?i:0].move(x,y,played)
      else await (i===0?black:white).getByRole('button',{name:x+','+y+' 空',exact:true}).click()
      played.push({x,y,color:i===0?'black':'white'})
      if (mode==='human-agent' && n===1) {
        // Black speaks while white is waiting. A plain public message should arrive before black moves again.
        const text = '你猜我下一手往哪走？'
        await black.getByRole('button',{name:'对话',exact:true}).click()
        await black.getByPlaceholder('发到公开讨论…').fill(text)
        await black.getByRole('button',{name:'发送',exact:true}).click()
        await agents[0].hearOpponent(text)
        await black.getByRole('button',{name:'关闭右侧面板'}).click()
      }
    }
    for (const frame of [black,white,observer]) {
      await expect(frame.locator('.heading')).toContainText(whiteWins?'白方胜':'黑方胜')
      await expect(frame.locator('.point.win')).toHaveCount(5)
      await expect(frame.locator('.win-line')).toHaveCount(1)
      await expect(frame.locator('.point.last')).toHaveCount(1)
      await expect(frame.locator('.point:enabled')).toHaveCount(0)
    }
    const final = await read()
    assert.equal(final.phase,'finished')
    for (const agent of agents) await agent.result(final)
    if (agents.length) assert.deepEqual(await agents[0].read(),final)
    await assert.rejects(api(owner,actionPath+'gomoku_move',{...input,expectedRevision:final.revision}),/400/)
    if (mode === 'human-agent') {
      await observer.getByRole('button',{name:'返回开局'}).click()
      for (const frame of [black,white,observer])
        await expect(frame.getByRole('button',{name:'自己入场'})).toHaveCount(2)
      const setup = await agents[0].read()
      assert.equal(setup.phase,'setup')
      assert.equal(setup.revision,final.revision+1)
      assert.deepEqual(setup.moves,[])
    }
    if (mode === 'human-human') {
      await observer.getByRole('button',{name:'返回开局'}).click()
      await black.locator('.seat').first().getByText('自己入场').click()
      await white.locator('.seat').last().getByText('自己入场').click()
      await observer.getByRole('button',{name:'开始对局'}).click()
      await expect(observer.getByRole('button',{name:'投降',exact:true})).toHaveCount(0)
      const resign = white.getByRole('button',{name:'投降',exact:true})
      await resign.click()
      await white.getByRole('dialog').getByRole('button',{name:'取消'}).click()
      await expect(resign).toBeVisible()
      await resign.click()
      await white.getByRole('button',{name:'确认投降'}).click()
      for (const frame of [black,white,observer])
        await expect(frame.locator('.heading')).toContainText('白方投降 · 黑方胜')
      assert.equal((await read()).moves.length,0)
      await toggle.click()
      await list.getByRole('button',{name:'退出会议',exact:true}).click()
      await leaveDialog.getByRole('button',{name:'确认退出'}).click()
      await expect(list).toHaveCount(0)
      assert.equal((await api(viewer,'/api/meetings/'+room)).membershipState,'left')
    }
    console.log(mode+' passed')
    await Promise.all(pages.map(p=>p.close()))
    if (mode === 'agent-agent') {
      host.kill()
      await exited
      await startHost()
      assert.deepEqual(await read(),final)
      await api(owner,base,{id:'gomoku-fixture'},'PUT')
      await api(owner,base,{id:'gomoku'},'PUT')
      const fresh = await api(owner,base)
      assert.notEqual(fresh.generation,status.generation)
      await assert.rejects(read(),/scene_changed/)
      assert.equal((await api(owner,base+'/gomoku/'+fresh.generation+'/gomoku_read',{})).revision,0)
      console.log('host restart and scene generation isolation passed')
    }
  }
} finally {
  if (browser) await browser.close()
  if (host && host.exitCode === null) { host.kill(); await exited }
  await rm(dir,{recursive:true,force:true,maxRetries:5,retryDelay:150})
}
