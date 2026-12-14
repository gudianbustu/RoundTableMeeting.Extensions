// 每个主牌点数只推荐一手，花色不影响大小。牌型和主牌最高点来自上一手的 Combination。
const patterns = {
  单张:[1], 对子:[2], 三张:[3], 三带一:[3,1], 三带二:[3,2],
  顺子:[1], 连对:[2], 飞机:[3], 飞机带单:[3,1], 飞机带对:[3,2],
  四带二:[4,1], 四带两对:[4,2],
}

function rankOf(card) {
  return card < 52 ? Math.floor(card / 4) : card - 39
}

function attachments(groups, low, high, size, count) {
  const rest = groups.filter((cards,r) => (r < low || r > high) && cards.length >= size)
  if (size === 2) return rest.slice(0,count / 2).flatMap(cards => cards.slice(0,2))

  // 相邻三张可能组成纯飞机，或让服务端认定更高的飞机主体。
  // 同点数带四张仍是合法的单牌组合，不能当成相邻三张排除。
  const higher = high < 11 ? groups[high + 1] : []
  const singles = rest.flatMap(group =>
    group === higher || (count === 3 && group === groups[low - 1]) ? group.slice(0,2) : group)
  if (singles.length < count && count >= 4 && higher.length === 4) {
    const other = singles.filter(id => rankOf(id) !== high + 1)
    return [...higher,...other.slice(0,count - 4)]
  }
  return singles.slice(0,count)
}

export function responses(hand, shape) {
  if (shape.name === '火箭') return []
  const groups = Array.from({length:15},() => [])
  for (const id of hand) groups[rankOf(id)].push(id)
  const options = []
  if (shape.name !== '炸弹') {
    const [copies,wing = 0] = patterns[shape.name]
    const width = copies === 4 ? 1 : shape.length / (copies + wing)
    const maxRank = width > 1 ? 11 : 14 // 连续牌型止于 A
    for (let high = shape.rank + 1; high <= maxRank; high++) {
      const low = high - width + 1
      const body = groups.slice(low,high + 1)
      if (body.some(group => group.length < copies)) continue
      const cards = body.flatMap(group => group.slice(0,copies))
      if (wing) cards.push(...attachments(groups,low,high,wing,shape.length - cards.length))
      if (cards.length === shape.length) options.push({name:shape.name,cards})
    }
  }
  for (const [rank,cards] of groups.entries()) {
    if (cards.length === 4 && (shape.name !== '炸弹' || rank > shape.rank)) options.push({name:'炸弹',cards})
  }
  if (groups[13].length && groups[14].length) options.push({name:'火箭',cards:[52,53]})
  return options
}
