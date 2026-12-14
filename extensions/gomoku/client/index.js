import { createElement } from 'react'
import { RoomPublicChat } from '@roundtable/scene-kit/chat'
import { observePublicUnread } from '@roundtable/scene-kit/unread'
import { mountMemberSidebar } from '@roundtable/scene-kit/sidebar'

const style = `
  * { box-sizing:border-box }
  .gomoku { font:16px/1.5 system-ui,sans-serif; color:var(--text); background:var(--page); min-height:100vh; padding:clamp(14px,3vw,36px); }
  .game { max-width:720px; margin:auto }
  h1 { margin:0; font:600 clamp(26px,4vw,36px)/1.3 serif; letter-spacing:.08em }
  .heading,.status,.seats { display:flex; align-items:center; justify-content:space-between; gap:12px }
  .heading { border-bottom:1px solid var(--border); padding-bottom:14px; margin-bottom:20px }
  .status { flex-wrap:wrap; margin:16px 0 }
  .seats { align-items:stretch }
  button,select { font:inherit }
  .seat select { width:100%; font:inherit; padding:8px; background:var(--surface); color:var(--text); border:1px solid var(--border); border-radius:6px }
  .control { padding:8px 16px; border:1px solid var(--border); border-radius:6px; color:var(--primary); background:var(--surface); cursor:pointer }
  .primary { display:block; margin:22px auto; background:var(--primary); color:light-dark(white,var(--page)) }
  .control:disabled { background:var(--subtle); color:var(--muted); cursor:default }
  .gomoku { --accent:light-dark(#067965,#63dbc3); --gold:light-dark(#876318,#efc775); padding:clamp(10px,2vw,30px); font-family:system-ui,"Microsoft YaHei",sans-serif }
  .gomoku { height:100dvh; min-height:0; overflow:hidden }
  .game { height:100%; display:grid; grid-template-rows:auto minmax(0,1fr) auto }
  .game.arena { max-width:1580px; container:arena / inline-size }
  .game-content { min-height:0; overflow:auto; overscroll-behavior:contain; padding:2px }
  .game > .error:empty { min-height:0 }
  .heading { position:relative; min-height:48px }
  .arena-actions { display:flex; justify-self:end; align-items:center; gap:8px }
  .chat-toggle { position:relative }
  .chat-unread { position:absolute; top:0; right:0; transform:translate(25%,-38%); border-radius:1em; padding:0 4px; min-width:16px; background:#b72938; color:white; font:600 11px/16px system-ui; text-align:center; pointer-events:none }
  @media(min-width:964px) {
    .gomoku:has(.scene-member-overlay .workspace-right-panel.is-open) { padding-right:calc(var(--scene-sidebar-width, 330px) + 2vw) }
  }
  .scene-member-overlay .workspace-right-panel-view:has(.scoped-chat), .workspace-right-drawer .workspace-right-panel-view:has(.scoped-chat) { height:100%; min-height:0 }
  :is(.scene-member-overlay .workspace-right-panel-body, .workspace-right-drawer .ant-drawer-body):has(> .workspace-right-panel-view > .scoped-chat) { padding:0 }
  .workspace-right-panel-view > .scoped-chat .reading-pane > .message-timeline-scroll { overflow-y:auto; scrollbar-gutter:auto }
  .workspace-right-panel-view > .scoped-chat .reading-pane .message-timeline-items { width:100%; max-width:none; padding-inline:0; margin-inline:0 }
  .workspace-right-panel-view > .scoped-chat .message-item { padding-inline:6px }
  .workspace-right-panel-view > .scoped-chat .realtime-chat-region > .message-composer { width:calc(100% - 8px); max-width:none; margin:0 4px max(4px, env(safe-area-inset-bottom)) }
  .heading h1 { font:650 clamp(20px,2vw,28px)/1.2 system-ui,sans-serif; letter-spacing:.05em }
  .arena .heading { display:grid; grid-template-columns:1fr auto 1fr }
  .arena .heading .phase { border:1px solid var(--border); background:var(--surface); padding:4px 17px; border-radius:32px; font-weight:600 }
  .live { justify-self:end; font-size:.84em; color:var(--accent) }
  .live::before { content:""; display:inline-block; width:8px; height:8px; border-radius:50%; background:currentColor; margin-right:7px }
  .arena-layout { display:grid; grid-template-columns:minmax(160px,1fr) minmax(280px,min(72vh,720px)) minmax(160px,1fr); align-items:center; gap:clamp(10px,1.7vw,28px) }
  .player { min-width:0; padding:clamp(12px,1.6vw,26px); border:1px solid var(--border); border-radius:14px; background:linear-gradient(145deg,var(--surface),var(--page)); transition:border-color .35s,box-shadow .35s,background-color .35s }
  .player.active { border-color:var(--accent); box-shadow:0 0 0 1px color-mix(in srgb,var(--accent) 28%,transparent) }
  .player.winner { border-color:var(--gold); box-shadow:0 0 18px color-mix(in srgb,var(--gold) 15%,transparent) }
  .role,.history-title { font-size:.83em; font-weight:600; color:var(--muted) }
  .identity { display:flex; align-items:center; gap:clamp(10px,1.2cqw,20px); margin:18px 0 }
  .portrait { flex:none; position:relative; width:clamp(44px,6cqw,106px); aspect-ratio:1; border-radius:18%; background:linear-gradient(135deg,var(--subtle),var(--surface)); border:1px solid var(--border); display:grid; place-items:center; font-size:clamp(20px,3vw,44px); font-family:serif }
  .portrait img { position:absolute; inset:0; width:100%; height:100%; object-fit:cover; border-radius:inherit }
  .portrait::after { content:""; position:absolute; bottom:-2px; right:-2px; width:29%; aspect-ratio:1; border-radius:50%; background:var(--stone); box-shadow:0 1px 4px #0006; border:1px solid #98968f }
  .black { --stone:radial-gradient(ellipse at 31% 23%,#73787a 0%,#34383b 25%,#11151a 61%,#08090b 83%,#434645 100%) }
  .white { --stone:radial-gradient(ellipse at 30% 23%,#fff 3%,#faf9f4 40%,#dfddd4 76%,#b2afa5 100%) }
  .who { min-width:0 }
  .who strong { display:block; white-space:nowrap; overflow:hidden; text-overflow:ellipsis; font-size:clamp(16px,1.65cqw,28px) }
  .meta { color:var(--muted); font-size:.84em }
  .badge { display:block; margin-top:6px; width:fit-content; font-size:.8em; color:var(--muted) }
  .active .badge { color:var(--accent) }
  .winner .badge { color:var(--gold) }
  .history { border-top:1px solid var(--border); padding-top:12px; min-height:8em }
  .row { display:flex; justify-content:space-between; border-bottom:1px solid color-mix(in srgb,var(--border) 60%,transparent); padding:4px 0; font-variant-numeric:tabular-nums }
  .row small { color:var(--muted) }
  .board { display:grid; grid-template-columns:1.15em 1fr 1.15em; grid-template-rows:1.15em 1fr 1.15em; align-items:stretch; aspect-ratio:1; width:100%; padding:clamp(4px,1vw,15px); color:#523d24; background:#edcf97; background-image:linear-gradient(110deg,#ffe5b679,transparent 44%,#bb813026); border:1px solid #d3ac6d; border-radius:12px; box-shadow:0 8px 22px #0002; font:600 clamp(10px,1vw,15px)/1.1 system-ui,sans-serif }
  .axis { display:grid; text-align:center; align-items:center }
  .horizontal { grid-template-columns:repeat(15,1fr); grid-column:2 }
  .vertical { grid-template-rows:repeat(15,1fr); grid-row:2 }
  .intersections { position:relative; grid-area:2/2; display:grid; grid-template-columns:repeat(15,1fr); grid-template-rows:repeat(15,1fr) }
  .point { position:relative; min-width:0; min-height:0; padding:0; border:0; cursor:pointer; background:linear-gradient(#745b39,#745b39) center/100% 1px no-repeat,linear-gradient(#745b39,#745b39) center/1px 100% no-repeat; color:inherit }
  .point:disabled { opacity:1; cursor:default }
  .point:focus-visible { z-index:3; outline:2px solid #007d80 }
  .star { position:absolute; inset:44%; background:#594129; border-radius:50% }
  .piece { position:absolute; inset:6%; display:grid; place-items:center; border-radius:50%; font:600 clamp(8px,1.15vw,17px)/1 system-ui; background:var(--stone); box-shadow:0 2px 3px #46351e73,inset 0 0 0 1px #58524544; z-index:1 }
  .point.black .piece { color:white }
  .point.white .piece { color:#20262c }
  .last .piece::after { content:""; position:absolute; top:39%; left:39%; width:22%; height:22%; border-radius:50%; background:#de4537; box-shadow:0 0 0 1px #fff8 }
  .numbered .last .piece::after { width:12%; height:12%; left:auto; right:12%; top:13% }
  .point.win::after { content:""; position:absolute; inset:5%; border:2px solid #ffd774; border-radius:50%; z-index:2; box-shadow:0 0 5px #dfaa4177; pointer-events:none }
  .win-line { position:absolute; height:3px; transform-origin:left center; pointer-events:none; z-index:3 }
  .win-line::before { content:""; display:block; height:100%; border-radius:3px; background:#ffdc83; box-shadow:0 0 5px #c98a25; transform-origin:left center }
  .winner .portrait::before { content:"♛"; position:absolute; z-index:2; top:-.6em; right:-.25em; font:700 26px/1 serif; color:var(--gold); text-shadow:0 1px 2px #50380c }
  @keyframes trace-win { from { transform:scaleX(0) } to { transform:scaleX(1) } }
  @keyframes light-stone { from { opacity:0 } to { opacity:1 } }
  @keyframes crown-in { from { opacity:0; transform:translateY(4px) } to { opacity:1; transform:none } }
  @keyframes frame-win { from { border-color:var(--border); box-shadow:none } to { border-color:var(--gold); box-shadow:0 0 18px color-mix(in srgb,var(--gold) 15%,transparent) } }
  @media(prefers-reduced-motion:no-preference) {
    .celebrate .win-line::before { animation:trace-win .75s linear .3s both }
    .celebrate .point.win::after { animation:light-stone .16s ease-out var(--light-at) both }
    .celebrate .player.winner { animation:frame-win .55s ease-out 1.15s both }
    .celebrate .winner .portrait::before,.celebrate .winner .badge,.celebrate .outcome { animation:crown-in .45s ease-out 1.16s both }
  }
  .toolbar { display:flex; justify-content:center; align-items:center; gap:8px; flex-wrap:wrap; margin:16px auto 0; width:fit-content; max-width:100%; background:var(--surface); border:1px solid var(--border); border-radius:18px; padding:7px 12px; font-size:.87em }
  .toolbar button,.toolbar select { background:var(--subtle); color:var(--text); border:1px solid var(--border); border-radius:7px; padding:5px 9px; cursor:pointer }
  .toolbar button:disabled { opacity:.46 }
  .toolbar .resign { color:var(--danger) }
  .resign-dialog { background:var(--surface); color:var(--text); border:1px solid var(--border); border-radius:12px; padding:20px }
  .resign-dialog::backdrop { background:#0006 }
  .resign-dialog p { margin:0 0 16px }
  .resign-dialog-actions { display:grid; grid-template-columns:repeat(2,minmax(0,1fr)); gap:8px }
  .toolbar input { accent-color:var(--accent); max-width:23vw }
  .toolbar label { display:flex; align-items:center; gap:4px }
  .counter { min-width:4em; text-align:center; font-variant-numeric:tabular-nums }
  @keyframes drop-stone { from { transform:translateY(-26%) scale(1.18); opacity:.24 } 72% { transform:translateY(2%) scale(.97) } to { transform:none; opacity:1 } }
  @keyframes enter-arena { from { opacity:0; transform:translateY(6px) } to { opacity:1; transform:none } }
  .landing { animation:drop-stone .26s cubic-bezier(.2,.7,.2,1) both }
  .arena-layout,.seats { animation:enter-arena .3s ease-out }
  @container arena (width <= 780px) {
    .arena-layout { grid-template-columns:1fr 1fr; max-width:640px; margin:auto; gap:8px }
    .board { grid-column:1/-1; grid-row:2 }
    .player { padding:9px 12px }
    .identity { margin:5px 0; gap:8px }
    .history { display:none }
    .arena .heading { margin-bottom:10px }
    .arena .heading .phase { font-size:.82em; padding:4px 8px }
    .live { font-size:.72em }
  }
  @media(prefers-reduced-motion:reduce) { .landing,.arena-layout,.seats,.player.winner .badge { animation:none } .player { transition:none } }
  .game { max-width:1580px }
  .arena-layout { --gap:clamp(10px,1.7cqw,28px); --board-size:min(46cqw,72vh,720px); gap:var(--gap); grid-template-columns:minmax(0,1fr) var(--board-size) minmax(0,1fr); align-items:stretch }
  .player { position:relative; z-index:1; display:grid; grid-template-rows:minmax(0,1fr) minmax(0,1fr); min-height:0; padding:0; overflow:hidden; transition:transform .48s cubic-bezier(.22,.78,.2,1),border-color .35s,box-shadow .35s }
  .profile,.history { padding:clamp(12px,1.6cqw,26px); min-width:0; min-height:0; overflow:auto }
  .profile { display:flex; flex-direction:column; justify-content:safe center }
  .identity { margin:12px 0 0 }
  .history { display:block; border-top:1px solid var(--border); scrollbar-width:thin }
  .history-title { margin-bottom:8px }
  .seat { background:var(--surface) }
  .seat .control,.seat select { display:block; width:100%; margin-top:8px }
  .arena-layout .board { transition:opacity .36s ease,transform .48s ease; align-self:start }
  .lobby .player.black { transform:translateX(calc((var(--board-size) + var(--gap)) / 2)) }
  .lobby .player.white { transform:translateX(calc((var(--board-size) + var(--gap)) / -2)) }
  .lobby .board { opacity:0; transform:scaleX(.75); pointer-events:none }
  .toolbar[hidden],.primary[hidden] { display:none }
  .thinking::after { content:"…………"; display:inline-block; vertical-align:bottom; white-space:nowrap; animation:thinking-dots 1.5s steps(6,end) infinite }
  @keyframes thinking-dots { from { clip-path:inset(0 100% 0 0) } to { clip-path:inset(0) } }
  @container arena (width > 780px) { .arena-layout { grid-template-rows:var(--board-size) } }
  @container arena (width <= 780px) {
    .arena-layout { grid-template-columns:repeat(2,minmax(0,1fr)); gap:8px; align-items:stretch }
    .player { grid-template-rows:auto minmax(0,1fr) }
    .profile,.history { padding:8px 10px }
    .history { max-height:105px }
    .lobby .history { max-height:none }
    .identity { margin:4px 0 }
    .thinking::after { content:"……" }
    .lobby .player.black { transform:translateX(2px) }
    .lobby .player.white { transform:translateX(-2px) }
    .lobby .board { display:none }
  }
  @container arena (max-width:480px) {
    .arena .heading { grid-template-columns:minmax(0,1fr) auto auto; gap:6px; min-height:0; margin-bottom:6px; padding-bottom:6px }
    .heading h1 { font-size:18px; letter-spacing:0; white-space:nowrap }
    .arena .heading .phase { font-size:12px; padding:2px 6px; white-space:nowrap }
    .arena-actions { gap:5px; white-space:nowrap }
    .arena-actions .control { padding:4px 8px; font-size:14px; min-height:32px }
    .arena:not(.lobby) .profile { padding:5px 8px }
    .arena:not(.lobby) .identity { margin:2px 0 0; gap:6px }
    .arena:not(.lobby) .portrait { width:32px; font-size:18px }
    .arena:not(.lobby) .who { line-height:1.25 }
    .arena:not(.lobby) .who strong { font-size:15px }
    .arena:not(.lobby) .meta,.arena:not(.lobby) .role,.arena:not(.lobby) .badge { font-size:12px }
    .arena:not(.lobby) .badge { margin-top:0 }
    .arena:not(.lobby) .history { min-height:0; max-height:26px; padding:3px 8px; font-size:12px; line-height:19px }
    .arena:not(.lobby) .history-title { display:inline; margin-right:6px }
    .arena:not(.lobby) .history:has(.row) .history-title { display:none }
    .arena:not(.lobby) .row { padding:0; min-height:19px }
  }
  @media(prefers-reduced-motion:reduce) {
    .player,.arena-layout .board { transition:none }
    .thinking::after { animation:none }
  }
  .error { color:var(--danger); min-height:1.5em; text-align:center }
`

const side = {black:'黑方', white:'白方'}
function element(tag, text, className) {
  const node = document.createElement(tag)
  if (text !== undefined) node.textContent = text
  if (className) node.className = className
  return node
}

export function mount(root, client) {
  const css = element('style', style)
  const shell = element('main', undefined, 'gomoku')
  function applyAppearance({mode, colors}) {
    shell.style.colorScheme = mode
    for (const [name,value] of Object.entries(colors)) {
      shell.style.setProperty('--' + name,value)
      document.documentElement.style.setProperty('--rt-' + name,value)
    }
  }
  applyAppearance(client.appearance)
  const unsubscribeAppearance = client.onAppearanceChanged(appearance => { applyAppearance(appearance); memberSidebar.update() })
  const game = element('section', undefined, 'game')
  const heading = element('header', undefined, 'heading')
  const phase = element('span', '', 'phase')
  const live = element('span', '', 'live')
  live.hidden = true
  const actions = element('div', '', 'arena-actions')
  const chat = element('button', '对话', 'control chat-toggle')
  const unreadBadge = element('span', '', 'chat-unread')
  unreadBadge.hidden = true
  unreadBadge.setAttribute('aria-hidden','true')
  chat.append(unreadBadge)
  chat.onclick = () => memberSidebar.openChat()
  actions.append(live, chat)
  heading.append(element('h1','五子棋'), phase, actions)
  const body = element('div', undefined, 'game-content')
  const error = element('div', '', 'error')
  error.setAttribute('role','status')
  game.append(heading, body, error)
  shell.append(game)
  root.replaceChildren(css, shell)

  const me = client.context.participantId
  let members = client.context.members
  let state, active = true, busy = false, reading = false, rosterRequest = 0
  let pendingMove
  function accept(snapshot) {
    if (!active || (state && snapshot.revision < state.revision)) return
    const changed = !state || snapshot.revision !== state.revision
    if (state && snapshot.moves.length < state.moves.length) { if (arena) arena.displayed=null; cursor=null; stopReplay() }
    state = snapshot
    if (changed) { render(); memberSidebar.update() }
  }
  let pendingRead = false
  async function read() {
    if (!active) return
    if (reading) { pendingRead = true; return }
    reading = true
    try { accept(await client.action('gomoku_read')) }
    catch (e) { if (active) error.textContent = String(e.message ?? e) }
    finally {
      reading = false
      if (pendingRead) { pendingRead = false; void read() }
    }
  }
  async function write(action, input) {
    if (busy || !active) return
    busy = true
    error.textContent = ''
    render()
    try {
      accept(await client.action(action, input))
      pendingMove = undefined
    } catch (e) {
      if (active) error.textContent = String(e.message ?? e)
      await read()
    } finally {
      busy = false
      if (active) render()
    }
  }
  function button(text, handler, disabled = false) {
    const node = element('button', text, 'control')
    node.type = 'button'
    node.disabled = disabled || busy
    node.onclick = handler
    return node
  }
  function seatActions(card,color) {
    card.replaceChildren(element('div','棋位操作','history-title'))
    if (state.players[color]) {
      const {participantId} = state.players[color]
      const isSelf = participantId === me
      if (isSelf || members.some(m => m.participantId === participantId && m.type === 'agent' && m.membershipState === 'joined')) {
        const expectedRevision = state.revision
        card.append(button(isSelf ? '离开棋位' : '移出 AI', () =>
          write('gomoku_unseat',{participantId,expectedRevision})))
      }
    } else {
      const occupied = [state.players.black?.participantId,state.players.white?.participantId]
      const sit = id => write('gomoku_seat', { color, participantId:id })
      card.append(button('自己入场', () => sit(me), occupied.includes(me)))
      const select = element('select')
      select.setAttribute('aria-label', side[color] + '选择 AI')
      select.add(new Option('选择 AI 入场',''))
      for (const m of members.filter(m => m.type === 'agent' && m.membershipState === 'joined' && !occupied.includes(m.participantId)))
        select.add(new Option(m.displayName,m.participantId))
      select.disabled = busy || select.options.length === 1
      select.onchange = () => { if (select.value) sit(select.value) }
      card.append(select)
    }
  }
  function play(x,y) {
    if (!pendingMove || pendingMove.x !== x || pendingMove.y !== y || pendingMove.expectedRevision !== state.revision)
      pendingMove = {operationId:crypto.randomUUID(),expectedRevision:state.revision,x,y}
    return write('gomoku_move',pendingMove)
  }
  let arena, cursor = null, replayTimer, speed = 1, numbered = false
  const columns = 'ABCDEFGHIJKLMNO'
  const position = move => columns[move.x-1] + move.y

  function stopReplay() {
    clearInterval(replayTimer)
    replayTimer = undefined
  }
  function seek(to) {
    stopReplay()
    cursor = to === null ? null : Math.max(0,Math.min(to,state.moves.length))
    render()
  }
  function replay() {
    stopReplay()
    replayTimer = setInterval(() => {
      if (cursor >= state.moves.length) { seek(null); return }
      cursor++
      render()
    },1000/speed)
  }
  function axis(values,horizontal,edge) {
    const node = element('div',undefined,'axis '+(horizontal?'horizontal':'vertical'))
    node.style[horizontal?'gridRow':'gridColumn'] = edge
    node.setAttribute('aria-hidden','true')
    for (const value of values) node.append(element('span',value))
    return node
  }
  function makePlayer(color) {
    const card = element('section',undefined,'player '+color)
    const profile = element('div',undefined,'profile')
    profile.append(element('div',side[color]+(color==='black'?' · 先手':' · 后手'),'role'))
    const portrait = element('div',undefined,'portrait')
    const name = element('strong'), meta = element('div','','meta'), badge = element('span','','badge')
    const who = element('div',undefined,'who'), identity = element('div',undefined,'identity')
    who.append(name,meta,badge)
    identity.append(portrait,who)
    const history = element('div',undefined,'history')
    profile.append(identity)
    card.append(profile,history)
    return {card,portrait,name,meta,badge,history}
  }
  function updatePlayer(color,moves,turn,result) {
    const {card,portrait,name,meta,badge,history} = arena.players[color]
    const seat = state.players[color]
    const setup=state.phase==='setup'
    const member = seat && members.find(m=>m.participantId===seat.participantId)
    name.textContent = seat ? seat.displayName || side[color] : '等待入座'
    meta.textContent = !seat ? '' : member?.type==='agent' ? 'AI 棋手' : member?.type==='human' ? '人类棋手' : '棋手'
    const avatar = member?.avatarUrl || ''
    if (portrait.dataset.src!==avatar || portrait.dataset.name!==name.textContent) {
      portrait.dataset.src = avatar
      portrait.dataset.name = name.textContent
      portrait.replaceChildren(element('span',seat ? Array.from(name.textContent)[0] : (color==='black'?'黑':'白')))
      if (avatar) {
        const img = element('img')
        img.alt = ''
        img.onerror = () => img.remove()
        img.src = avatar
        portrait.append(img)
      }
    }
    card.classList.toggle('active',turn===color)
    card.classList.toggle('winner',result===color)
    const thinking=turn===color && member?.type==='agent' && cursor===null && state.phase==='playing'
    badge.classList.toggle('thinking',thinking)
    badge.textContent = setup ? (seat?'已就位':'空席') : thinking ? '轮到落子 · 思考中' : result==='draw' ? '和棋' : result ? (result===color?'获胜':'落败') :
      turn===color?'轮到落子':'等待对手'
    history.classList.toggle('seat',setup)
    if (setup) { seatActions(history,color); return }
    history.replaceChildren(element('div','落子记录','history-title'))
    let count = 0
    for (let i=moves.length-1;i>=0;i--) {
      if (moves[i].color!==color) continue
      const row = element('div',undefined,'row')
      row.append(element('small','第 '+(i+1)+' 手'),element('strong',position(moves[i])))
      history.append(row)
      count++
    }
    if (!count) history.append(element('small','尚未落子','meta'))
  }
  function makeArena() {
    const layout = element('div',undefined,'arena-layout')
    const players = {black:makePlayer('black'),white:makePlayer('white')}
    const frame = element('div',undefined,'board')
    const grid = element('div',undefined,'intersections'), cells = []
    grid.setAttribute('aria-label','五子棋棋盘')
    const rows = Array.from({length:15},(_,i)=>i+1)
    frame.append(axis(columns,true,1),axis(rows,false,1),grid,axis(rows,false,3),axis(columns,true,3))
    for (let y=1;y<=15;y++) for (let x=1;x<=15;x++) {
      const cell = element('button',undefined,'point')
      cell.type='button'
      cell.onclick = () => play(x,y)
      if ((x===8 && y===8) || ([4,12].includes(x) && [4,12].includes(y))) cell.append(element('span','','star'))
      cells.push(cell)
      grid.append(cell)
    }
    layout.append(players.black.card,frame,players.white.card)
    const toolbar = element('div',undefined,'toolbar')
    toolbar.setAttribute('aria-label','棋局工具栏')
    const current = () => cursor ?? state.moves.length
    const previous = button('上一步',()=>seek(current()-1))
    const toggle = button('暂停',()=>{})
    const forward = button('下一步',()=>seek(current()+1))
    const range = element('input')
    range.type='range'; range.min='0'; range.setAttribute('aria-label','回放手数')
    range.oninput = () => seek(Number(range.value))
    const counter = element('span','','counter')
    const rate = element('select')
    rate.setAttribute('aria-label','回放速度')
    for (const v of [.5,1,2]) rate.add(new Option(v+'×',String(v)))
    rate.value=String(speed)
    rate.onchange = () => { speed=Number(rate.value); if (replayTimer) replay() }
    const label = element('label'), check = element('input')
    check.type='checkbox'; check.checked=numbered
    check.onchange = () => { numbered=check.checked; render() }
    label.append(check,'显示手数')
    const follow = button('回到实时',()=>seek(null))
    const reset = button('返回开局',()=>write('gomoku_reset',{expectedRevision:state.revision}))
    const dialog = element('dialog',undefined,'resign-dialog')
    dialog.setAttribute('aria-label','确认投降')
    const cancel = button('取消',()=>dialog.close())
    let resignRevision
    const confirm = button('确认投降',()=>{
      dialog.close()
      void write('gomoku_resign',{expectedRevision:resignRevision})
    })
    const actions = element('div',undefined,'resign-dialog-actions')
    actions.append(confirm,cancel)
    dialog.append(element('p','投降后对手将获胜，确定投降吗？'),actions)
    const resign = button('投降',()=>{
      resignRevision=state.revision
      dialog.showModal()
      cancel.focus()
    })
    resign.classList.add('resign')
    toolbar.append(previous,toggle,forward,range,counter,rate,label,follow,resign,reset,dialog)
    const start=button('开始对局',()=>write('gomoku_start',{}))
    start.classList.add('primary')
    body.replaceChildren(layout,toolbar,start)
    return {players,grid,cells,frame,toolbar,start,previous,toggle,forward,range,counter,follow,reset,resign,dialog,displayed:null}
  }
  function drawVictory(lines,last) {
    for (const line of arena.grid.querySelectorAll('.win-line')) line.remove()
    for (const cell of arena.grid.querySelectorAll('.win')) {
      cell.classList.remove('win')
      cell.style.removeProperty('--light-at')
    }
    for (const segment of lines) {
      let {start,end}=segment
      if (last.x===start.x && last.y===start.y) [start,end]=[end,start]
      const dx=end.x-start.x, dy=end.y-start.y
      const length=Math.max(Math.abs(dx),Math.abs(dy))
      for (let i=0;i<=length;i++) {
        const cell=arena.cells[(start.y-1+i*Math.sign(dy))*15+start.x-1+i*Math.sign(dx)]
        const delay=300+750*i/length
        if (!cell.classList.contains('win') || delay<parseFloat(cell.style.getPropertyValue('--light-at')))
          cell.style.setProperty('--light-at',delay+'ms')
        cell.classList.add('win')
      }
      const line=element('span',undefined,'win-line')
      line.style.left=(start.x-.5)*100/15+'%'
      line.style.top='calc('+(start.y-.5)*100/15+'% - 1.5px)'
      line.style.width=Math.hypot(dx,dy)*100/15+'%'
      line.style.transform='rotate('+Math.atan2(dy,dx)+'rad)'
      arena.grid.append(line)
    }
  }
  function updateArena() {
    const n=cursor ?? state.moves.length
    const moves=state.moves.slice(0,n)
    const result=n===state.moves.length ? state.result : null
    const turn=result ? null : n%2 ? 'white' : 'black'
    const lines=result ? state.lines : []
    const byPoint=new Map(moves.map((m,i)=>[(m.y-1)*15+m.x-1,{color:m.color,ply:i+1}]))
    const canMove=cursor===null && state.phase==='playing' && state.players[state.turn]?.participantId===me && !busy
    const victory = lines.length ? state.revision : null
    if (arena.victory !== victory) {
      game.classList.toggle('celebrate',victory!==null && arena.displayed!==null)
      drawVictory(lines,moves.at(-1))
      if (victory!==null) {
        const {start,end}=lines[0]
        const direction=lines.length>1?'多线连五':start.y===end.y?'横向连五':start.x===end.x?'纵向连五':'斜线连五'
        phase.replaceChildren('第 '+n+' 手 · ',element('span',side[result]+'胜 · '+direction,'outcome'))
      }
      arena.victory=victory
    }
    if (victory===null) phase.textContent='第 '+n+' 手 · '+(state.resigned && result ? side[state.resigned]+'投降 · '+side[result]+'胜' : result==='draw'?'和棋':'轮到'+side[turn])
    live.textContent=cursor!==null?'回放':result?'终局':'现场'
    for (const color of ['black','white']) updatePlayer(color,moves,turn,result)
    arena.grid.classList.toggle('numbered',numbered)
    arena.cells.forEach((cell,i)=>{
      const stone=byPoint.get(i)
      const x=i%15+1, y=Math.floor(i/15)+1
      const piece=cell.querySelector('.piece')
      cell.classList.toggle('black',stone?.color==='black')
      cell.classList.toggle('white',stone?.color==='white')
      cell.classList.toggle('last',!!stone && stone.ply===n)
      cell.disabled=!canMove || !!stone
      cell.setAttribute('aria-label',x+','+y+' '+(stone?side[stone.color]:'空'))
      if (stone) {
        const disk=piece || element('span',undefined,'piece')
        disk.textContent=numbered?String(stone.ply):''
        if (!piece) {
          if (arena.displayed!==null && stone.ply>arena.displayed) disk.classList.add('landing')
          cell.append(disk)
        }
      } else piece?.remove()
    })
    arena.displayed=n
    arena.previous.disabled=n===0
    arena.forward.disabled=n===state.moves.length
    arena.toggle.disabled=!state.moves.length
    arena.toggle.textContent=replayTimer?'暂停':cursor===null?(result?'重播':'暂停'):'播放'
    if (result && cursor===null) arena.toggle.onclick=()=>{cursor=0; replay(); render()}
    else arena.toggle.onclick=()=>{
      if (cursor===null || replayTimer) seek(n)
      else if (cursor===state.moves.length && !result) seek(null)
      else { if (cursor===state.moves.length) cursor=0; replay(); render() }
    }
    arena.range.max=String(state.moves.length)
    arena.range.value=String(n)
    arena.counter.textContent=n+' / '+state.moves.length
    arena.follow.disabled=false
    arena.follow.hidden=cursor===null
    arena.follow.textContent=state.phase==='finished'?'回到终局':'回到实时'
    arena.reset.hidden=state.phase!=='finished'
    arena.resign.hidden=state.phase!=='playing' || cursor!==null ||
      ![state.players.black,state.players.white].some(seat=>seat?.participantId===me)
    arena.resign.disabled=busy
    if (arena.dialog.open && arena.resign.hidden) arena.dialog.close()
    arena.reset.disabled=busy
  }
  function render() {
    if (!state) return
    const setup=state.phase==='setup'
    if (!arena) arena=makeArena()
    game.classList.add('arena')
    game.classList.toggle('lobby',setup)
    live.hidden=setup
    arena.toolbar.hidden=setup
    arena.frame.inert=setup
    arena.frame.setAttribute('aria-hidden',String(setup))
    arena.start.hidden=!setup
    if (setup) {
      arena.displayed=null
      arena.victory=null
      drawVictory([],null)
      game.classList.remove('celebrate')
      cursor=null
      stopReplay()
      const ready=state.players.black && state.players.white
      phase.textContent=ready?'双方已就位':state.players.black?'等待白方入座':state.players.white?'等待黑方入座':'等待双方入座'
      arena.start.disabled=busy || !ready
      for (const color of ['black','white']) updatePlayer(color,[],null,null)
    } else {
      updateArena()
    }
  }
  const memberSidebar = mountMemberSidebar(shell, client, {
    chat: () => createElement(RoomPublicChat, {client}),
    members: () => members,
    badge: member => state?.players.black?.participantId === member.participantId ? '黑方'
      : state?.players.white?.participantId === member.participantId ? '白方' : '观战',
    refresh: roster,
    onError: message => { error.textContent = message },
  })
  async function roster() {
    const request = ++rosterRequest
    try {
      const result = await client.room('members')
      if (active && request === rosterRequest) { members = result.members; if (state) render(); memberSidebar.update() }
    } catch (e) { if (active) error.textContent = String(e.message ?? e) }
  }
  const stopUnread = observePublicUnread(client, count => {
    unreadBadge.hidden = count === 0
    unreadBadge.textContent = count ? String(count) : ''
    chat.setAttribute('aria-description', count ? count + ' 条公屏消息未读' : '没有未读消息')
  }, message => { error.textContent = message })
  const unsubscribe = client.onMembersChanged(() => { void roster(); void read() })
  void roster()
  const stopEvents = client.onEvent(event => { if (event.name === 'state.changed') void read() })
  void read()
  return () => { active = false; stopUnread(); stopEvents(); stopReplay(); memberSidebar.dispose(); unsubscribe(); unsubscribeAppearance() }
}
