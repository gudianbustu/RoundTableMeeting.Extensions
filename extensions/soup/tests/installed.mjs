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

const dir = await mkdtemp(join(tmpdir(),'soup-host-'))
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
  await rpc('initialize',{protocolVersion:'2025-06-18',capabilities:{},clientInfo:{name:'soup-test',version:'1'}})
  const invite = await api(owner,'/api/meetings/'+roomId+'/agent-invitations',{displayName:name,avatarId:'/Avatars/%E6%A8%A1%E5%9E%8B/Claude.png'})
  const {room,participantId} = await call('attend',{link:site+'/agent/invite?t='+invite.signedTicket})
  const tools = await call('scene_tools',{room})
  assert.deepEqual(tools.tools.find(t=>t.name==='soup_clues').inputSchema.required,['roundId'])
  const scene = (name,input) => call('scene_call',{room,name,input,sceneGeneration:tools.sceneGeneration})
  const welcome = await call('next',{room,waitAttempt:0})
  assert.equal(welcome.purpose,'Notification')
  await call('acknowledge_event',{room,eventId:welcome.eventId})
  let waitAttempt = welcome.nextWaitAttempt
  async function next() {
    const event = await call('next',{room,waitAttempt})
    waitAttempt = event.nextWaitAttempt
    return event
  }
  return {scene,next,ack:event=>call('acknowledge_event',{room,eventId:event.eventId}),
    say:content=>call('chat_send_public_message',{room,clientSubmissionId:randomUUID(),content})}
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
  browser = await chromium.launch({channel:'chrome'})
  const contexts = []
  for (const name of ['alice','bob','viewer']) {
    const ctx = await browser.newContext()
    await api(ctx,'/api/auth/login',{username:name,password:'123456'})
    contexts.push(ctx)
  }
  const [owner,other,viewer] = contexts
  const created = await api(owner,'/api/meetings',{name:'海龟汤验收',sceneId:'soup',creationRequestId:randomUUID()})
  const room = created.meeting.meetingId
  for (const [ctx,displayName] of [[other,'林夕'],[viewer,'星河']])
    await api(ctx,'/api/meetings/join',{meetingCode:created.invitation.meetingCode,displayName})
  const pages = await Promise.all(contexts.map(ctx=>ctx.newPage()))
  for (const p of pages) p.on('pageerror',e=>console.error(e.message))
  await Promise.all(pages.map(p=>p.goto(site+'/meetings/'+room)))
  const [author,player,watch] = pages.map(p=>p.frameLocator('iframe').last())
  const click = (frame,label)=>frame.getByRole('button',{name:label,exact:true}).click({timeout:10000})
  await click(author,'担任主持人')
  await click(player,'加入推理')
  await author.getByLabel('标题').fill('熄灯之后')
  await author.getByLabel('汤面').fill('男人睡前关了灯。第二天早上，他听到一则新闻，立刻意识到，昨晚有很多人因他而死。他只是关了灯，为什么会这样？')
  await author.getByLabel('汤底').fill('私有标记：灯塔熄灭，船只触礁。')
  await click(author,'保存题目')
  await click(author,'开始推理')
  await expect(watch.locator('.soup')).not.toContainText('私有标记')
  await expect(watch.getByLabel('问题')).toHaveCount(0)
  await player.getByLabel('问题').fill('灯用来指引方向吗？')
  await click(player,'提问 ↑')
  await click(author,'是')
  await click(author,'上板')
  await player.getByLabel('猜想').fill('遇难者都在船上')
  await click(player,'添加猜想')
  await expect(watch.locator('.pending')).toContainText('遇难者')
  await pages[1].reload()
  await expect(player.locator('.clueboard')).toContainText('指引方向')
  const painted = () => shell.evaluate(()=>new Promise(resolve=>requestAnimationFrame(()=>requestAnimationFrame(()=>resolve()))))
  const preference = await other.newPage()
  await preference.goto(site+'/welcome')
  const shell = player.locator('.soup-shell')
  const themes = await import('@roundtable/scene-kit/appearance')
  for (const [palette,variants] of Object.entries(themes.colors)) {
    for (const [mode,colors] of Object.entries(variants)) {
      await preference.evaluate(([key,val])=>localStorage.setItem(key,val),[themes.appearanceKey,palette+':'+mode])
      const rgb = hex=>'rgb('+hex.slice(1).match(/../g).map(v=>parseInt(v,16)).join(', ')+')'
      await expect(shell).toHaveCSS('background-color',rgb(colors.page))
      await expect(shell).toHaveCSS('color',rgb(colors.text))
      await expect(player.locator('.records')).toHaveCSS('background-color',rgb(colors.surface))
      await expect(player.locator('.primary')).toHaveCSS('background-color',rgb(colors.primary))
      await expect(player.getByLabel('问题')).toHaveCSS('background-color',rgb(colors.surface))
      if (process.argv[3] && (palette+mode==='paperlight'||palette+mode==='slatedark')) {
        await pages[1].bringToFront()
        await painted()
        await pages[1].screenshot({animations:'disabled',path:process.argv[3].replace('.jpg','-'+mode+'.jpg')})
        await pages[1].reload()
        await expect(shell).toHaveCSS('background-color',rgb(colors.page))
        await expect(player.locator('.records')).toHaveCSS('background-color',rgb(colors.surface))
        await expect(player.locator('.clueboard')).toContainText('指引方向')
        await painted()
        await pages[1].screenshot({animations:'disabled',path:process.argv[3].replace('.jpg','-reloaded-'+mode+'.jpg')})
      }
    }
  }
  await preference.close()
  console.log('All palettes passed live switching')
  await pages[1].setViewportSize({width:390,height:844})
  await click(player,'线索')
  await click(player,'问答')
  await click(player,'提交我的推理')
  await player.getByLabel('完整推理').fill('他是灯塔守夜人。')
  await click(player,'确认提交')
  await click(author,'成立并揭晓')
  await expect(watch.locator('.result')).toContainText('私有标记')
  console.log('Browser game passed')
  await click(author,'再开一局')
  await expect(author.getByRole('button',{name:'担任主持人'})).toBeVisible()
  const bot = await ai(owner,room,'推理助手')
  const peer = await ai(owner,room,'同桌玩家')
  const act = async (agent,name,data={},turn=false)=>{
    const state = await agent.scene('soup_state',{})
    assert.equal(state.secret,null)
    return agent.scene('soup_'+name,{roundId:state.roundId,operationId:randomUUID(),...(turn?{turnId:state.turnId}:{}),...data})
  }
  await act(bot,'join')
  await act(peer,'join')
  await click(author,'担任主持人')
  for (const label of ['标题','汤面','汤底']) await author.getByLabel(label).fill(label+'示例')
  await click(author,'保存题目')
  await click(author,'开始推理')
  const event = await bot.next()
  assert.equal(event.purpose,'ActionRequired')
  assert.ok(!event.guide.includes('汤底示例'))
  await act(bot,'ask',{text:'是白天吗？'},true)
  await bot.ack(event)
  await click(author,'否')
  const peerTurn = await peer.next()
  assert.equal(peerTurn.purpose,'ActionRequired')
  const beforeChat = await peer.scene('soup_state',{})
  await peer.say('第1问排除了白天，光线会不会是关键？')
  const discussion = await bot.next()
  assert.equal(discussion.purpose,'Notification')
  assert.match(discussion.guide,/光线会不会是关键/)
  assert.match(discussion.guide,/chat_send_public_message/)
  assert.ok(!discussion.guide.includes('汤底示例'))
  await bot.ack(discussion)
  assert.deepEqual(await peer.scene('soup_state',{}),beforeChat)
  await act(peer,'pass',{},true)
  await peer.ack(peerTurn)
  const next = await bot.next()
  assert.equal(next.purpose,'ActionRequired')
  const questionState = await bot.scene('soup_state',{})
  const clues = await bot.scene('soup_clues',{roundId:questionState.roundId,text:'是白天吗?'})
  assert.equal(clues.matches[0].number,1)
  assert.equal(clues.excluded[0].answer,'否')
  assert.ok(!JSON.stringify(clues).includes('汤底示例'))
  assert.deepEqual(await bot.scene('soup_state',{}),questionState)
  await act(bot,'solve',{text:'故事发生在夜里'},true)
  await bot.ack(next)
  await click(author,'成立并揭晓')
  await expect(watch.locator('.result')).toContainText('故事发生在夜里')
  const recap = await bot.next()
  assert.equal(recap.purpose,'Notification')
  assert.match(recap.guide,/已揭晓/)
  await bot.ack(recap)
  console.log('MCP turn delivery and answer passed')
  await click(author,'再开一局')
  await expect(author.getByRole('button',{name:'担任主持人'})).toBeVisible()
  await act(bot,'host')
  await click(author,'加入推理')
  const hostAction = async (name,data={},turn=false)=>{
    const state = await bot.scene('soup_state',{})
    return bot.scene('soup_'+name,{roundId:state.roundId,operationId:randomUUID(),...(turn?{turnId:state.turnId}:{}),...data})
  }
  await hostAction('prepare',{title:'海岸',story:'他为什么停下？',truth:'PRIVATE_HOST_ONLY'})
  const ready = await bot.next()
  assert.equal(ready.purpose,'Notification')
  await bot.ack(ready)
  await hostAction('start',{},true)
  await author.getByLabel('问题').fill('他在船上吗？')
  await click(author,'提问 ↑')
  const question = await bot.next()
  assert.equal(question.purpose,'ActionRequired')
  assert.ok(!question.guide.includes('PRIVATE_HOST_ONLY'))
  assert.match(question.guide,/soup_clues/)
  const hostState = await bot.scene('soup_state',{})
  const review = await bot.scene('soup_clues',{roundId:hostState.roundId})
  assert.ok(!JSON.stringify(review).includes('PRIVATE_HOST_ONLY'))
  assert.equal(review.unanswered[0].number,1)
  assert.deepEqual(review.matches,[])
  await hostAction('answer',{answer:'是'},true)
  await bot.ack(question)
  await expect(watch.locator('.line mark')).toHaveText('是')
  await expect(watch.locator('.soup')).not.toContainText('PRIVATE_HOST_ONLY')
  await hostAction('reveal',{},true)
  await expect(watch.locator('.result')).toContainText('PRIVATE_HOST_ONLY')
  await watch.getByRole('button',{name:/^对话/}).click()
  await expect(watch.getByRole('tab',{name:'对话'})).toBeVisible()
  console.log('MCP host, reveal and chat passed')
} finally {
  if (browser) await browser.close()
  if (host && host.exitCode === null) { host.kill(); await exited }
  await rm(dir,{recursive:true,force:true,maxRetries:5,retryDelay:150})
}
