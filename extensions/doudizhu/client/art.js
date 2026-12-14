// 牌面和席位插画随场景一起打包，避免不同设备的花色字体改变牌面。
const ink = {
  spade: '<path d="M12 1C9 6 2 8 2 14a5.2 5.2 0 0 0 9 3.5C10.5 20 9 21.6 7 23h10c-2-1.4-3.5-3-4-5.5a5.2 5.2 0 0 0 9-3.5C22 8 15 6 12 1Z"/>',
  heart: '<path d="M12 22C8 17.5 1 13 1 7.5 1 1.8 8-1 12 5c4-6 11-3.2 11 2.5C23 13 16 17.5 12 22Z"/>',
  diamond: '<path d="M12 0 21 12 12 24 3 12Z"/>',
  club: '<path d="M12 1a5.3 5.3 0 0 0-3.2 9.5 5.3 5.3 0 1 0 2.3 6.3c-.3 2.8-1.6 4.5-4 6.2h9.8c-2.4-1.7-3.7-3.4-4-6.2a5.3 5.3 0 1 0 2.3-6.3A5.3 5.3 0 0 0 12 1Z"/>',
  joker: '<path d="m2 7 5 3 5-7 5 7 5-3-4 10H6zm4 12h12v2H6z"/><circle cx="12" cy="2" r="1.6"/><circle cx="2" cy="6" r="1.6"/><circle cx="22" cy="6" r="1.6"/>',
  star: '<path d="M12 0Q13 11 23 12 13 13 12 24 11 13 1 12 11 11 12 0Z"/>',
  chat: '<path d="M4 21l1-5A9 9 0 0 1 2.5 10C2.5 5.7 6.7 2.5 12 2.5S21.5 6 21.5 11c0 5.6-6 10-13 8Z M8 9h8m-8 4h5"/>',
  eye: '<path d="M1.5 12Q12-4 22.5 12 12 28 1.5 12Z"/><circle cx="12" cy="12" r="3"/>',
  chair: '<path d="M5 13V6q0-3 3-3h8q3 0 3 3v7M3 13h18v4H3zM6 17l-1 4m13-4 1 4"/>',
  cards: '<path d="M10 4h10v16H10zM7 6 2 8l4 12 1-.4m8-10 1.5 2-1.5 2-1.5-2z"/>',
  down: '<path d="m6 9 6 6 6-6"/>',
  arrow: '<path d="M3 12h17m-6-6 6 6-6 6"/>',
}
const filled = new Set(['spade','heart','club','diamond','joker','star'])
const ns = 'http://www.w3.org/2000/svg'
function drawing(size, markup) {
  const svg = document.createElementNS(ns, 'svg')
  svg.setAttribute('aria-hidden','true')
  svg.setAttribute('viewBox','0 0 ' + size + ' ' + size)
  svg.innerHTML = markup
  return svg
}

export function icon(name) {
  const svg = drawing(24, ink[name])
  svg.setAttribute('class','ddz-icon')
  svg.setAttribute('fill',filled.has(name) ? 'currentColor' : 'none')
  if (!filled.has(name)) {
    svg.setAttribute('stroke','currentColor')
    svg.setAttribute('stroke-width','1.8')
    svg.setAttribute('stroke-linejoin','round')
    svg.setAttribute('stroke-linecap','round')
  }
  return svg
}

// 没有房间头像时按身份使用本地插画。
export function portrait(landlord, index) {
  const coat = landlord ? '#b2412b' : ['#33797b','#426697','#477853'][index]
  const hat = landlord ? `
    <circle cx="50" cy="9" r="6" fill="#e8a83f"/>
    <path d="M15 47Q15 12 50 12T85 47" fill="#432d29"/>
    <path d="M24 38Q25 18 46 14L42 37M76 38Q75 18 54 14L58 37" fill="#cb4731"/>
    <rect x="11" y="34" width="78" height="13" rx="5" fill="#682d24"/>
    <circle cx="50" cy="40" r="8" fill="#f4bf4f"/><circle cx="50" cy="40" r="4.4" fill="#32816a"/>` : `
    <path d="M17 51Q9 21 36 19L32 9q16 2 23 8L62 9q0 4-1 8 25 1 23 33l-11 1-6-14q-28 14-40 4l-3 10Z" fill="#302a2c"/>
    <path d="M15 45Q24 25 73 30L87 44Q40 34 15 51Z" fill="${coat}"/>
    <path d="M75 33Q88 22 95 28L83 38 96 51Q83 52 77 41Z" fill="${coat}"/>`
  const smile = landlord ? `
    <path d="M50 66Q37 62 30 73q13 1 20-4 7 5 20 4-7-11-20-7M42 78h16q0 9-8 12-8-3-8-12" fill="#482922"/>`
    : '<path d="M42 68q8 7 16 0" stroke="#702f28" stroke-width="3" fill="none" stroke-linecap="round"/>'
  return drawing(100,`<circle cx="50" cy="50" r="50" fill="${landlord ? '#ffc264' : '#ffe1a6'}"/>
    <path d="M10 101Q13 78 50 78T90 101" fill="${coat}"/><path d="m33 83 17 16 17-16" fill="#fff0ce"/>
    <g fill="#f1a371"><circle cx="20" cy="57" r="8"/><circle cx="80" cy="57" r="8"/></g>
    <rect x="21" y="25" width="58" height="59" rx="26" fill="#ffca8c"/>
    ${hat}
    <path d="M30 53l10-3m20 0 10 3" fill="none" stroke="#4d2c24" stroke-width="3.6" stroke-linecap="round"/>
    <path d="M36 57v4m28-4v4" stroke="#332427" stroke-width="5" stroke-linecap="round"/>
    <g fill="#f4966f"><ellipse cx="30" cy="66" rx="6" ry="3.5"/><ellipse cx="70" cy="66" rx="6" ry="3.5"/></g>${smile}`)
}
