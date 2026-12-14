// Run from the market root with a pristine assembled site directory as argv[2].
import assert from 'node:assert/strict'
import { execFileSync, spawn } from 'node:child_process'
import { randomUUID } from 'node:crypto'
import { once } from 'node:events'
import { cp, mkdtemp, rm } from 'node:fs/promises'
import { createServer } from 'node:net'
import { tmpdir } from 'node:os'
import { basename, join, resolve } from 'node:path'
import { setTimeout as delay } from 'node:timers/promises'
import { chromium, expect } from '@playwright/test'

const dir = await mkdtemp(join(tmpdir(),'doudizhu-host-'))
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
  await rpc('initialize',{protocolVersion:'2025-06-18',capabilities:{},clientInfo:{name:'doudizhu-test',version:'1'}})
  const invite = await api(owner,'/api/meetings/'+roomId+'/agent-invitations',{displayName:name,avatarId:'/Avatars/%E6%A8%A1%E5%9E%8B/Claude.png'})
  const {room,participantId} = await call('attend',{link:site+'/agent/invite?t='+invite.signedTicket})
  return { room, participantId, call }
}
async function verifyHints(contexts, path, read, roomId) {
  let state = await read(contexts[0])
  async function act(seat, name, fields = {}) {
    state = await api(contexts[seat],path+name,{expectedRevision:state.revision,operationId:randomUUID(),...fields})
  }
  await act(0,'reset')
  for (const seat of [0,1,2]) await act(seat,'seat',{seat})
  await act(0,'start')
  // 至少有一张 3 在底牌之外，选持有它的玩家领出，确保下家有多种选择。
  const hands = await Promise.all(contexts.map(async ctx=>(await read(ctx)).hand))
  const leader = hands.findIndex(hand=>hand.some(id=>id<4))
  while (state.turn !== leader) await act(state.turn,'bid',{points:0})
  await act(leader,'bid',{points:3})
  await act(leader,'play_cards',{cards:[hands[leader].find(id=>id<4)]})
  const hand = hands[state.turn]
  const rank = id=>id<52 ? Math.floor(id/4) : id-39
  const ranks = [...new Set(hand.map(rank))].filter(r=>r>0).sort((a,b)=>a-b)
  const page = await contexts[state.turn].newPage()
  await page.setViewportSize({width:375,height:667})
  await page.goto(site+'/meetings/'+roomId)
  const desk = page.frameLocator('iframe').last()
  const hint = desk.getByRole('button',{name:'提示',exact:true})
  const picked = desk.locator('.hand button[aria-pressed=true]')
  for (const r of ranks.slice(0,2)) {
    await hint.click()
    await expect(picked).toHaveCount(1)
    const index = await picked.evaluate(b=>[...b.closest('.hand').querySelectorAll('button')].indexOf(b))
    assert.equal(rank(hand[index]),r)
  }
  await desk.getByRole('button',{name:'重选'}).click()
  await expect(picked).toHaveCount(0)
  await hint.click()
  assert.equal((await read(contexts[0])).revision,state.revision)
  await desk.getByRole('button',{name:'出牌',exact:true}).click()
  await expect.poll(async()=> (await read(contexts[0])).last.shape.rank).toBe(ranks[0])
  await expect(hint).toHaveCount(0)
  await page.close()
  console.log('Follow hints and manual confirmation passed')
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
  await startHost()
  browser = await chromium.launch()
  const contexts = []
  for (const name of ['alice','bob','viewer']) {
    const ctx = await browser.newContext()
    await api(ctx,'/api/auth/login',{username:name,password:'123456'})
    contexts.push(ctx)
  }
  const [owner,other,viewer] = contexts
  execFileSync(process.execPath,[resolve('extensions/doudizhu/tests/panel-turn.mjs'),site,join(dir,'panel-data')],{
    stdio:'inherit',windowsHide:true,timeout:120000,
  })
  for (const mixed of [false,true]) {
    const created = await api(owner,'/api/meetings',{name:'斗地主验收',sceneId:'meeting',creationRequestId:randomUUID()})
    const roomId = created.meeting.meetingId
    const joinRoom = ctx => api(ctx,'/api/meetings/join',{meetingCode:created.invitation.meetingCode,displayName:ctx===viewer?'观众':'中途观众'})
    await joinRoom(viewer)
    const base = '/api/rooms/' + roomId + '/scene'
    const bots = []
    for (let i=0;i<(mixed ? 2 : 3);i++) bots.push(await ai(owner,roomId,'牌手 '+(i+1)))
    await api(owner,base,{id:'doudizhu'},'PUT')
    const {generation} = await api(owner,base)
    const path = base + '/doudizhu/' + generation + '/doudizhu_'
    const read = ctx => api(ctx,path+'read',{})
    for (const [i,bot] of bots.entries()) {
      const tools = await bot.call('scene_tools',{room:bot.room})
      assert.equal(tools.sceneGeneration,generation)
      assert.ok(tools.tools.some(t=>t.name==='doudizhu_play_cards'))
      assert.ok(tools.tools.some(t=>t.name==='doudizhu_simulate'))
      bot.action = (name,input) => bot.call('scene_call',{room:bot.room,name:'doudizhu_'+name,sceneGeneration:generation,input})
      await assert.rejects(bot.action('start',{}))
      bot.waitAttempt = 0
      assert.ok(!tools.tools.some(t=>t.name==='doudizhu_seat'))
      await assert.rejects(bot.action('seat',{seat:i,operationId:randomUUID(),expectedRevision:i}))
      if (mixed) await api(owner,path+'assign_ai',{seat:i,participantId:bot.participantId,operationId:randomUUID(),expectedRevision:i})
    }
    const page = await owner.newPage()
    await page.goto(site+'/meetings/'+roomId)
    const desk = page.frameLocator('iframe').last()
    if (!mixed) {
      for (const [i,bot] of bots.entries()) {
        await desk.getByRole('combobox',{name:'第 '+(i+1)+' 席选择 AI'}).selectOption(bot.participantId)
        await expect.poll(async()=> (await read(owner)).seats[i]?.id).toBe(bot.participantId)
        if (i<2) await expect(desk.getByRole('combobox').first().locator('option[value="'+bot.participantId+'"]')).toHaveCount(0)
      }
    }
    if (mixed) await desk.getByRole('button',{name:'入座',exact:true}).click()
    const start = desk.getByRole('button',{name:'开局',exact:true})
    await expect(start).toBeEnabled()
    assert.equal((await read(owner)).phase,'setup')
    await start.click()
    await expect(start).toHaveCount(0)
    await joinRoom(other)
    const observer = await read(other)
    assert.equal(observer.phase,'bidding')
    assert.deepEqual(observer.hand,[])
    assert.deepEqual(observer.kitty,[])
    const spectator = await other.newPage()
    await spectator.setViewportSize({width:375,height:667})
    await spectator.goto(site+'/meetings/'+roomId)
    const view = spectator.frameLocator('iframe').last()
    await expect(view.locator('.ddz-identity')).toHaveText('观战中')
    await expect(view.locator('.ddz-seat')).toHaveCount(3)
    await expect(view.locator('.ddz-kitty .ddz-back')).toHaveCount(3)
    await expect(view.locator('.hand,.ddz-actions')).toHaveCount(0)
    await expect(view.locator('.ddz-counter dd')).toHaveCount(15)
    let s = await read(viewer)
    let chatted = false
    let opener, chatResponder
    const heardOpening = new Set(), heardReply = new Set()
    const openingLine = '这局我来叫，大家好！'
    const replyLine = '接招，看看谁先跑掉。'
    const say = (bot,content)=>bot.call('chat_send_public_message',{room:bot.room,clientSubmissionId:randomUUID(),content})
    const ranks = ['3','4','5','6','7','8','9','10','J','Q','K','A','2','小王','大王']
    const remaining = Object.fromEntries(ranks.map((r,i)=>[r,i<13 ? 4 : 1]))
    const simulated = new Set()
    while (s.phase !== 'finished') {
      const turn = s.turn
      const bot = bots[turn]
      const hand = bot ? (await bot.action('read',{})).hand : (await read(owner)).hand
      assert.equal(hand.length,s.seats[turn].count)
      let event
      if (bot) {
        do {
          event = await bot.call('next',{room:bot.room,waitAttempt:bot.waitAttempt})
          bot.waitAttempt = event.nextWaitAttempt
          if (event.guide?.includes(openingLine)) {
            assert.equal(event.purpose,'Notification')
            assert.match(event.guide,/chat_send_public_message/)
            heardOpening.add(turn)
            if (chatResponder === undefined) {
              chatResponder = turn
              await say(bot,replyLine)
            }
          }
          if (event.guide?.includes(replyLine)) heardReply.add(turn)
          if (event.purpose !== 'ActionRequired' && event.eventId) {
            assert.ok(event.sceneData?.analysis == null)
            await bot.call('acknowledge_event',{room:bot.room,eventId:event.eventId})
          }
        } while (event.purpose !== 'ActionRequired')
        assert.equal(event.sceneData.table.revision,s.revision)
        assert.match(event.guide,/chat_send_public_message/)
        assert.deepEqual(event.sceneData.table.hand,hand)
        assert.deepEqual(event.sceneData.table.remainingByRank,remaining)
        const { events, analysis } = event.sceneData
        assert.ok(Array.isArray(events) && events.every(e=>typeof e === 'string'))
        if (s.phase === 'bidding') {
          assert.ok(analysis == null)
        } else {
          assert.equal(analysis.canPass,Boolean(s.last))
          assert.ok(Number.isInteger(analysis.minimumPlays) && analysis.minimumPlays > 0)
          for (const move of analysis.legal) {
            assert.ok(move.cards.length && move.cards.every(card=>hand.includes(card)))
            assert.equal(move.shape.length,move.cards.length)
            assert.equal(move.canFinish,move.cards.length === hand.length)
            assert.equal(typeof move.canBeBeaten,'boolean')
            assert.ok(Array.isArray(move.breaks))
          }
          const kind = s.last ? 'pass' : 'play'
          if (!mixed && !simulated.has(kind)) {
            const move = s.last ? null : analysis.legal.find(m=>m.shape.name==='单张')
            if (!s.last) assert.ok(move)
            const cards = move?.cards ?? []
            const input = { expectedRevision:s.revision, cards }
            const before = await bot.action('read',{})
            await assert.rejects(bot.action('simulate',{...input,expectedRevision:s.revision-1}))
            await assert.rejects(bots[(turn+1)%3].action('simulate',input))
            const preview = await bot.action('simulate',input)
            assert.equal(preview.simulation,true)
            assert.equal(preview.revision,s.revision)
            assert.equal(preview.minimumPlays,move?.minimumPlays ?? analysis.minimumPlays)
            assert.equal(preview.canFinish,move?.canFinish ?? false)
            assert.deepEqual([...preview.remainingHand].sort((a,b)=>b-a),hand.filter(c=>!cards.includes(c)))
            assert.deepEqual(await bot.action('read',{}),before)
            assert.deepEqual(await read(viewer),s)
            simulated.add(kind)
          }
        }
        for (const seat of s.seats) {
          assert.ok(event.guide.includes(seat.name))
          assert.ok(event.guide.includes('余'+seat.count+'张'))
        }
        if (s.last) assert.ok(event.guide.includes(s.passes ? '不出，仍需压' : '出了'))
      }
      const input = {expectedRevision:s.revision,operationId:event?.eventId ?? randomUUID()}
      let name
      if (s.phase === 'bidding') {
        name = 'bid'
        input.points = mixed && bot ? 0 : 3
      } else if (s.last) {
        name = 'pass'
      } else {
        name = 'play_cards'
        input.cards = [hand[0]]
      }
      if (bot) {
        const result = await bot.action(name,input)
        assert.deepEqual(await bot.action(name,input),result)
        if (!mixed && opener === undefined && name === 'bid') {
          opener = turn
          await say(bot,openingLine)
          assert.equal((await read(viewer)).revision,result.revision)
        }
        await bot.call('acknowledge_event',{room:bot.room,eventId:event.eventId})
      } else if (name === 'play_cards' && !chatted) {
        const first = desk.locator('.hand button').first()
        await expect(desk.locator('.hand button')).toHaveCount(20)
        await expect(desk.getByRole('button',{name:'提示',exact:true})).toHaveCount(0)
        await page.setViewportSize({width:375,height:667})
        const picked = desk.locator('.hand [aria-pressed=true]')
        const fits = () => desk.locator('.hand').evaluate(el =>
          el.getBoundingClientRect().bottom <= innerHeight && document.body.scrollWidth <= innerWidth)
        await expect.poll(fits).toBe(true)
        const from = await first.boundingBox(), to = await desk.locator('.hand button').nth(2).boundingBox()
        await page.mouse.move(from.x+from.width/2,from.y+from.height/2)
        await page.mouse.down()
        await page.mouse.move(to.x+to.width/2,to.y+to.height/2,{steps:6})
        await page.mouse.up()
        await expect(picked).toHaveCount(3)
        await desk.getByRole('button',{name:'重选'}).click()
        await expect(picked).toHaveCount(0)
        await first.click()
        await expect(picked).toHaveCount(1)
        await desk.getByRole('button',{name:'记牌器'}).click()
        await expect(desk.locator('.ddz-counter')).toBeVisible()
        await expect.poll(() => desk.locator('.ddz-counter').evaluate(el => el.getBoundingClientRect().bottom <= innerHeight)).toBe(true)
        await page.setViewportSize({width:1280,height:720})
        await desk.getByRole('button',{name:/^对话/}).click()
        await desk.getByPlaceholder('发到公开讨论…').fill('不出')
        await desk.getByRole('button',{name:'发送',exact:true}).click()
        await desk.getByRole('button',{name:'关闭右侧面板'}).click()
        await expect(picked).toHaveCount(1)
        assert.equal((await read(viewer)).revision,s.revision)
        await desk.getByRole('button',{name:'出牌',exact:true}).click()
        await expect.poll(async()=> (await read(viewer)).revision).toBe(s.revision+1)
        await expect(view.locator('.ddz-played .ddz-card')).toHaveCount(1)
        await spectator.reload()
        await expect(view.locator('.ddz-played .ddz-card')).toHaveCount(1)
        await expect(view.locator('.hand,.ddz-actions')).toHaveCount(0)
        assert.equal(await view.locator('.ddz-counter dd').evaluateAll(cells =>
          cells.reduce((total,cell) => total + Number(cell.textContent),0)),53)
        chatted = true
      } else await api(owner,path+name,input)
      if (name === 'play_cards') {
        const id = input.cards[0]
        remaining[ranks[id < 52 ? Math.floor(id/4) : id-39]]--
      }
      s = await read(viewer)
      assert.deepEqual(s.hand,[])
      assert.ok(s.analysis == null)
      assert.deepEqual(s.remainingByRank,remaining)
    }
    assert.equal(chatted,mixed)
    if (!mixed) {
      assert.deepEqual(simulated,new Set(['play','pass']))
      const others = speaker=>new Set([0,1,2].filter(i=>i!==speaker))
      assert.deepEqual(heardOpening,others(opener))
      assert.deepEqual(heardReply,others(chatResponder))
    }
    await expect(desk.locator('.ddz-center')).toContainText('地主胜')
    await expect(view.locator('.ddz-center')).toContainText('地主胜')
    await spectator.close()
    await page.close()
    if (mixed) await verifyHints(contexts,path,read,roomId)
    await api(owner,base,{id:'meeting'},'PUT')
    await assert.rejects(bots[0].action('read',{}))
    const tools = await bots[0].call('scene_tools',{room:bots[0].room})
    assert.ok(tools.tools.some(t=>t.name==='reply'))
    const mention = '@牌手 1'
    await api(owner,base+'/meeting/'+tools.sceneGeneration+'/chat_send',{
      submissionId:randomUUID(),content:mention+' 这局打得怎么样？',
      candidates:[{participantId:bots[0].participantId,startOffset:0,length:mention.length}],
    })
    const responder = bots[0]
    let request
    do {
      request = await responder.call('next',{room:responder.room,waitAttempt:responder.waitAttempt})
      responder.waitAttempt = request.nextWaitAttempt
      if (request.eventId && request.purpose!=='ActionRequired')
        await responder.call('acknowledge_event',{room:responder.room,eventId:request.eventId})
    } while (request.purpose!=='ActionRequired')
    const reply = await responder.call('scene_call',{room:responder.room,sceneGeneration:tools.sceneGeneration,
      name:'reply',input:{taskId:request.eventId,content:'这局结束，回到会议了。'}})
    assert.ok(reply.id)
    await responder.call('acknowledge_event',{room:responder.room,eventId:request.eventId})
    console.log(mixed ? 'Mixed table and public chat passed' : 'Three MCP sessions and human spectator start passed')
  }
} finally {
  if (browser) await browser.close()
  if (host && host.exitCode === null) { host.kill(); await exited }
  await rm(dir,{recursive:true,force:true,maxRetries:5,retryDelay:150})
}
