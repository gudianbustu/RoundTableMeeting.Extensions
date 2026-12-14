import { useEffect, useMemo, useRef, useState } from 'react'
import { XiangqiBoard } from './Chessboard.jsx'

const colorName = {red: '红方', black: '黑方'}
const sides = ['red', 'black']
const paths = {
  chat: 'M4 4h16a1 1 0 0 1 1 1v11a1 1 0 0 1-1 1h-9l-6 4v-4H4a1 1 0 0 1-1-1V5a1 1 0 0 1 1-1ZM7 10h.1m4.9 0h.1m4.9 0h.1',
  start: 'M5 5v14M18 5l-8 7 8 7',
  back: 'M15 5l-7 7 7 7', next: 'M9 5l7 7-7 7',
  play: 'M6 4l13 8-13 8Z',
  book: 'M12 6q-6-3-10-1v14q5-2 10 1 5-3 10-1V5q-4-2-10 1v14',
  undo: 'M10 4L3 10l7 6M4 10h10a7 7 0 0 1 7 7v2',
  flag: 'M5 21V4c5-4 9 4 15 0v10c-6 4-10-4-15 0',
  draw: 'M4 9h16M4 15h16'
}
function Icon({name}) {
  return <svg aria-hidden="true" viewBox="0 0 24 24" width="18" height="18" fill="none"
    stroke="currentColor" strokeWidth="1.9" strokeLinecap="round" strokeLinejoin="round"><path d={paths[name]} /></svg>
}

function Landscape() {
  return <svg className="xq-landscape" viewBox="0 0 1440 600" preserveAspectRatio="none" aria-hidden="true">
    <defs>
      <linearGradient id="xq-mist" x1="0" x2="0" y1="0" y2="1">
        <stop stopColor="currentColor"/><stop offset=".92" stopColor="currentColor" stopOpacity="0"/>
      </linearGradient>
    </defs>
    <g fill="url(#xq-mist)">
      <path opacity=".16" d="M0 20L34 52 51 71 69 69 144 161 163 159 213 199 235 206 313 264 401 278 557 330 707 304 902 331 1072 235 1142 230 1168 202 1214 193 1297 118 1325 142 1336 133 1390 195 1440 183V510H0Z"/>
      <path opacity=".22" d="M0 153L65 195 98 188 137 224 150 220 217 301 254 315 372 411 580 440 1121 376 1206 339 1231 300 1293 279 1367 196 1418 179 1440 134V605H0Z"/>
      <path opacity=".38" d="M0 330L27 340 72 395 107 403 164 444 278 487 363 549 1085 561 1171 470 1236 456 1333 333 1349 355 1388 296 1440 281V700H0Z"/>
    </g>
    <path fill="currentColor" opacity=".65" d="M1284 43q18-4 27 6 7-15 26-16-18 5-25 21-11-9-28-11M1341 77q11-2 17 3 6-9 17-9-11 3-17 13-6-6-17-7M79 107q17-3 26 7 9-12 25-9-17 2-25 14-9-9-26-12"/>
  </svg>
}

function Seats({ state, members, me, setup, send, busy, turn }) {
  const seated = sides.map(side => state[side]?.participantId)
  const available = members.filter(m => m.type === 'agent' && m.membershipState === 'joined' && !seated.includes(m.participantId))
  return <div className="xq-seats">
    {sides.map(color => {
      const seat = state[color]
      const self = seat?.participantId === me
      const ai = seat && members.some(m => m.participantId === seat.participantId && m.type === 'agent')
      return <section key={color} data-color={color} aria-label={colorName[color]} className={'xq-seat ' + color + (turn === color ? ' active' : '')}>
        <div className="xq-player">
          <span className="xq-piece" aria-hidden="true">{color === 'red' ? '帅' : '将'}</span>
          <div>
            <small>{colorName[color]}{setup && color === 'red' && ' · 先手'}{self ? ' · 我' : ai ? ' · AI' : ''}</small>
            <strong title={seat?.displayName}>{seat?.displayName ?? '空棋位'}</strong>
          </div>
        </div>
        {setup && (seat
          ? (self || ai) && <button disabled={busy} onClick={() => send('unseat', {color})}>{self ? '离开棋位' : '移出 AI'}</button>
          : <div className="xq-choose">
            {!seated.includes(me) && <button disabled={busy} onClick={() => send('seat', {color, participantId: me})}>自己入座</button>}
            <select value="" aria-label={colorName[color] + '选择 AI'} disabled={!available.length || busy}
              onChange={e => send('seat', {color, participantId: e.target.value})}>
              <option value="" disabled>{available.length ? '选择 AI' : '暂无 AI'}</option>
              {available.map(m => <option key={m.participantId} value={m.participantId}>{m.displayName}</option>)}
            </select>
          </div>)}
      </section>
    })}
  </div>
}

function Score({moves, cursor, seek}) {
  const list = useRef(null)
  const current = cursor ?? moves.length
  useEffect(() => {
    const el = list.current?.querySelector('[aria-current="step"]')
    if (el) {
      const area = list.current.getBoundingClientRect()
      const row = el.getBoundingClientRect()
      if (row.top < area.top) list.current.scrollTop += row.top - area.top
      if (row.bottom > area.bottom) list.current.scrollTop += row.bottom - area.bottom
    } else if (list.current) list.current.scrollTop = 0
  }, [current])
  return <section className="xq-score">
    <div className="xq-row">
      <strong><Icon name="book"/> 棋谱</strong>
      <small>{cursor === null ? '共 ' + moves.length + ' 着' : '回看 ' + cursor + ' / ' + moves.length}</small>
    </div>
    <div className="xq-line xq-files"><span>回合</span><span>红方</span><span>黑方</span></div>
    <div className="xq-list" ref={list}>
      {moves.length === 0 && <small>等待红方走出第一着</small>}
      {Array.from({length: Math.ceil(moves.length / 2)}, (_, row) =>
        <div className="xq-line" key={row}>
          <span>{row + 1}</span>
          {moves.slice(2*row, 2*row + 2).map((m, i) => {
            const ply = 2*row + i + 1
            return <button key={i} aria-current={current === ply ? 'step' : undefined} onClick={() => seek(ply)}>
              {m.notation}{m.check && <sup>将</sup>}
            </button>
          })}
        </div>)}
    </div>
    <div className="xq-playback">
      <button disabled={!current} aria-label="初始局面" title="初始局面" onClick={() => seek(0)}><Icon name="start"/></button>
      <button disabled={!current} aria-label="上一着" title="上一着" onClick={() => seek(current - 1)}><Icon name="back"/></button>
      <button disabled={current === moves.length} aria-label="下一着" title="下一着" onClick={() => seek(current + 1)}><Icon name="next"/></button>
      <button disabled={cursor === null} onClick={() => seek(null)}>{cursor === null ? '现场' : '回到现场'}</button>
    </div>
  </section>
}

function Request({state, side, busy, send}) {
  const {kind, color, undoCount} = state.request
  const type = kind === 'undo' ? '悔棋' : '求和'
  return <div className="xq-request">
    <b>{colorName[color]}提出{type}</b>
    <div>{kind === 'undo' ? '将撤销 ' + state.moves.slice(-undoCount).map(m => m.notation).join('、') : '同意后本局以和棋结束'}</div>
    {side && <div className="xq-actions">{side === color
      ? <button disabled={busy} onClick={() => send('withdraw')}>撤回申请</button>
      : <>
        <button disabled={busy} onClick={() => send('decline')}>拒绝</button>
        <button className="xq-primary" disabled={busy} onClick={() => send('accept')}>同意{type}</button>
      </>}</div>}
  </div>
}

function Controls({state, side, send, busy, replay}) {
  const [resigning, setResigning] = useState(false)
  if (state.phase !== 'playing')
    return <button className="xq-primary" disabled={busy} onClick={() => send('reset')}>返回开局</button>
  if (!side || replay) return null
  if (resigning) return <div className="xq-actions">
    <button disabled={busy} onClick={() => setResigning(false)}>取消</button>
    <button className="resign" disabled={busy} onClick={() => send('resign')}>确认认输</button>
  </div>
  return <div className="xq-actions">
    {!state.request && <>
      <button disabled={busy || !state.moves.some(m => m.color === side)} onClick={() => send('undo')}><Icon name="undo"/>悔棋</button>
      <button disabled={busy} onClick={() => send('draw')}><Icon name="draw"/>求和</button>
    </>}
    <button className="resign" disabled={busy} onClick={() => setResigning(true)}><Icon name="flag"/>认输</button>
  </div>
}

function atPly(initial, moves, ply) {
  const board = [...initial]
  for (const move of moves.slice(0, ply)) {
    board[move.to] = board[move.from]
    board[move.from] = '.'
  }
  return board.join('')
}

function Match({state, members, me, busy, unread, send, chat}) {
  const [selection, choose] = useState(null)
  const [cursor, setCursor] = useState(null)
  const {phase, moves, request, revision} = state
  const setup = phase === 'setup'
  const playing = phase === 'playing'
  const side = sides.find(color => state[color]?.participantId === me)
  const selected = selection?.revision === revision ? selection.index : null
  // A live move must not advance a viewer's local replay. A takeback can remove its target.
  const ply = cursor === null ? null : Math.min(cursor, moves.length)
  useEffect(() => {
    if (cursor !== ply) setCursor(ply)
  }, [cursor, ply])
  const seek = value => { choose(null); setCursor(value) }
  const board = useMemo(() => ply === null ? state.board : atPly(state.initial, moves, ply), [state, ply, moves])
  const last = ply === 0 ? null : moves[(ply ?? moves.length) - 1]
  const turn = ply !== null ? (ply % 2 ? 'black' : 'red') : state.turn
  const check = ply !== null ? last?.check : state.inCheck
  const enabled = playing && !request && !busy && ply === null && side === state.turn
  const result = phase === 'aborted' ? '本局中止' : state.result === 'draw' ? '和棋' : colorName[state.result] + '胜'
  const status = ply !== null ? (ply ? '回看第 ' + ply + ' 着' : '初始局面')
    : !playing ? result : request ? '等待答复' : check ? colorName[turn] + '应将' : '轮到' + colorName[turn]
  const ready = state.red && state.black
  return <div className={'xq-table ' + (setup ? 'xq-setup' : 'xq-game')}>
    <header>
      <h1>中国象棋</h1>
      <button aria-label="对话" onClick={chat}><Icon name="chat"/>对话{unread > 0 && <span className="xq-badge">{unread}</span>}</button>
    </header>
    <XiangqiBoard board={board} flipped={side === 'black'} turn={turn} last={last} check={check} enabled={enabled}
      legal={state.legal} selected={selected} select={index => choose({revision, index})} send={send}/>
    <div className="xq-console">
      <Seats {...{state, members, me, setup, send, busy}} turn={playing && !request && ply === null ? turn : null} />
      {setup ? <>
        <p className="xq-invite">{ready ? '双方已就座，可以开始对局' : '可自己入座，也可邀请房间内的 AI 执棋'}</p>
        <button className="xq-primary" disabled={busy || !ready} onClick={() => send('start')}><Icon name="play"/>开始对局</button>
      </> : <>
        <div role="status" className="xq-status">
          <div className="xq-row">
            <strong>{status}{check && ply !== null && ' · 将军'}</strong>
            {ply === null && !playing ? <span>{state.reason}</span>
              : <span>{last ? colorName[last.color] + ' ' + last.notation : '红方先行'}</span>}
          </div>
          {ply === null && playing && !request && state.repeated && <div>局面重复，可以换一种走法，或向对方求和。</div>}
          {ply === null && playing && !request && state.notice && <div>{state.notice}</div>}
          {ply !== null && !playing && <div>{result} · {state.reason}</div>}
        </div>
        {request && <Request {...{state, side, busy, send}}/>}
        <Score moves={moves} cursor={ply} seek={seek} />
        <Controls key={revision} {...{state, side, send, busy}} replay={ply !== null} />
      </>}
    </div>
  </div>
}

export function XiangqiTable(props) {
  const {state, error, refresh} = props
  return <>
    <Landscape/>
    {state ? <Match key={state.phase === 'setup' ? 'setup' : 'game'} {...props}/>
      : !error && <p>正在读取棋局…</p>}
    {error && <div role="alert" className="xq-error">{error}<button onClick={refresh}>刷新</button></div>}
  </>
}
