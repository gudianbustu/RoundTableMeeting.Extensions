import assert from 'node:assert/strict'
import { bundleClient } from '../build-client.mjs'
const source=await bundleClient()
import { test } from 'node:test'
import { chromium } from '@playwright/test'

async function installSceneClient(page) {
  await page.evaluate(() => {
    window.loadScene = async url => {
      const scene = await import(url)
      return { mount(root, client) {
        const events = new Set()
        window.stateChanged = () => events.forEach(listener => listener({name:'state.changed'}))
        return scene.mount(root, {
          ...client,
          onEvent(listener) { events.add(listener); return () => events.delete(listener) },
          onConnectionStateChanged: () => () => {},
          localStore: { subscribe: () => () => {}, getItem: async () => null, compareExchange: async () => true },
          action: (name, input) => name === 'chat_historyPage' ? Promise.resolve({items:[]}) : client.action(name, input),
        })
      } }
    }
  })
}

test('unmount removes subscriptions and ignores a late read after the new scene mounts',async () => {
  const browser = await chromium.launch()
  try {
    const page = await browser.newPage()
    await installSceneClient(page)
    await page.clock.install()
    await page.setContent('<main id="scene"></main>')
    await page.evaluate(async url => {
      const {mount} = await window.loadScene(url)
      const root = document.getElementById('scene')
      const state = {phase:'setup',players:{black:null,white:null},moves:[],lines:[],revision:0}
      window.probe = {reads:0,closed:0}
      const client = {
        appearance:{mode:'light',colors:{}},
        onAppearanceChanged:()=>()=>{},
        context:{participantId:'me',members:[]},
        room:async()=>({members:[]}),
        onHeaderClick:()=>()=>{},onMembersChanged:()=>()=>{window.probe.closed++},
        action:()=>{
          window.probe.reads++
          return new Promise(done=>{window.lateRead=()=>done({...state,revision:9,players:{...state.players,black:{displayName:'旧局成员'}}})})
        }
      }
      const unmount = mount(root,client)
      unmount()
      window.unmountNew = mount(root,{...client,action:async()=>state})
      window.lateRead()
    },'data:text/javascript;base64,'+source.toString('base64'))
    await page.clock.runFor(6500)
    assert.deepEqual(await page.evaluate(()=>window.probe),{reads:1,closed:1})
    assert.equal(await page.getByText('旧局成员').count(),0)
    assert.equal(await page.getByText('自己入场').count(),2)
    await page.evaluate(()=>window.unmountNew())
    assert.equal(await page.evaluate(()=>window.probe.closed),2)
  } finally { await browser.close() }
})

test('host palette applies on mount and live updates both setup and board',async () => {
  const browser = await chromium.launch()
  try {
    const page = await browser.newPage()
    await installSceneClient(page)
    await page.clock.install()
    await page.evaluate(async url => {
      const {mount} = await window.loadScene(url)
      const state = {phase:'setup',players:{black:null,white:null},moves:[],lines:[],revision:0}
      const dark = {mode:'dark',colors:{page:'#112233',surface:'#223344',subtle:'#334455',text:'#ffffff'}}
      window.unmount = mount(document.body,{
        appearance:dark,onAppearanceChanged:listener=>{window.theme=listener;return ()=>{window.theme=null}},
        room:async()=>({members:[]}),context:{participantId:'me',members:[]},
        onHeaderClick:()=>()=>{},onMembersChanged:()=>()=>{},action:async()=>structuredClone(state)
      })
      window.play = ()=>Object.assign(state,{phase:'playing',turn:'black',players:{black:{participantId:'me'},white:{participantId:'you'}},revision:1})
    },'data:text/javascript;base64,'+source.toString('base64'))
    const color = selector => page.locator(selector).first().evaluate(el=>getComputedStyle(el).backgroundColor)
    assert.equal(await color('.gomoku'),'rgb(17, 34, 51)')
    assert.equal(await color('.seat'),'rgb(34, 51, 68)')
    await page.evaluate(()=>{window.play(); window.stateChanged()})
    await page.clock.runFor(2000)
    assert.equal(await color('.board'),'rgb(237, 207, 151)')
    await page.evaluate(()=>window.theme({mode:'light',colors:{page:'#eeeedd',subtle:'#ddddcc'}}))
    assert.equal(await color('.gomoku'),'rgb(238, 238, 221)')
    assert.equal(await color('.board'),'rgb(237, 207, 151)')
    await page.evaluate(()=>window.unmount())
    assert.equal(await page.evaluate(()=>window.theme),null)
  } finally { await browser.close() }
})

test('local replay stays paused across new moves and live updates preserve existing pieces',async () => {
  const browser = await chromium.launch()
  try {
    const page = await browser.newPage({viewport:{width:390,height:780},reducedMotion:'reduce'})
    await installSceneClient(page)
    await page.clock.install()
    await page.evaluate(async url => {
      const {mount} = await window.loadScene(url)
      const state = {phase:'playing',revision:4,players:{black:{participantId:'me',displayName:'甲'},
        white:{participantId:'you',displayName:'乙'}},moves:[{x:8,y:8,color:'black'}],turn:'white',lines:[]}
      mount(document.body,{appearance:{mode:'dark',colors:{}},onAppearanceChanged:()=>()=>{},
        room:async()=>({members:[]}),context:{participantId:'me',members:[]},
        onHeaderClick:()=>()=>{},onMembersChanged:()=>()=>{},action:async()=>structuredClone(state)})
      window.advance = () => { state.moves.push({x:9,y:8,color:'white'}); state.turn='black'; state.revision++ }
    },'data:text/javascript;base64,'+source.toString('base64'))
    await page.getByRole('button',{name:'暂停'}).click()
    await page.evaluate(()=>{window.advance(); window.stateChanged()})
    await page.clock.runFor(2000)
    assert.equal(await page.locator('.piece').count(),1)
    assert.equal(await page.locator('.point:enabled').count(),0)
    await page.getByRole('button',{name:'回到实时'}).click()
    assert.equal(await page.locator('.piece').count(),2)
    assert.equal(await page.locator('.landing').evaluate(el=>getComputedStyle(el).animationName),'none')
    await page.getByLabel('显示手数').check()
    assert.equal(await page.locator('.last .piece').textContent(),'2')
    await page.evaluate(()=>{window.original=document.querySelector('.piece')})
    await page.clock.runFor(2000)
    assert.ok(await page.evaluate(()=>window.original===document.querySelector('.piece')))
    assert.ok(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth))
    await page.getByRole('button',{name:'上一步'}).click()
    await page.getByLabel('回放速度').selectOption('2')
    await page.getByRole('button',{name:'播放'}).click()
    await page.clock.runFor(510)
    assert.equal(await page.locator('.piece').count(),2)
  } finally { await browser.close() }
})

test('win sequence follows the last move, persists across renders and replays only at the finish',async () => {
  const browser=await chromium.launch()
  try {
    const page=await browser.newPage({reducedMotion:'no-preference'})
    await installSceneClient(page)
    await page.clock.install()
    await page.evaluate(async url=>{
      const {mount}=await window.loadScene(url)
      const moves=[[8,8],[9,8],[9,7],[10,7],[10,6],[11,6],[11,5],[12,5]].map(([x,y],i)=>({x,y,color:i%2?'white':'black'}))
      const state={phase:'playing',players:{black:{participantId:'a',displayName:'甲'},white:{participantId:'b',displayName:'乙'}},turn:'black',moves,lines:[],revision:10}
      mount(document.body,{appearance:{mode:'dark',colors:{}},context:{participantId:'viewer',members:[]},
        onAppearanceChanged:()=>()=>{},onHeaderClick:()=>()=>{},onMembersChanged:()=>()=>{},room:async()=>({members:[]}),action:async()=>structuredClone(state)})
      window.finish=()=>{
        state.moves.push({x:12,y:4,color:'black'})
        Object.assign(state,{phase:'finished',result:'black',turn:null,revision:11,lines:[{start:{x:8,y:8},end:{x:12,y:4}}]})
      }
    },'data:text/javascript;base64,'+source.toString('base64'))
    await page.locator('.board').waitFor()
    await page.evaluate(()=>{window.finish(); window.stateChanged()})
    await page.clock.runFor(2000)
    const line=page.locator('.win-line')
    assert.equal(await page.locator('.celebrate .point.win').count(),5)
    assert.equal(await line.evaluate(el=>getComputedStyle(el,'::before').animationName),'trace-win')
    assert.equal(await page.locator('.winner .portrait').evaluate(el=>getComputedStyle(el,'::before').animationDelay),'1.16s')
    await line.evaluate(el=>{window.originalLine=el})
    await page.getByLabel('显示手数').check()
    assert.ok(await line.evaluate(el=>el===window.originalLine))
    await page.getByRole('button',{name:'上一步'}).click()
    assert.equal(await page.locator('.winner,.win-line,.celebrate').count(),0)
    await page.getByRole('button',{name:'下一步'}).click()
    assert.ok(await line.evaluate(el=>el!==window.originalLine))
    await page.emulateMedia({reducedMotion:'reduce'})
    assert.equal(await line.evaluate(el=>getComputedStyle(el,'::before').animationName),'none')
  } finally { await browser.close() }
})

test('cards open around the board and only the live agent gets animated thinking text',async()=>{
  const browser=await chromium.launch()
  try {
    const page=await browser.newPage({viewport:{width:1280,height:760},reducedMotion:'no-preference'})
    await installSceneClient(page)
    await page.clock.install()
    await page.evaluate(async url=>{
      const {mount}=await window.loadScene(url)
      const members=[{participantId:'a',displayName:'甲',type:'agent'},{participantId:'b',displayName:'乙',type:'human'}]
      const state={phase:'setup',players:{black:members[0],white:members[1]},moves:[],lines:[],revision:0}
      mount(document.body,{appearance:{mode:'dark',colors:{}},context:{participantId:'b',members},
        onAppearanceChanged:()=>()=>{},onHeaderClick:()=>()=>{},onMembersChanged:()=>()=>{},room:async()=>({members}),
        action:async name=>{
          if (name==='gomoku_start') Object.assign(state,{phase:'playing',turn:'black',revision:1})
          return structuredClone(state)
        }})
      window.move=()=>{
        state.moves.push({x:8,y:8,color:'black'})
        Object.assign(state,{turn:'white',revision:2})
      }
    },'data:text/javascript;base64,'+source.toString('base64'))
    const card=page.locator('.player.black')
    const first=await card.evaluate(el=>{window.card=el;return el.getBoundingClientRect().left})
    await page.getByRole('button',{name:'开始对局'}).click()
    await page.locator('.player.black .thinking').waitFor()
    await card.evaluate(el=>{
      el.getBoundingClientRect()
      for (const transition of el.getAnimations()) transition.finish()
    })
    assert.ok(await card.evaluate(el=>el===window.card))
    const [pos,board]=await card.evaluate(el=>[el,document.querySelector('.board')].map(node=>node.getBoundingClientRect().toJSON()))
    assert.ok(pos.x<first)
    assert.equal(pos.y,board.y)
    assert.equal(pos.height,board.height)
    assert.equal(await card.locator('.thinking').textContent(),'轮到落子 · 思考中')
    assert.equal(await card.locator('.thinking').evaluate(el=>getComputedStyle(el,'::after').animationName),'thinking-dots')
    await page.evaluate(()=>{window.move(); window.stateChanged()})
    await page.clock.runFor(2000)
    assert.match(await card.locator('.history').innerText(),/H8/)
    assert.equal(await page.locator('.player.white .badge').textContent(),'轮到落子')
    await page.getByRole('button',{name:'上一步'}).click()
    assert.equal(await page.locator('.thinking').count(),0)
  } finally { await browser.close() }
})
