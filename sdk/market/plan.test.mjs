import assert from 'node:assert/strict'
import test from 'node:test'
import { affected, games, official, plan, resolveVersion, select } from './plan.mjs'

const chain = ['head', 'merge', 'two', 'one', 'base', 'old']
const tags = [['v2.2', 'base'], ['v1.9', 'old'], ['gomoku-v8.0.0', 'side'], ['v2.3.0', 'side'], ['v02.2', 'side']]
const info = resolveVersion(chain, tags, 'head')

test('离线事件夹具同时覆盖轻量和附注标签，按重跑时目录核对', () => {
  const sha = 'a'.repeat(40)
  const latest = 'b'.repeat(40)
  const read = (cmd, ...args) => {
    if (cmd === 'rev-list') return latest + '\n' + sha
    if (cmd === 'tag') return 'v2.2\ngomoku-v2.2.0'
    if (cmd === 'rev-parse') {
      if (args[0] === '--is-shallow-repository') return 'false'
      if (args[0] === 'HEAD') return sha
      assert.match(args[1], /\^\{commit\}$/)
      return sha
    }
    if (cmd === 'diff' || cmd === 'cat-file') return ''
    if (cmd === 'show' && args[0] === latest + ':roundtable-market.json') return '{"plugins":[]}'
    if (cmd === 'show') return JSON.stringify({ id: args[0].split('/')[1] })
    assert.fail(cmd)
  }
  for (const after of [sha, 'c'.repeat(40)]) {
    const result = plan({ ref: 'refs/tags/v2.2', created: true, after }, sha, 'test/repo', read)
    assert.equal(result.indexSource, latest)
    assert.equal(result.source, sha)
    assert.equal(result.version, '2.2.0')
    assert.deepEqual(result.ids, official)
  }
  assert.equal(plan({ ref: 'refs/tags/gomoku-v2.2.0' }, sha, 'test/repo', assert.fail), null)
  assert.throws(() => plan({ ref: 'refs/heads/master' }, sha, 'test/repo', () => 'true'))
})

test('基线补丁零，合并仅一次，忽略发行标签及非严格格式', () => {
  assert.equal(resolveVersion(chain, tags, 'base', 'v2.2').version, '2.2.0')
  assert.equal(info.version, '2.2.4')
  assert.throws(() => resolveVersion(chain, [], 'head', 'v2.2'), /不匹配/)
  assert.throws(() => resolveVersion(chain, tags, 'side'), /第一父链/)
  for (const entry of [['v3.0', 'base'], ['v3.0', 'side'], ['v1.0', 'head']])
    assert.throws(() => resolveVersion(chain, [...tags, entry], 'head'))
  assert.throws(() => resolveVersion(chain, tags, 'head', 'v2.2'))
})

test('无标签从根提交一开始计数，事件之后的提交不计，出现更新的真实基线拒绝旧事件', () => {
  const ignored = tags.slice(2)
  assert.deepEqual(resolveVersion(chain, ignored, 'old'),
    { source: 'old', base: null, tag: null, version: '0.0.1' })
  assert.equal(resolveVersion(chain, [], 'one').version, '0.0.3')
  assert.equal(resolveVersion(chain, [], 'merge').version, '0.0.5')
  assert.throws(() => resolveVersion(chain, [['v1.0', 'merge']], 'one'), /过时/)
  assert.throws(() => resolveVersion(chain, [['v1.0', 'side']], 'head'), /第一父链/)
  assert.equal(resolveVersion(chain, [['v0.0', 'base']], 'base').version, '0.0.0')
})

test('无标签补发从 0.0.1 对应的根开始，未发行项从空树开始，文档和目录只计数', () => {
  const event = resolveVersion(chain, [], 'one')
  const index = { plugins: [{ id: 'soup', version: '0.0.1' }, { id: 'xiangqi', version: '0.0.2' }] }
  const diff = (from, to) => {
    assert.equal(to, 'one')
    if (from === 'old') return ['extensions/soup/client/x']
    if (from === 'base') return ['README.md']
    assert.equal(from, null)
    return ['extensions/moonharbor/client/x']
  }
  assert.deepEqual(select(event, chain, index, ['extensions/gomoku/build.ps1'], diff, false),
    ['gomoku', 'soup', 'moonharbor'])
  assert.deepEqual(select(event, chain, index, ['README.md', 'roundtable-market.json'], assert.fail, false), [])
  index.plugins[0].version = '0.0.4'
  assert.throws(() => select(event, chain, index, ['extensions/soup/x'], diff, false), /超前/)
})

test('创建 master 用事件树而非零对象，拒绝伪造首推与非主线 before', () => {
  const [latest, sha, root, zero] = ['a', 'b', 'c', '0'].map(x => x.repeat(40))
  const event = { ref: 'refs/heads/master', after: sha, before: zero, created: true }
  const read = (cmd, ...args) => {
    assert(!args.includes(zero))
    if (cmd === 'rev-parse') return args[0] === 'HEAD' ? sha : 'false'
    if (cmd === 'rev-list') return [latest, sha, root].join('\n')
    if (cmd === 'tag') return 'gomoku-v0.0.1'
    if (cmd === 'ls-tree') {
      assert.equal(args.at(-1), sha)
      return 'extensions/gomoku/extension.json\0README.md\0'
    }
    if (cmd === 'show') return args[0].startsWith(latest) ? '{"plugins":[]}' : '{"id":"gomoku"}'
    if (cmd === 'cat-file' || cmd === 'diff') return ''
    assert.fail(cmd)
  }
  const run = changes => plan({ ...event, ...changes }, sha, 'test/repo', read)
  const result = run({})
  assert.equal(result.version, '0.0.2')
  assert.equal(result.indexSource, latest)
  assert.deepEqual(result.ids, ['gomoku'])
  assert.throws(() => run({ created: false }), /非快进/)
  assert.throws(() => run({ created: false, before: 'd'.repeat(40) }), /非快进/)
  assert.throws(() => run({ before: root }), /非快进/)
})

test('正式集合、依赖传播、空推送与未发行草稿', () => {
  const noop = ['roundtable-market.json', 'docs/x.png', 'extensions/soup/README.md', 'extensions/blindreview/build.mjs']
  assert.equal(affected(noop).size, 0)
  for (const path of ['vendor/kit.tgz', 'build-client.mjs', 'pnpm-lock.yaml', 'package.json'])
    assert.deepEqual([...affected([path])], games)
  assert.deepEqual([...affected(['extensions/moonharbor/sdk/a'])], ['moonharbor'])
  const empty = { plugins: [] }
  assert.deepEqual(select(info, chain, empty, noop, assert.fail, false), [])
  assert.deepEqual(select(info, chain, empty, [], assert.fail, true), official)
})

test('跨次补发，以各插件已发提交为起点，拒绝倒退', () => {
  const index = { plugins: [{ id: 'soup', version: '2.2.1' }, { id: 'gomoku', version: '2.2.4' }] }
  const diff = from => from === 'one' ? ['extensions/soup/server/a.cs'] : []
  const paths = ['extensions/moonharbor/build.mjs']
  assert.deepEqual(select(info, chain, index, paths, diff, false), ['soup', 'moonharbor'])
  index.plugins[0].version = '2.2.10'
  assert.throws(() => select(info, chain, index, paths, diff, false), /超前/)
})
