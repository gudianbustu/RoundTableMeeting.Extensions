import { memo } from 'react'

const glyphs = {
  K: '帅', A: '仕', B: '相', N: '马', R: '车', C: '炮', P: '兵',
  k: '将', a: '士', b: '象', n: '马', r: '车', c: '炮', p: '卒'
}
const blackFiles = '１２３４５６７８９'
const redFiles = '九八七六五四三二一'
const files = Array.from({length: 9}, (_, i) => i)
const points = Array.from({length: 90}, (_, i) => i)
const ranks = [2, 3, 6, 7]

const Lattice = memo(function Lattice({ flipped }) {
  const [top, bottom] = flipped
    ? [[...redFiles].reverse(), [...blackFiles].reverse()] : [blackFiles, redFiles]
  return <svg className="xq-lattice" viewBox="0 0 940 1140" aria-hidden="true">
    <defs>
      <filter id="xq-wood">
        <feTurbulence type="fractalNoise" baseFrequency=".006 .18" numOctaves="3" seed="14" />
        <feColorMatrix type="saturate" values="0" />
      </filter>
      <g id="xq-cross" strokeWidth="3">
        <path d="M8 -25V-8H25 M8 25V8H25" />
      </g>
    </defs>
    <rect width="940" height="1140" filter="url(#xq-wood)" opacity=".22" style={{mixBlendMode: 'multiply'}} />
    <g fill="none" stroke="#623a1e">
      <rect x="60" y="110" width="820" height="920" strokeWidth="5" />
      <g transform="translate(70 120)" strokeWidth="2.6">
        <rect width="800" height="900"/>
        <path d="M300 0l200 200M500 0L300 200M300 700l200 200M500 700L300 900" />
        {files.slice(1).map(n => <path key={n} d={`M0 ${n * 100}h800`} />)}
        {files.slice(1, -1).map(n => <path key={n} d={`M${n * 100} 0v400m0 100v400`} />)}
        {ranks.map(r => <g key={r}>
          {(r === 2 || r === 7 ? [1, 7] : [0, 2, 4, 6, 8]).map(f =>
            <g key={f} transform={`translate(${100 * f} ${100 * r})`}>
              {f < 8 && <use href="#xq-cross" />}
              {f > 0 && <use href="#xq-cross" transform="scale(-1 1)"/>}
            </g>)}
        </g>)}
      </g>
    </g>
    <g fill="#57351d" fontSize="34" fontWeight="bold" textAnchor="middle">
      {files.map(i => <g key={i}>
        <text x={70 + 100*i} y="54">{top[i]}</text>
        <text x={70 + 100*i} y="1110">{bottom[i]}</text>
      </g>)}
    </g>
    <g fill="#623a1e" textAnchor="middle" fontWeight="bold" fontSize="58">
      <text x="210" y="589">楚　河</text>
      <text x="730" y="589">汉　界</text>
    </g>
  </svg>
})

export function XiangqiBoard({board, flipped, last, check, turn, selected, legal, enabled, select, send}) {
  const targets = new Set(legal.filter(m => m.from === selected).map(m => m.to))
  return <div className="xq-frame">
    <div className="xq-wood" role="group" aria-label={flipped ? '黑方视角棋盘' : '红方视角棋盘'}>
      <Lattice flipped={flipped} />
      {points.map(i => {
        const index = flipped ? 89 - i : i
        const code = board[index]
        const glyph = glyphs[code]
        const red = glyph && code === code.toUpperCase()
        const own = glyph && (red ? 'red' : 'black') === turn
        const target = targets.has(index)
        const danger = check && code.toLowerCase() === 'k' && (own || (!turn && last && (red ? 'red' : 'black') !== last.color))
        const file = index % 9
        const rank = Math.floor(index / 9)
        const name = glyph ? (red ? '红' : '黑') + glyph : '空位'
        const description = name + '，' + (flipped ? blackFiles[file] : redFiles[file]) + '路，从己方底线起第' +
          (flipped ? rank + 1 : 10 - rank) + '行' + (target ? (glyph ? '，可吃' : '，可走') : '')
        const classes = ['xq-point', red ? 'red' : 'black',
          last?.from === index && 'origin', last?.to === index && 'last',
          danger && 'danger', selected === index && 'selected', target && 'target']
        return <button key={index} data-index={index} aria-label={description} aria-pressed={selected === index}
          className={classes.filter(Boolean).join(' ')} disabled={!enabled || (!own && !target)}
          style={{left: (70 + i%9 * 100) / 9.4 + '%', top: (120 + Math.floor(i / 9)*100) / 11.4 + '%'}}
          onClick={() => target ? send('move', {from: selected, to: index}) : select(selected === index ? null : index)}>
          {glyph && <span className="xq-piece">{glyph}</span>}
        </button>
      })}
    </div>
  </div>
}
