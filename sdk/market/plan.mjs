import assert from 'node:assert/strict'
import { execFileSync } from 'node:child_process'
import { createHash } from 'node:crypto'

export const catalog = 'roundtable-market.json'
export const platforms = ['win-x64', 'linux-x64']
export const games = ['gomoku', 'xiangqi', 'soup', 'doudizhu']
export const official = [...games, 'moonharbor']
export const digest = bytes => createHash('sha256').update(bytes).digest('hex')
const baseline = /^v(0|[1-9]\d*)\.(0|[1-9]\d*)$/
const version = /^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$/

export function compare(a, b) {
  assert(version.test(a) && version.test(b), '版本格式错误')
  const right = b.split('.').map(BigInt)
  for (const [i, x] of a.split('.').map(BigInt).entries())
    if (x !== right[i]) return x < right[i] ? -1 : 1
  return 0
}

// chain is newest first, including master. Tags have already been peeled to commits.
export function resolveVersion(chain, tags, source, pushed) {
  const start = chain.indexOf(source)
  assert(start >= 0, '事件提交不在 master 第一父链')
  const byCommit = new Map()
  for (const [name, sha] of tags) {
    if (!baseline.test(name)) continue
    assert(chain.includes(sha), '基线不在 master 第一父链 ' + name)
    assert(!byCommit.has(sha), '同一提交存在多个基线')
    byCommit.set(sha, name)
  }
  let result, previous
  for (const [i, sha] of chain.entries()) {
    const tag = byCommit.get(sha)
    if (!tag) continue
    const zero = tag.slice(1) + '.0'
    if (previous) assert(compare(previous, zero) > 0, '基线倒退')
    previous = zero
    assert(i >= start, '事件基线已过时')
    result ??= { source, base: sha, tag, version: tag.slice(1) + '.' + (i - start) }
  }
  result ??= { source, base: null, tag: null, version: '0.0.' + (chain.length - start) }
  if (pushed) assert(pushed === result.tag && source === result.base, '推送的标签不匹配')
  return result
}

export function checkBaseline({ tag, base, version: value }) {
  assert.match(value, version)
  if (tag === null) {
    assert(base === null && /^0\.0\.[1-9]\d*$/.test(value), '无基线标识或版本不匹配')
  } else {
    assert(typeof base === 'string' && base && baseline.test(tag) &&
      value.startsWith(tag.slice(1) + '.'), '基线标识或版本不匹配')
  }
}

export function affected(paths) {
  const ids = new Set()
  for (const path of paths) {
    if (/^(docs\/|.*\/docs\/)|\.md$/i.test(path)) continue
    const id = path.split('/')[1]
    if (path.startsWith('extensions/') && official.includes(id)) ids.add(id)
    if (/^(build-client\.mjs|package\.json|pnpm-lock\.yaml|vendor\/.*)$/.test(path))
      games.forEach(game => ids.add(game))
    if (/^(global\.json|Directory\.Build\.(props|targets)|Directory\.Packages\.props|nuget\.config)$/i.test(path))
      official.forEach(game => ids.add(game))
  }
  return ids
}

export function select(info, chain, index, eventPaths, diff, full) {
  if (!full && !affected(eventPaths).size) return []
  const plugins = new Map(index.plugins.map(p => [p.id, p]))
  assert.equal(plugins.size, index.plugins.length, '重复目录 ID')
  // Without a tag, patch zero denotes the empty tree before the root.
  const start = info.tag === null ? chain.length : chain.indexOf(info.base)
  const series = info.version.slice(0, info.version.lastIndexOf('.') + 1)
  return official.filter(id => {
    const old = plugins.get(id)
    let from = info.base
    if (old) {
      const order = compare(info.version, old.version)
      assert(order >= 0, '目录版本超前 ' + id)
      if (!order) return false
      // A catalog entry is the durable per-plugin cursor. Never assume the last push succeeded.
      if (old.version.startsWith(series)) {
        const patch = Number(old.version.split('.')[2])
        from = info.tag === null && patch === 0 ? null : chain[start - patch]
      }
    }
    return full || affected(eventPaths).has(id) || affected(diff(from, info.source)).has(id)
  })
}

export const git = (...args) => execFileSync('git', args, { encoding: 'utf8', maxBuffer: Infinity })
const lines = output => output.trimEnd().split('\n').filter(Boolean)
export function plan(event, sha, repo, read = git, frozenIndex, checkout = sha) {
  let initialTree
  const changed = (a, b) => {
    if (a === null)
      return initialTree ??= read('ls-tree', '-r', '--name-only', '-z', sha).split('\0').filter(Boolean)
    return read('diff', '--no-renames', '--name-only', '-z', a, b, '--').split('\0').filter(Boolean)
  }
  assert(!event.deleted && !event.forced && /^[a-f0-9]{40}$/.test(sha), '删除或改写历史')
  const pushed = event.ref.startsWith('refs/tags/') ? event.ref.slice(10) : null
  if (pushed !== null && !baseline.test(pushed)) return null
  assert(pushed ? event.created : event.ref === 'refs/heads/master')
  assert.equal(read('rev-parse', '--is-shallow-repository').trim(), 'false')
  assert.equal(read('rev-parse', 'HEAD').trim(), checkout, '检出的提交与主线计划不一致')
  const chain = lines(read('rev-list', '--first-parent', 'refs/remotes/origin/master'))
  const peel = ref => read('rev-parse', '--verify', ref + '^{commit}').trim()
  const tags = lines(read('tag', '--list')).filter(t => baseline.test(t)).map(t => [t, peel('refs/tags/' + t)])
  if (pushed) assert.equal(peel(event.after), sha)
  else assert.equal(event.after, sha)
  const info = resolveVersion(chain, tags, sha, pushed)
  // A retry may observe a newer catalog even when its source SHA is unchanged.
  const indexSource = frozenIndex ?? chain[0]
  assert(chain.includes(indexSource) && chain.indexOf(indexSource) <= chain.indexOf(sha), '候选目录不在事件后的主线')
  assert(checkout === sha || checkout === indexSource, '工具必须来自冻结主线')
  const before = read('show', indexSource + ':' + catalog)
  const first = event.created === true && /^0{40}$/.test(event.before)
  if (!pushed && !first)
    assert(!event.created && chain.indexOf(event.before) > chain.indexOf(sha), '非快进主线')
  const paths = pushed ? [] : changed(first ? null : event.before, sha)
  const ids = select(info, chain, JSON.parse(before), paths, changed, !!pushed)
  if (!ids.length) return null
  const later = affected(changed(sha, chain[0]))
  assert(!ids.some(id => later.has(id)), '后续提交已更新目标插件')
  for (const id of ids) {
    const dir = sha + ':extensions/' + id + '/'
    assert.equal(JSON.parse(read('show', dir + 'extension.json')).id, id)
    read('cat-file', '-e', dir + (id === 'moonharbor' ? 'build.mjs' : 'build.ps1'))
  }
  return { ...info, ids, repo, indexSource, indexHash: digest(before) }
}
