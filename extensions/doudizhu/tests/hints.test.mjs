import assert from 'node:assert/strict'
import test from 'node:test'
import { responses } from '../client/hints.js'

const ranks = '3456789TJQKA2XY' // X 小王，Y 大王
const rank = r => ranks.indexOf(r)

function check(hand,name,top,length,expected) {
  const counts = new Map()
  const ids = [...hand].map(r => {
    const suit = counts.get(r) ?? 0
    counts.set(r,suit + 1)
    return rank(r) * 4 + suit - (r === 'Y' ? 3 : 0)
  }).reverse()
  const options = responses(ids,{name,rank:rank(top),length})
  assert.deepEqual(options.map(option => {
    assert.equal(option.cards.length,new Set(option.cards).size)
    assert.ok(option.cards.every(id => ids.includes(id)))
    return option.name + ' ' + option.cards.map(id=>ranks[id < 52 ? id >> 2 : id - 39]).join('')
  }),expected)
}

test('严格大于上一手，同点数只选一手，按点数递增',()=>{
  check('4466788','对子','4',2,['对子 66','对子 88'])
  check('333555777','三张','4',3,['三张 555','三张 777'])
  check('AA2XY','单张','K',1,['单张 A','单张 2','单张 X','单张 Y','火箭 XY'])
  check('2233X','单张','X',1,[])
})

test('连续牌型保持长度，不连到 2 或王',()=>{
  check('89TJQKA2X','顺子','J',5,['顺子 89TJQ','顺子 9TJQK','顺子 TJQKA'])
  check('55667788','连对','7',6,['连对 667788'])
  check('QQQKKKAAA222','飞机','K',6,['飞机 KKKAAA'])
})

test('主牌和带牌分开，四带两对需要不同点数的对子',()=>{
  check('3555','三带一','4',4,['三带一 5553'])
  check('355566','三带二','4',5,['三带二 55566'])
  check('5555','三带一','4',4,['炸弹 5555'])
  check('335555','四带二','4',6,['四带二 555533','炸弹 5555'])
  check('33555577','四带两对','4',8,['四带两对 55553377','炸弹 5555'])
  check('55557777','四带两对','4',8,['炸弹 5555','炸弹 7777'])
})

test('飞机带单可用对子，飞机带对不能拆同一炸弹作两对',()=>{
  check('44555666','飞机带单','5',8,['飞机带单 55566644'])
  check('3355566677','飞机带对','5',10,['飞机带对 5556663377'])
  check('3333555666','飞机带对','5',10,['炸弹 3333'])
  check('555666777888','飞机带单','6',12,[])
  check('555666777888999T','飞机带单','6',16,['飞机带单 666777888999555T'])
  check('5556667778889999','飞机带单','6',16,['飞机带单 5556667778889999','炸弹 9999'])
  check('5556667778889','飞机带单','6',12,['飞机带单 555666777889','飞机带单 666777888559'])
})

test('炸弹和火箭排在普通跟牌之后，火箭无解',()=>{
  check('55557788XY','对子','6',2,['对子 77','对子 88','炸弹 5555','火箭 XY'])
  check('33335555XY','炸弹','4',4,['炸弹 5555','火箭 XY'])
  check('3333XY','火箭','Y',2,[])
})
