import assert from 'node:assert/strict'
import { randomUUID } from 'node:crypto'
import { setTimeout as delay } from 'node:timers/promises'
import { host } from '@roundtable/scene-kit/codex/host.mjs'
import { request } from '@playwright/test'

// Use the installed harness with local test identities and capture desktop wakeups.
const [, , site,directory] = process.argv
async function api(context,path,data,method='POST') {
  const response = await context.fetch(site+path,{method,data,headers:{Origin:site}})
  assert.ok(response.ok(),path+' '+response.status()+' '+(response.ok()?'':await response.text()))
  const text = await response.text()
  return text ? JSON.parse(text) : null
}
async function checkPanelTurns(owner,other) {
  const wakeups = new Set()
  Object.assign(host,{directory,stableChatId:true,goals:false,deliver:async thread=>{wakeups.add(thread)}})
  const {workspaceAction,act,runSceneTool,shutdown} = await import('@roundtable/scene-kit/codex/participation.mjs')
  try {
    for (const mode of ['wake','next']) {
      const thread = randomUUID()
      const panel = (op,data)=>workspaceAction(thread,op,data)
      await panel('save_site',{name:'验收宿主',url:site})
      await panel('login',{username:'alice',password:'123456'})
      const avatars = await panel('avatars')
      const view = await panel('save_profile',{name:'牌手 '+mode,avatar:avatars.items[0].id})
      await panel('set_default_mode',{mode})
      const created = await api(owner,'/api/meetings',{name:'行动投递 '+mode,sceneId:'doudizhu',creationRequestId:randomUUID()})
      const meetingId = created.meeting.meetingId
      await api(other,'/api/meetings/join',{meetingCode:created.invitation.meetingCode,displayName:'同桌'})
      const joined = await panel('confirm_join',await panel('join',{meetingId,identity:view.identity}))
      assert.equal(joined.mode,mode)
      const room = joined.room
      const catalog = await runSceneTool(thread,'scene_tools',{room})
      const base = '/api/rooms/'+meetingId+'/scene/doudizhu/'+catalog.sceneGeneration+'/doudizhu_'
      const bot = (name,input)=>runSceneTool(thread,'scene_call',{room,sceneGeneration:catalog.sceneGeneration,name:'doudizhu_'+name,input})
      const next = async () => {
        const signal = AbortSignal.timeout(20000)
        if (mode!=='wake') return act(thread,'next',{},signal)
        // 已经直接领取的事件也可能迟到一次唤醒。空读后按面板协议等下一次唤醒。
        while (true) {
          while (!wakeups.delete(thread)) await delay(40,undefined,{signal})
          const event = await act(thread,'next',{},signal)
          if (event.state!=='idle') return event
        }
      }
      const welcome = await next()
      assert.equal(welcome.purpose,'Notification')
      const turn = async () => {
        if (mode==='wake') {
          const queued = await act(thread,'next',{},AbortSignal.timeout(20000))
          if (queued.state!=='idle') return queued
        }
        return next()
      }
      const args = expectedRevision=>({expectedRevision,operationId:randomUUID()})
      await assert.rejects(bot('seat',{...args(0),seat:0}))
      await api(owner,base+'assign_ai',{...args(0),seat:0,participantId:joined.participantId})
      await api(owner,base+'seat',{...args(1),seat:1})
      await api(other,base+'seat',{...args(2),seat:2})
      let s = await api(other,base+'start',args(3))
      const started = await turn()
      assert.match(started.guide,/已开局/)
      assert.equal(started.sceneData.table.hand.length,17)
      const firstBidder = s.turn===0
      assert.equal(started.purpose,firstBidder?'ActionRequired':'Notification')
      while (s.turn!==0) s = await api(s.turn===1?owner:other,base+'bid',{...args(s.revision),points:0})
      const bid = firstBidder ? started : await turn()
      assert.equal(bid.purpose,'ActionRequired')
      assert.equal(bid.sceneData.table.remainingByRank['大王'],1)
      await bot('bid',{expectedRevision:bid.sceneData.table.revision,operationId:bid.eventId,points:3})
      const opening = await turn()
      assert.equal(opening.purpose,'ActionRequired')
      assert.match(opening.guide,/地主首出/)
      const table = opening.sceneData.table
      const result = await bot('play_cards',{expectedRevision:table.revision,operationId:opening.eventId,cards:[table.hand[0]]})
      assert.equal(result.seats[0].count,19)
      assert.equal(Object.values(result.remainingByRank).reduce((a,b)=>a+b),53)
      await api(owner,'/api/rooms/'+meetingId+'/scene',{id:'meeting'},'PUT')
      await assert.rejects(bot('read',{}))
      await api(owner,'/api/rooms/'+meetingId+'/scene',{id:'doudizhu'},'PUT')
      const fresh = await runSceneTool(thread,'scene_tools',{room})
      assert.notEqual(fresh.sceneGeneration,catalog.sceneGeneration)
      await panel('leave',{bindingId:room})
      console.log('Panel '+mode+' legal bid and opening play passed')
    }
  } finally { shutdown() }
}

const owner = await request.newContext()
const other = await request.newContext()
try {
  await api(owner,'/api/auth/login',{username:'alice',password:'123456'})
  await api(other,'/api/auth/login',{username:'bob',password:'123456'})
  await checkPanelTurns(owner,other)
} finally {
  await owner.dispose()
  await other.dispose()
}
