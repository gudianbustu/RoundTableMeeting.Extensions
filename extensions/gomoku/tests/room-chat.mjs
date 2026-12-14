import { fileURLToPath } from 'node:url'
// Run from the repository root with a built host containing both installed scenes.
import assert from 'node:assert/strict'
import { createInterface } from 'node:readline'
import { spawn } from 'node:child_process'
import { randomUUID } from 'node:crypto'
import { once } from 'node:events'
import { cp, mkdtemp, rm } from 'node:fs/promises'
import { createServer } from 'node:net'
import { tmpdir } from 'node:os'
import { join, resolve } from 'node:path'
import { chromium, expect } from '@playwright/test'

const output = await mkdtemp(join(tmpdir(), 'room-chat-test-'))
const reserve = createServer().listen(0, '127.0.0.1')
await once(reserve, 'listening')
const site = 'http://127.0.0.1:' + reserve.address().port
await new Promise(done => reserve.close(done))
let host, browser
const contexts = []
async function api(ctx, path, data, method = data ? 'POST' : 'GET') {
  const res = await ctx.request.fetch(site + path, {method, data, headers:{Origin:site}})
  assert.ok(res.ok(), path + ' ' + res.status() + ' ' + (res.ok() ? '' : await res.text()))
  const raw = await res.text()
  return raw ? JSON.parse(raw) : null
}
async function joinAgent(owner,roomId,name) {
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
  const listed = await rpc('tools/list',{})
  for (const name of ['chat_history','chat_send_public_message','chat_send_private_message']) {
    const tool = listed.tools.find(tool => tool.name === name)
    assert.ok(tool?.inputSchema.properties.room)
    assert.ok(!tool.inputSchema.properties.sceneGeneration)
  }
  const invite = await api(owner,'/api/meetings/'+roomId+'/agent-invitations',{displayName:name,avatarId:'/Avatars/%E6%A8%A1%E5%9E%8B/Claude.png'})
  const {room,participantId} = await call('attend',{link:site+'/agent/invite?t='+invite.signedTicket})
  return {call, room, participantId}
}
async function verifyPanelChat(owner,id,agent,privateId) {
  const thread = randomUUID()
  const plugin = spawn(process.execPath,[fileURLToPath(import.meta.resolve('@roundtable/scene-kit/codex/server.mjs'))],{
    windowsHide:true, stdio:['pipe','pipe','inherit'],
    env:{...process.env, PLUGIN_DATA:join(output,'test-panel'), CODEX_SQLITE_HOME:output, PATH:''}
  })
  const lines = createInterface({input:plugin.stdout})[Symbol.asyncIterator]()
  let sequence = 0
  async function rpc(method,params) {
    const id = ++sequence
    plugin.stdin.write(JSON.stringify({jsonrpc:'2.0',id,method,params})+'\n')
    const line = await lines.next()
    assert.ok(!line.done)
    const response = JSON.parse(line.value)
    assert.equal(response.id,id)
    assert.ok(!response.error,JSON.stringify(response.error))
    return response.result
  }
  async function call(name,args,threadId=thread) {
    const result = await rpc('tools/call',{name,arguments:args,_meta:{threadId}})
    assert.ok(!result.isError,result.content[0].text)
    return JSON.parse(result.content[0].text)
  }
  try {
    const listing = await rpc('tools/list',{})
    for (const name of ['chat_send_public_message','chat_send_private_message','chat_history'])
      assert.ok(listing.tools.some(tool=>tool.name===name))
    const invite = await api(owner,'/api/meetings/'+id+'/agent-invitations',{
      displayName:'面板棋手',avatarId:'/Avatars/%E6%A8%A1%E5%9E%8B/Claude.png'})
    const {room} = await call('meeting_attend',{link:site+'/agent/invite?t='+invite.signedTicket})
    await assert.rejects(call('chat_history',{room},randomUUID()),/当前聊天没有此会议绑定/)
    const pub = {room,clientSubmissionId:randomUUID(),content:'面板公屏'}
    const sent = await call('chat_send_public_message',pub)
    assert.equal((await call('chat_send_public_message',pub)).id,sent.id)
    const dm = await call('chat_send_private_message',{room,clientSubmissionId:randomUUID(),content:'面板私聊',
      recipientParticipantId:agent.participantId})
    const history = await call('chat_history',{room,limit:10})
    assert.ok(history.items.some(row=>row.id===sent.id))
    assert.ok(history.items.some(row=>row.id===dm.id))
    assert.ok(history.items.every(row=>row.id!==privateId))
    assert.ok((await agent.call('chat_history',{room:agent.room})).items.some(row=>row.id===dm.id))
    const schema = listing.tools.find(t=>t.name==='chat_history').inputSchema.properties
    for (const field of ['messageId','sequence','fromSequence','toSequence']) assert.ok(schema[field])
    const position = history.items.find(row=>row.id===sent.id).sequence
    for (const selector of [{messageId:sent.id},{sequence:position},{fromSequence:position,toSequence:position}]) {
      const result = await call('chat_history',{room,...selector})
      assert.deepEqual(result.items.map(m=>m.id),[sent.id])
    }
    assert.deepEqual((await call('chat_history',{room,messageId:privateId})).items,[])
    await call('meeting_leave',{bindingId:room})
  } finally {
    const exited = once(plugin,'exit')
    plugin.stdin.end()
    await exited
  }
}

try {
  await cp(resolve(process.argv[2]), output, {recursive:true,
    filter:path => !/(?:^|[\\/])(?:data|logs|App_Data|[^\\/]*\.db(?:-.*)?|[^\\/]+\.db\.chat)$/.test(path)})
  host = spawn('dotnet', ['RoundTableMeeting.dll','--urls',site], {cwd:output, windowsHide:true,
    stdio:['ignore','pipe','pipe'], env:{...process.env, ASPNETCORE_ENVIRONMENT:'Development',
      Database__ConnectionString:'Data Source=' + join(output,'test.db'), Federation__PublicSiteUrl:site, Authentication__AllowedOrigins__1:site,
      Authentication__SeedAccounts__2__Username:'viewer', Authentication__SeedAccounts__2__Password:'123456',
      Authentication__SeedAccounts__2__Nickname:'Viewer'}})
  let log = ''
  host.stdout.on('data', data => {log = (log + data).slice(-12000)})
  host.stderr.on('data', data => {log = (log + data).slice(-12000)})
  await expect.poll(async () => {
    if (host.exitCode !== null) throw Error(log)
    return fetch(site+'/api/system/status').then(r => r.ok).catch(() => false)
  }, {timeout:30000}).toBe(true)
  browser = process.argv[3] ? await chromium.connectOverCDP(process.argv[3]) : await chromium.launch()
  for (const name of ['alice','bob','viewer']) {
    const ctx = await browser.newContext({viewport:{width:1440,height:900}})
    contexts.push(ctx)
    await api(ctx,'/api/auth/login',{username:name,password:'123456'})
  }
  const [alice,bob,viewer] = contexts
  const room = await api(alice,'/api/meetings',{name:'聊天联验',sceneId:'meeting',creationRequestId:randomUUID()})
  const id = room.meeting.meetingId
  for (const [ctx,displayName] of [[bob,'Bob'],[viewer,'观战者']])
    await api(ctx,'/api/meetings/join',{meetingCode:room.invitation.meetingCode,displayName})
  const pages = await Promise.all(contexts.map(ctx => ctx.newPage()))
  for (const page of pages) page.on('pageerror', error => console.error('page:',error.message))
  await Promise.all(pages.map(page => page.goto(site+'/meetings/'+id)))
  const [a,b,v] = pages.map(page => page.frameLocator('iframe').last())
  const base = '/api/rooms/'+id+'/scene'
  const status = await api(alice,base)
  const old = base+'/meeting/'+status.generation+'/'
  const text = '棋谱 '+randomUUID()
  const png = Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jwTYAAAAASUVORK5CYII=','base64')
  await expect(a.getByRole('button',{name:'添加附件'})).toBeEnabled({timeout:20000})
  await a.getByLabel('选择附件').setInputFiles({name:'棋谱.png',mimeType:'image/png',buffer:png})
  await a.getByPlaceholder('发到公开讨论…').fill(text)
  await a.getByRole('button',{name:'发送',exact:true}).click()
  await expect(b.locator('.message-timeline')).toContainText(text,{timeout:15000})
  const pub = (await api(alice,old+'chat_historyPage',{})).items.find(m=>m.content===text)
  assert.ok(pub.attachments[0].attachmentId)
  const secret = '仅双方 '+randomUUID()
  await pages[0].locator('.workspace-members-toggle').click()
  await a.getByRole('button',{name:'私聊 Bob',exact:true}).click()
  await pages[0].locator('.workspace-members-toggle').click()
  await a.getByPlaceholder('发给Bob…').fill(secret)
  await a.getByLabel('选择附件').setInputFiles({name:'私聊棋谱.txt',mimeType:'text/plain',buffer:Buffer.from(secret)})
  await a.getByRole('button',{name:'发送',exact:true}).click()
  await expect(a.locator('.message-timeline')).toContainText(secret)
  let privateMessage
  await expect.poll(async () => {
    privateMessage = (await api(alice,old+'chat_history',{})).items.find(m=>m.content===secret)
    return Boolean(privateMessage)
  }).toBe(true)
  await assert.rejects(api(viewer,old+'chat_historyMessage',{id:privateMessage.id}))
  const attachment = privateMessage.attachments[0].attachmentId
  assert.equal((await viewer.request.get(site+old+'binary/chat_download?attachmentId='+attachment)).status(),404)
  await api(alice,base,{id:'gomoku'},'PUT')
  await Promise.all(pages.map(page=>page.reload()))
  for (const frame of [a,b,v]) await frame.getByRole('button',{name:'对话',exact:true}).click()
  await expect(v.locator('.message-timeline')).toContainText(text,{timeout:15000})
  await expect(v.locator('.message-timeline')).not.toContainText(secret)
  const thumbnail = v.locator('.message-timeline img[alt="棋谱.png"]')
  await expect(thumbnail).toBeVisible()
  await expect.poll(() => thumbnail.evaluate(img=>img.naturalWidth)).toBe(1)
  const current = await api(alice,base)
  const game = base+'/gomoku/'+current.generation+'/'
  const agent = await joinAgent(alice,id,'棋评员')
  const agentCall = (name,input) => agent.call('room_chat_call',{room:agent.room,name,input})
  const directory = await agent.call('room_chat_tools',{room:agent.room})
  assert.ok(directory.tools.some(t=>t.name==='chat_send_public_message'))
  const history = (await agentCall('chat_history',{})).items
  assert.ok(history.some(m=>m.id===pub.id))
  assert.ok(history.every(m=>m.id!==privateMessage.id))
  const lookup = args=>agent.call('chat_history',{room:agent.room,...args})
  assert.deepEqual((await lookup({messageId:privateMessage.id})).items,[])
  assert.deepEqual((await lookup({messageId:randomUUID()})).items,[])
  const otherRoom = await api(alice,'/api/meetings',{name:'隔离房间',sceneId:'meeting',creationRequestId:randomUUID()})
  const outsider = await joinAgent(alice,otherRoom.meeting.meetingId,'旁听员')
  assert.deepEqual((await outsider.call('chat_history',{room:outsider.room,messageId:pub.id})).items,[])
  const outside = await outsider.call('scene_tools',{room:outsider.room})
  assert.ok(outside.tools.some(t=>t.name==='board_update'))
  await assert.rejects(outsider.call('scene_call',{room:outsider.room,sceneGeneration:outside.sceneGeneration,
    name:'board_update',input:{kind:'excerpt',messageId:pub.id,text:'其他房间消息',expectedRevision:0,operationId:randomUUID()}}))
  for (const args of [{sequence:0},{fromSequence:1},{toSequence:2},{fromSequence:2,toSequence:1},
      {messageId:pub.id,sequence:1},{sequence:1,beforeSequence:3}])
    await assert.rejects(lookup(args))
  const download = await agentCall('chat_download_attachment',{attachmentId:pub.attachments[0].attachmentId})
  const file = await fetch(download.url,{headers:{Authorization:'Bearer '+download.bearerToken}})
  assert.equal(file.status,200)
  assert.deepEqual(Buffer.from(await file.arrayBuffer()),png)
  const submission = {clientSubmissionId:randomUUID(),content:'Agent 实时棋评'}
  const direct = (name,input) => agent.call(name,{room:agent.room,...input})
  const privateInput = {clientSubmissionId:randomUUID(),content:'私聊棋评',recipientDisplayName:'Bob'}
  await assert.rejects(direct('chat_send_private_message',privateInput))
  await assert.rejects(agentCall('chat_send_private_message',privateInput))
  const first = await direct('chat_send_public_message',submission)
  assert.equal((await agentCall('chat_send_public_message',submission)).id,first.id)
  await expect(v.locator('.message-timeline')).toContainText(submission.content)
  const welcome = await agent.call('next',{room:agent.room,waitAttempt:0})
  await agent.call('acknowledge_event',{room:agent.room,eventId:welcome.eventId})
  await pages[1].reload()
  await b.getByRole('button',{name:'对话',exact:true}).click()
  const composer = b.getByPlaceholder('发到公开讨论…')
  await composer.pressSequentially('@')
  await b.locator('.mention-option').filter({hasText:'棋评员'}).click()
  await composer.press('End')
  await composer.pressSequentially(' hello')
  await b.getByRole('button',{name:'发送',exact:true}).click()
  await expect.poll(async () => {
    const items = (await agentCall('chat_history',{})).items
    return items.find(m=>m.content.includes('hello'))?.mentions?.map(m=>m.participantId)
  }).toContain(agent.participantId)
  const notice = await agent.call('next',{room:agent.room,waitAttempt:welcome.nextWaitAttempt})
  assert.equal(notice.purpose,'Notification')
  assert.match(notice.guide, /hello/)
  await agent.call('acknowledge_event',{room:agent.room,eventId:notice.eventId})
  const before = await api(bob,game+'gomoku_read',{})
  await pages[0].bringToFront()
  await a.getByPlaceholder('发到公开讨论…').click()
  const unreadBadge = a.locator('.chat-unread')
  await expect(unreadBadge).toBeHidden()
  await a.getByRole('button',{name:'关闭右侧面板'}).click()
  await expect(a.getByPlaceholder('发到公开讨论…')).toHaveCount(0)
  await b.getByPlaceholder('发到公开讨论…').fill('棋盘旁的公屏')
  await b.getByRole('button',{name:'发送',exact:true}).click()
  await expect(unreadBadge).toHaveText('1')
  await expect(unreadBadge).toBeVisible()
  await pages[0].reload()
  await expect(unreadBadge).toHaveText('1')
  await pages[0].bringToFront()
  await a.getByRole('button',{name:'对话',exact:true}).click()
  await expect(a.locator('.message-timeline')).toContainText('棋盘旁的公屏')
  await expect(unreadBadge).toBeHidden()
  const after = await api(bob,game+'gomoku_read',{})
  assert.equal(after.revision,before.revision)
  for (const width of [768,390]) {
    await pages[1].setViewportSize({width,height:850})
    await expect(b.locator('.ant-drawer-bottom')).toBeVisible()
    await expect(b.getByPlaceholder('发到公开讨论…')).toBeVisible()
  }
  await api(alice,base,{id:'meeting'},'PUT')
  await pages[0].reload()
  await expect(a.locator('.message-timeline')).toContainText('棋盘旁的公屏',{timeout:15000})
  assert.ok((await direct('chat_history',{limit:10})).items.some(m=>m.id===first.id))
  const dm = await direct('chat_send_private_message',privateInput)
  assert.equal((await direct('chat_send_private_message',privateInput)).id,dm.id)
  await assert.rejects(direct('chat_send_private_message',{...privateInput,content:'不同内容'}))
  await verifyPanelChat(alice,id,agent,dm.id)
  const content = ['**方案对比**','~~~a2ui',JSON.stringify([{version:'1.0',createSurface:{
    surfaceId:'proposal',catalogId:'https://a2ui.org/specification/v1_0/catalogs/basic/catalog.json',
    components:[{id:'root',component:'Card',child:'details'},
      {id:'details',component:'Column',children:['title','divider','result']},
      {id:'title',component:'Text',variant:'h2',text:'议题收敛'},
      {id:'divider',component:'Divider'},
      {id:'result',component:'Text',text:{'@path':'/decision'}}],
    dataModel:{decision:'保留观点出处，确认后再分派任务。'}
  }}]),'~~~'].join('\n')
  const sent = await direct('chat_send_public_message',{clientSubmissionId:randomUUID(),content})
  const card = a.locator('.message-a2ui .a2ui-card')
  await expect(card).toContainText('保留观点出处')
  await pages[0].reload()
  await expect(card).toContainText('议题收敛',{timeout:15000})
  const exact = await lookup({messageId:sent.id})
  assert.equal(exact.items[0].content,content)
  const last = exact.items[0].sequence
  assert.equal((await lookup({sequence:last})).items[0].id,sent.id)
  const range = {fromSequence:last-2,toSequence:last,limit:2}
  const latest = await lookup(range)
  assert.deepEqual(latest.items.map(m=>m.sequence),[last-1,last])
  const older = await agentCall('chat_history',{...range,beforeSequence:latest.nextBeforeSequence})
  assert.deepEqual(older.items.map(m=>m.sequence),[last-2])
  assert.equal(older.hasMoreBefore,false)
  const all = (await lookup({fromSequence:1,toSequence:last,limit:10})).items
  assert.deepEqual(all.map(m=>m.sequence),Array.from({length:last},(_,i)=>i+1))
  assert.ok(!all.some(m=>m.id===privateMessage.id))
  const option = (id,text)=>[
    {id,component:'Button',child:id+'Label',action:{event:{name:'respond',context:{blockId:'plan',value:id}}}},
    {id:id+'Label',component:'Text',text}
  ]
  const ballot = ['~~~a2ui',JSON.stringify({version:'1.0',createSurface:{
    surfaceId:'plan',catalogId:'https://a2ui.org/specification/v1_0/catalogs/basic/catalog.json',
    components:[{id:'root',component:'Card',child:'body'},
      {id:'body',component:'Column',children:['question','options']},
      {id:'question',component:'Text',variant:'h2',text:'先做哪一项？'},
      {id:'options',component:'Row',children:['board','tasks']},
      ...option('board','讨论白板'),...option('tasks','任务看板')]
  }}),'~~~'].join('\n')
  const poll = await direct('chat_send_public_message',{clientSubmissionId:randomUUID(),content:ballot})
  const board = a.getByRole('button',{name:/讨论白板/})
  const tasks = v.getByRole('button',{name:/任务看板/})
  await Promise.all([board.click({timeout:12000}),tasks.click({timeout:12000})])
  await expect(board).toHaveAttribute('aria-pressed','true')
  await expect(tasks).toHaveAttribute('aria-pressed','true')
  await expect(a.locator('.message-choice').last()).toContainText('1')
  const snapshot = async()=> (await lookup({messageId:poll.id})).items[0]
  assert.equal((await snapshot()).responses.length,2)
  const beforeChanges = await agentCall('chat_response_changes',{})
  assert.equal(beforeChanges.items.length,2)
  const input = {messageId:poll.id,operationId:randomUUID(),blockId:'plan',value:'board',expectedRevision:0}
  const respond = args=>agentCall('chat_respond',args)
  const receipt = await respond(input)
  assert.equal(receipt.accepted,true)
  assert.deepEqual(await respond(input),receipt)
  assert.equal((await respond({...input,operationId:randomUUID(),value:'tasks'})).accepted,false)
  await assert.rejects(respond({...input,operationId:randomUUID(),value:'fake'}))
  await assert.rejects(respond({...input,operationId:randomUUID(),participantId:agent.participantId}))
  await assert.rejects(respond({...input,operationId:randomUUID(),messageId:privateMessage.id}))
  await expect(board).toContainText('已选 · 2')
  await pages[0].reload()
  await expect(board).toContainText('已选 · 2',{timeout:15000})
  const changes = await agentCall('chat_response_changes',{after:beforeChanges.nextCursor})
  assert.deepEqual(changes.items.map(x=>x.messageId),[poll.id])
  assert.equal((await snapshot()).content,ballot)
  const directPoll = await direct('chat_send_private_message',{...privateInput,clientSubmissionId:randomUUID(),content:ballot})
  await respond({...input,operationId:randomUUID(),messageId:directPoll.id})
  const updated = await api(alice,base)
  const prefix = base+'/meeting/'+updated.generation+'/'
  assert.equal((await api(viewer,prefix+'chat_response_changes',{after:changes.nextCursor})).items.length,0)
  await assert.rejects(api(viewer,prefix+'chat_respond',{...input,messageId:directPoll.id,operationId:randomUUID()}))
  assert.equal((await api(bob,prefix+'chat_response_changes',{after:changes.nextCursor})).items.length,1)
  await a.getByRole('button',{name:/任务看板/}).click()
  await expect(board).toHaveAttribute('aria-pressed','false')
  await expect(tasks).toContainText('已选 · 2')
  const revised = (await snapshot()).responses
  assert.equal(revised.length,3)
  assert.equal(revised.filter(r=>r.revision===2 && r.value==='tasks').length,1)
  {
    const info = await agent.call('scene_tools',{room:agent.room})
    assert.ok(info.tools.some(t=>t.name==='board_update'))
    const action = (name,input={})=>agent.call('scene_call',{room:agent.room,sceneGeneration:info.sceneGeneration,name,input})
    const state = ()=>action('board_read')
    await assert.rejects(action('board_update',{kind:'excerpt',messageId:directPoll.id,text:'私聊不得摘录',
      operationId:randomUUID(),expectedRevision:0}))
    const quote = '发布前先复核会议资料，明确验收负责人。'
    const source = await direct('chat_send_public_message',{content:quote,clientSubmissionId:randomUUID()})
    const row = a.locator('.message-item').filter({hasText:quote}).last()
    await row.hover({timeout:15000})
    await row.getByText('摘到白板',{exact:true}).click({timeout:5000})
    const wb = a.locator('.wb')
    await expect(a.getByRole('tab',{name:'白板',exact:true})).toHaveAttribute('aria-selected','true')
    await wb.getByPlaceholder('议题标题').fill('会议资料复核')
    await wb.getByText('创建议题',{exact:true}).click()
    await wb.getByText(/回看原话/).click()
    await expect(wb.locator('blockquote')).toHaveText(quote)
    const topic = (await state()).topics[0]
    assert.equal(topic.messageId,source.id)
    const draft = await action('board_update',{id:topic.id,kind:'draft',text:'先核对材料，再提交验收。',expectedRevision:1,operationId:randomUUID()})
    await assert.rejects(action('board_update',{id:topic.id,kind:'confirm',expectedRevision:draft.item.revision,operationId:randomUUID()}))
    await wb.getByRole('button',{name:'确认决议',exact:true}).click({timeout:8000})
    await wb.getByPlaceholder('任务标题').fill('复核附件清单')
    await wb.getByPlaceholder('验收条件').fill('全部附件可打开，名称与清单一致。')
    await wb.getByText('创建任务',{exact:true}).click()
    await wb.getByText('发送任务卡到公屏',{exact:true}).click({timeout:7000})
    const cardClaim = v.getByRole('button',{name:'认领此任务'})
    await expect(cardClaim).toBeVisible()
    const item = (await state()).tasks[0]
    const claim = {id:item.id,kind:'claim',expectedRevision:1,operationId:randomUUID()}
    // Hold both browser requests until all three clients have prepared the same revision.
    const requests = []
    for (const page of [pages[0],pages[2]])
      await page.route('**/board_update', route=>{ requests.push(route) },{times:1})
    await Promise.all([
      wb.getByRole('button',{name:'认领',exact:true}).click({timeout:5000}),
      cardClaim.click({timeout:5000})])
    await expect.poll(()=>requests.length).toBe(2)
    assert.ok(requests.every(route=>route.request().postDataJSON().expectedRevision===1))
    const [receipt] = await Promise.all([action('board_update',claim),...requests.map(route=>route.continue())])
    await expect.poll(async ()=>(await state()).tasks[0].revision).toBe(2)
    const claimed = (await state()).tasks[0]
    assert.equal(claimed.revision,2)
    assert.equal(claimed.state,'active')
    assert.equal(claimed.notes.filter(n=>n.kind==='claim').length,1)
    assert.equal(claimed.owner,receipt.item.owner)
    await pages[0].reload()
    await expect(a.getByPlaceholder('发到公开讨论…')).toBeEnabled({timeout:15000})
    await pages[0].locator('.workspace-members-toggle').click({timeout:15000})
    const boardTab = a.getByRole('tab',{name:'白板',exact:true})
    await boardTab.click({timeout:15000})
    await expect(boardTab).toHaveAttribute('aria-selected','true')
    await a.getByRole('tab',{name:/文件/}).click()
    await expect(wb).toHaveCount(0)
    await a.getByRole('button',{name:'关闭右侧面板'}).click()
    await a.getByRole('button',{name:'查看任务',exact:true}).click()
    await expect(boardTab).toHaveAttribute('aria-selected','true')
    await wb.getByText('返回任务列表',{exact:true}).click()
    await wb.getByRole('button',{name:'任务 1',exact:true}).click()
    await wb.locator('.wb-tile').click()
    await expect(wb).toContainText('复核附件清单')
    await expect(wb).toContainText('进行中')
    await pages[0].setViewportSize({width:390,height:844})
    await expect(a.locator('.workspace-right-drawer .wb')).toBeInViewport()
    await expect(boardTab).toHaveAttribute('aria-selected','true')
    await expect.poll(()=>wb.evaluate(el=>el.getBoundingClientRect().top)).toBeLessThan(400)
    assert.ok(await wb.evaluate(el=>el.scrollWidth <= el.clientWidth))
    console.log('PASS: board source authorization, decision, browser/card/MCP claims, reload and mobile view')
  }
  console.log('PASS: response isolation, concurrent votes, retry, stale revision, live counts and cursor')
  console.log('PASS: A2UI card reload, MCP history selectors, privacy, panel and interval pagination')
  console.log('PASS: real browser public chat, private access, cross-scene attachment, responsive drawer and unchanged game revision')
} finally {
  for (const ctx of contexts) await ctx.close()
  if (browser) await browser.close()
  if (host && host.exitCode===null) { const closed=once(host,'exit'); host.kill(); await closed }
  await rm(output,{recursive:true,force:true,maxRetries:5,retryDelay:250})
}
