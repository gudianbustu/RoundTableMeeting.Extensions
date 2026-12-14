import { createElement } from 'react'
import { RoomPublicChat } from '@roundtable/scene-kit/chat'
import { observePublicUnread } from '@roundtable/scene-kit/unread'
import { mountMemberSidebar } from '@roundtable/scene-kit/sidebar'
import { icon, portrait } from './art.js'
import { responses } from './hints.js'
import './table.css'

const ranks = ['3','4','5','6','7','8','9','10','J','Q','K','A','2']
const suits = ['♣','♦','♥','♠']
const phaseText = {setup:'候场', bidding:'叫分', playing:'出牌中', finished:'结算'}
function element(tag, text, cls) {
  const node = document.createElement(tag)
  if (text != null) node.textContent = text
  if (cls) node.className = cls
  return node
}
function button(label, onClick, disabled = false) {
  const b = element('button', label, 'ddz-btn')
  b.type = 'button'
  b.disabled = disabled
  b.onclick = onClick
  return b
}
function card(id, toggle, selected) {
  const joker = id >= 52
  const rank = joker ? (id === 53 ? '大王' : '小王') : ranks[Math.floor(id / 4)]
  const suit = joker ? 'joker' : ['club','diamond','heart','spade'][id % 4]
  const red = joker ? id === 53 : [1,2].includes(id % 4)
  const node = element(toggle ? 'button' : 'span',null,'ddz-card' + (red ? ' red' : '') + (joker ? ' joker' : ''))
  const face = element('span',null,'ddz-face')
  const corner = element('b',rank)
  corner.append(icon(suit))
  face.append(corner,icon(suit))
  node.append(face)
  if (toggle) {
    node.type = 'button'
    node.setAttribute('aria-label',rank + (joker ? '★' : suits[id % 4]))
    node.setAttribute('aria-pressed',String(selected))
    node.onclick = () => toggle(id,node)
  }
  return node
}

function ornament(text, cls) {
  const line = element('div',null,'ddz-ornament ' + cls)
  line.append(icon('star'),element('span',text),icon('star'))
  return line
}

function fan() {
  const art = element('div',null,'ddz-fan')
  art.setAttribute('aria-hidden','true')
  art.append(card(41), card(46), card(51))
  return art
}

function cardBack() {
  const back = element('span',null,'ddz-back')
  back.append(icon('spade'))
  return back
}

// 按下并划过多张牌时，每张只切换一次。单击与键盘激活沿用原生按钮。
function enableSweep(row) {
  let start
  let swept = false
  row.addEventListener('click',e => {
    // 指针抬起产生的点击不能再切换首张，键盘激活不受影响。
    if (swept && e.detail) e.stopPropagation()
  },true)
  row.onpointerdown = e => {
    if (!e.isPrimary || e.button !== 0) return
    const first = e.target.closest('button')
    if (!first) return
    swept = false
    start = { first, down:first.getAttribute('aria-pressed'), seen:new Set() }
    first.setPointerCapture(e.pointerId)
  }
  row.onpointermove = e => {
    if (!start || !e.isPrimary) return
    const current = document.elementFromPoint(e.clientX,e.clientY)?.closest('.hand button')
    if (!current || !row.contains(current) || current === start.first && !start.seen.size) return
    swept = true
    const buttons = [...row.querySelectorAll('button')]
    const left = buttons.indexOf(start.first), right = buttons.indexOf(current)
    for (const b of buttons.slice(Math.min(left,right),Math.max(left,right)+1)) {
      if (!start.seen.has(b) && b.getAttribute('aria-pressed') === start.down) b.click()
      start.seen.add(b)
    }
  }
  row.onpointercancel = row.onpointerup = () => { start = null }
}

// 牌面顺序不变；窄屏下将较长的牌组均分为两行。
function cardRows(container, cards, makeCard) {
  const split = cards.length > 10 ? Math.ceil(cards.length/2) : cards.length
  for (let start = 0; start < cards.length; start += split) {
    const row = element('div',null,'ddz-row')
    row.append(...cards.slice(start,start+split).map(makeCard))
    container.append(row)
  }
}

export function mount(root, client) {
  const shell = element('main',null,'ddz')
  const game = element('section',null,'ddz-game')
  const head = element('header',null,'ddz-head')
  const brand = element('h1','斗地主')
  brand.prepend(icon('spade'))
  const phase = element('span',null,'ddz-phase')
  const identity = element('span',null,'ddz-identity')
  const tools = element('div',null,'ddz-tools')
  const chat = button('对话', () => sidebar.openChat())
  const chatLabel = element('span','对话')
  chat.replaceChildren(icon('chat'),chatLabel)
  const counter = button('记牌器',() => {
    showCount = !showCount
    updateCounter()
  })
  counter.prepend(icon('cards'))
  tools.append(counter,chat)
  head.append(brand,phase,identity,tools)
  const desk = element('div',null,'ddz-desk')
  const error = element('div','','ddz-error')
  error.setAttribute('role','alert')
  game.append(head,desk,error)
  shell.append(game)
  root.replaceChildren(shell)
  let showCount = false
  let state, busy = false, reading = false, active = true, pending
  let members = client.context.members
  let rosterRequest = 0
  const me = client.context.participantId
  const selected = new Set()
  const followStatus = element('span')
  let hintIndex = 0
  function resetHints() {
    hintIndex = 0
    followStatus.textContent = '轮到你跟牌'
  }
  const mySeat = () => state.seats.findIndex(s => s?.id === me)
  function applyAppearance({ mode, colors }) {
    shell.style.colorScheme = mode
    for (const [name,value] of Object.entries(colors)) {
      shell.style.setProperty('--' + name,value)
      document.documentElement.style.setProperty('--rt-' + name,value)
    }
  }
  function showError(message) { if (active) error.textContent = String(message?.message ?? message) }
  async function roster() {
    const request = ++rosterRequest
    try {
      const result = await client.room('members')
      if (active && request === rosterRequest) {
        members = result.members
        if (state) render()
        sidebar.update()
      }
    } catch (e) { showError(e) }
  }
  const sidebar = mountMemberSidebar(shell,client,{
    members: () => members, chat: () => createElement(RoomPublicChat,{client}), refresh: roster,
    badge: member => state?.seats.some(s => s?.id === member.participantId) ? '牌手' : '观众',
    onError: showError,
  })
  applyAppearance(client.appearance)
  const stopStyle = client.onAppearanceChanged(a => { applyAppearance(a); sidebar.update() })
  const stopRoster = client.onMembersChanged(() => { void roster(); void read() })
  const stopUnread = observePublicUnread(client,n => { chatLabel.textContent = n ? '对话 · ' + n : '对话' },showError)

  function accept(next) {
    if (!active || (state && next.revision <= state.revision)) return
    if (next.phase === 'setup') showCount = false
    state = next
    error.textContent = ''
    selected.clear()
    resetHints()
    pending = undefined
    render()
    sidebar.update()
  }
  let pendingRead = false
  async function read() {
    if (!active) return
    if (reading) { pendingRead = true; return }
    reading = true
    try { accept(await client.action('doudizhu_read')) }
    catch (e) { showError(e) }
    finally {
      reading = false
      if (pendingRead) { pendingRead = false; void read() }
    }
  }
  async function write(name, fields = {}) {
    if (busy) return
    const signature = JSON.stringify([state.revision,name,fields])
    if (pending?.signature !== signature) pending = {signature, operationId:crypto.randomUUID()}
    const input = {expectedRevision:state.revision,operationId:pending.operationId,...fields}
    busy = true
    error.textContent = ''
    render()
    try { accept(await client.action('doudizhu_' + name,input)) }
    catch (e) { showError(e); await read() }
    finally { busy = false; if (active) render() }
  }
  function seatTile(i) {
    const seat = state.seats[i]
    const setup = state.phase === 'setup'
    const current = state.turn === i
    const landlord = state.landlord === i
    const player = seat && members.find(m => m.participantId === seat.id)
    const tile = element('div',null,'ddz-seat' + (current ? ' current' : '') + (landlord ? ' lord' : ''))
    const avatar = element('span',null,'ddz-avatar')
    const info = element('div',null,'ddz-info')
    const title = element('div',null,'ddz-name')
    const name = element('strong',seat?.name ?? '空席')
    name.title = name.textContent
    title.append(name)
    if (seat) {
      avatar.append(portrait(landlord,i))
      if (player?.avatarUrl) {
        const img = element('img')
        img.alt = ''
        img.onerror = () => img.remove()
        img.src = player.avatarUrl
        avatar.append(img)
      }
      if (seat.id === me || player?.type === 'agent')
        title.append(element('span',seat.id === me ? '你' : 'AI','ddz-tag'))
    } else avatar.append(icon('chair'))
    info.append(title)
    tile.append(avatar,info)

    if (setup) {
      const human = members.some(m => m.participantId === me && m.type === 'human')
      tile.prepend(element('span','第 ' + (i + 1) + ' 席','ddz-number'))
      const controls = element('div',null,'ddz-controls')
      if (!seat && human) {
        if (mySeat() < 0) controls.append(button('入座',()=>write('seat',{seat:i}),busy))
        const choices = members.filter(m => m.type === 'agent' && m.membershipState === 'joined' &&
          !state.seats.some(p => p?.id === m.participantId))
        const select = element('select',null,'ddz-ai-select')
        select.setAttribute('aria-label','第 ' + (i + 1) + ' 席选择 AI')
        select.add(new Option(choices.length ? '选择 AI' : '暂无 AI',''))
        select.options[0].disabled = true
        for (const member of choices) select.add(new Option(member.displayName,member.participantId))
        select.disabled = busy || !choices.length
        select.onchange = () => write('assign_ai',{seat:i,participantId:select.value})
        const chooser = element('div',null,'ddz-chooser')
        chooser.append(select,icon('down'))
        controls.append(chooser)
      } else if (seat?.id === me) {
        const leave = button('离座',()=>write('unseat'),busy)
        leave.classList.add('secondary')
        controls.append(leave)
      } else if (seat) controls.append(element('span','已入座','ddz-ready'))
      tile.append(controls)
      return tile
    }

    const details = element('div',null,'ddz-details')
    const role = element('span',state.landlord < 0 ? '第 ' + (i + 1) + ' 席' : landlord ? '地主' : '农民','ddz-role')
    if (landlord) role.prepend(icon('joker'))
    details.append(role)
    if (state.phase === 'bidding' && state.bids[i] >= 0)
      details.append(element('span',state.bids[i] ? state.bids[i] + ' 分' : '不叫','ddz-bid'))
    if (state.passes && state.lastActionSeat === i) details.append(element('span','不出','ddz-bid'))
    info.append(details)
    const count = element('span',null,'ddz-count')
    count.setAttribute('aria-label','余 ' + seat.count + ' 张')
    count.append(icon('cards'),element('b',seat.count))
    info.append(count)
    if (current) tile.setAttribute('aria-current','true')
    return tile
  }

  function lobby() {
    const count = state.seats.filter(Boolean).length
    const ready = count === 3
    const center = element('div',null,'ddz-center ddz-lobby')
    const heading = element('h2',ready ? '三席已齐' : '还差 ' + (3-count) + ' 位牌手')
    const seats = element('div',null,'ddz-seats')
    seats.append(...state.seats.map((_,i) => seatTile(i)))
    const subtitle = ready ? '已入座的玩家和观众都可以开局' :
      mySeat() < 0 ? '选择空席加入牌局，或安排房间里的 AI 入座' : '等待其他玩家，也可以为 AI 安排空席'
    const start = button('开局',()=>write('start'),busy || !ready)
    start.append(icon('arrow'))
    center.append(fan(),heading,element('p',subtitle),seats,start)
    return center
  }

  function kitty() {
    const group = element('div',null,'ddz-kitty')
    group.append(element('span','底牌'))
    group.append(...(state.kitty.length ? state.kitty.map(id => card(id)) : [cardBack(),cardBack(),cardBack()]))
    return group
  }

  function updateCounter() {
    const spectator = mySeat() < 0
    const board = desk.querySelector('.ddz-counter')
    if (board) board.hidden = !spectator && !showCount
    counter.hidden = !board || spectator
    counter.setAttribute('aria-expanded',String(showCount))
  }

  function countBoard() {
    const board = element('section',null,'ddz-counter')
    board.setAttribute('aria-label','未出牌，含所有手牌和底牌')
    const heading = element('div',null,'ddz-counter-title')
    heading.append(element('strong','未出牌'),element('small','含所有手牌和底牌'))
    const list = element('dl')
    for (const rank of ['大王','小王',...ranks.slice().reverse()]) {
      const remaining = state.remainingByRank[rank]
      const cell = element('div',null,remaining === 0 ? 'empty' : '')
      cell.append(element('dt',rank),element('dd',remaining))
      list.append(cell)
    }
    board.append(heading,list)
    return board
  }

  function tableCenter(mine) {
    const center = element('div',null,'ddz-center')
    center.setAttribute('aria-live','polite')
    const turn = mine ? '你' : state.seats[state.turn].name
    const bidding = state.phase === 'bidding'
    const heading = element('h2',null,'ddz-turn')
    const activeName = element('span',turn)
    activeName.title = turn
    if (mine && state.last) heading.append(followStatus)
    else heading.append('轮到',activeName,bidding ? '叫分' : state.last ? '跟牌' : '领出')
    if (bidding) {
      const high = Math.max(...state.bids)
      center.append(ornament(high > 0 ? '当前最高 ' + high + ' 分' : high === 0 ? '暂时无人叫分' : '首轮叫分','ddz-note'))
    } else if (state.last) {
      const previous = state.seats[state.last.seat].name
      center.append(ornament(previous + ' · ' + state.last.shape.name,'ddz-note'))
      const played = element('div',null,'ddz-cards ddz-played')
      cardRows(played,state.last.cards,id => card(id))
      center.append(played)
    } else {
      center.append(ornament(state.lastActionSeat < 0 ? '地主首出' : '两家不出，重新领出','ddz-note'))
    }
    center.append(heading)
    return center
  }

  function playerArea(index) {
    const own = element('section',null,'ddz-player')
    const actions = element('div',null,'ddz-actions')
    const hand = element('div',null,'ddz-cards hand')
    hand.setAttribute('aria-label','我的手牌')
    const mine = state.turn === index
    const canPick = !busy && state.phase === 'playing' && mine
    function selectCards(cards) {
      error.textContent = ''
      selected.clear()
      for (const id of cards) selected.add(id)
      hand.querySelectorAll('button').forEach((b,i) => {
        b.setAttribute('aria-pressed',String(selected.has(state.hand[i])))
      })
      updateActions()
    }
    const clear = button('重选',() => {
      resetHints()
      selectCards([])
    }, busy)
    clear.classList.add('quiet')
    const play = button('出牌',()=>write('play_cards',{cards:[...selected].sort((a,b)=>a-b)}))
    const amount = element('span',null,'ddz-amount')
    play.append(amount)
    function updateActions() {
      clear.disabled = play.disabled = busy || !selected.size
      amount.textContent = selected.size ? String(selected.size) : ''
      play.setAttribute('aria-label','出牌')
    }
    function toggle(id,node) {
      resetHints()
      error.textContent = ''
      if (selected.has(id)) selected.delete(id)
      else selected.add(id)
      node.setAttribute('aria-pressed',String(selected.has(id)))
      updateActions()
    }
    if (mine && state.phase === 'bidding') {
      for (const points of [0,1,2,3].filter(n => !n || n > Math.max(...state.bids))) {
        const bid = button(points ? points + ' 分' : '不叫',()=>write('bid',{points}),busy)
        if (!points) bid.classList.add('secondary')
        actions.append(bid)
      }
    } else if (mine) {
      actions.append(clear)
      if (state.last) {
        const pass = button('不出',()=>write('pass'),busy)
        pass.classList.add('secondary')
        const hint = button('提示',() => {
          const options = responses(state.hand,state.last.shape)
          if (!options.length) {
            followStatus.textContent = '没有能压过的牌'
            return
          }
          const option = options[hintIndex]
          selectCards(option.cards)
          const position = options.length > 1 ? ' · ' + (hintIndex + 1) + '/' + options.length : ''
          followStatus.textContent = '可出' + option.name + position
          hintIndex = (hintIndex + 1) % options.length
        },busy)
        hint.title = '从最小能压过的牌开始，再点换一手'
        hint.classList.add('secondary')
        actions.append(pass,hint)
      }
      actions.append(play)
      updateActions()
    }
    const strip = element('div',null,'ddz-strip')
    strip.append(seatTile(index),actions)
    cardRows(hand,state.hand,id => card(id, canPick ? toggle : null, selected.has(id)))
    if (canPick) enableSweep(hand)
    own.append(strip,hand)
    return own
  }

  function render() {
    if (!state) return
    const bottom = mySeat()
    const setup = state.phase === 'setup'
    const observer = bottom < 0
    phase.textContent = phaseText[state.phase]
    identity.replaceChildren()
    if (observer && !setup) identity.append(icon('eye'),state.phase === 'finished' ? '观众' : '观战中')
    desk.dataset.phase = state.phase
    desk.classList.toggle('observer',observer)
    if (setup) desk.replaceChildren(lobby())
    else if (state.phase === 'finished') {
      const center = element('div',null,'ddz-center ddz-result')
      const win = state.winners.includes(state.landlord) ? '地主胜' : '农民胜'
      center.append(fan(),element('h2',win),ornament(state.winners.map(i => state.seats[i].name).join('、'),'ddz-note'),
        button('返回候场',()=>write('reset'),busy))
      desk.replaceChildren(center)
    } else {
      const top = element('div',null,'ddz-top')
      top.append(seatTile(observer ? 0 : (bottom+2)%3),kitty(),seatTile(observer ? 1 : (bottom+1)%3))
      const lower = observer ? seatTile(2) : playerArea(bottom)
      desk.replaceChildren(top,tableCenter(state.turn === bottom),lower,countBoard())
    }
    updateCounter()
  }
  void roster()
  const stopEvents = client.onEvent(event => { if (event.name === 'state.changed') void read() })
  void read()
  return () => {
    active = false
    stopEvents()
    stopStyle(); stopUnread(); stopRoster(); sidebar.dispose()
  }
}
