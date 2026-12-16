import test, { before, after } from 'node:test'
import assert from 'node:assert/strict'
import { execFileSync } from 'node:child_process'
import { mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs'
import { join } from 'node:path'
import { tmpdir } from 'node:os'
import { resumePublication } from './github.mjs'
import { catalog, digest, git, platforms, plan } from './plan.mjs'
import { buildCandidate, inventory, json, save } from './candidate.mjs'
import { offlineRestore } from './offline-fixture.mjs'
import { assemble, tool, stageCatalog } from './handoff.mjs'
import { eligible, preparePublication, publish } from './publish.mjs'

const repo = 'owner/market'
const ids = ['gomoku', 'moonharbor']
const version = '2.2.4'
const root = mkdtempSync(join(tmpdir(), 'market-retention-'))
const dir = join(root, 'candidate')
let run, untagged, original, signed
const sourceFile = join(root, 'input.json')
after(() => rmSync(root, { recursive: true, force: true }))

// Run every publication test through the real verifier. Reuse only the private
// immutable batch, never a caller-created substitute for an verified batch.
before(() => {
  const source = git('rev-parse', 'HEAD').trim()
  const receipt = buildCandidate({
    source, indexSource: source, ids, version, base: 'base', tag: 'v2.2',
    repo, indexHash: digest(git('show', source + ':' + catalog))
  }, dir, process.execArgv.includes('--conditions=offline') ? offlineRestore : undefined)
  // 在隔离目录使用完整存量目录，根文件只读。切换完成后测试仍用旧字段模拟首次交接。
  const current = readFileSync(join(import.meta.dirname, '../..', catalog))
  const legacy = JSON.parse(current)
  if (legacy.plugins.every(p => p.packages.every(pkg => pkg.publicKey && pkg.signature))) {
    signed = current
  } else {
    legacy.plugins = legacy.plugins.filter(p => ['gomoku', 'xiangqi', 'soup', 'doudizhu'].includes(p.id))
    for (const p of legacy.plugins) {
      p.version = '0.0.1'
      p.release = p.id + '-v0.0.1'
      for (const pkg of p.packages) Object.assign(pkg, { publicKey: 'fixture', signature: 'fixture' })
    }
    signed = Buffer.from(JSON.stringify(legacy))
  }
  assert.equal(JSON.parse(signed).plugins.length, 4)
  writeFileSync(sourceFile, signed)
  const cutover = join(root, 'initial')
  stageCatalog(sourceFile, cutover, digest(signed))
  original = readFileSync(join(cutover, catalog))
  writeFileSync(join(dir, catalog), original)
  receipt.indexHash = digest(original)
  function prepare() {
    save(join(dir, 'candidate.json'), receipt)
    const output = join(root, receipt.version)
    assemble(dir, output, receipt)
    return preparePublication(receipt, dir, output)
  }
  run = prepare()
  Object.assign(receipt, { tag: null, base: null, version: '0.0.3' })
  for (const id of ids) for (const platform of platforms) {
    const built = join(dir, id, platform)
    const path = join(built, 'extension.json')
    save(path, { ...json(path), version: receipt.version })
    receipt.files[id + '/' + platform] = inventory(built)
  }
  untagged = prepare()
})

function proof(remote, id, version) {
  const { repo, releaseId, revision, source, tag } = remote
  const hashes = Object.fromEntries([...remote.assets].map(([name, data]) => [name, digest(data)]))
  return { repo, releaseId, revision, source, tag, id, version, hashes }
}

function fixture() {
  let tail = Promise.resolve()
  let serial = 0
  const state = { sourceOnMainline: true, inputsChanged: false, base: 'base', tag: 'v2.2',
    index: Buffer.from(original), head: git('rev-parse', 'HEAD').trim() }
  const releases = new Map()
  const created = new Set()
  const journal = new Map()
  const tags = new Set(['v2.2'])
  function guardCurrent(owner, guard) {
    assert.equal(owner, repo)
    assert.equal(state.head, guard.head)
    assert.equal(state.tag, guard.tag)
    assert.equal(state.base, guard.base)
    assert(state.sourceOnMainline && !state.inputsChanged)
    assert.equal(digest(state.index), guard.indexHash)
    for (const latest of guard.latest) match(latest)
  }
  function match(record) {
    const remote = releases.get(record.tag)
    assert(remote && remote.repo === repo && remote.draft === false && remote.prerelease === false)
    assert.deepEqual(proof(remote, record.id, record.version), record)
  }
  return {
    state, releases, journal, tags, writes: 0, uploads: 0, deletes: 0,
    serial(owner, fn) {
      assert.equal(owner, repo)
      const next = tail.then(fn)
      tail = next.catch(() => {})
      return next
    },
    snapshot: () => ({ ...state }),
    read: (_, tag) => releases.get(tag),
    create(owner, tag, source) {
      assert(!tags.has(tag))
      tags.add(tag)
      const releaseId = String(++serial)
      created.add(releaseId)
      releases.set(tag, { repo: owner, tag, source, releaseId, revision: '1',
        draft: false, prerelease: false, assets: new Map() })
    },
    seed(id, old, managed = true) {
      const tag = id + '-v' + old
      this.create(repo, tag, 'old-' + tag)
      const remote = releases.get(tag)
      for (const platform of platforms)
        remote.assets.set([id, old, platform].join('-') + '.zip', Buffer.from('old-' + platform))
      if (managed) journal.set(remote.releaseId, proof(remote, id, old))
      else created.delete(remote.releaseId)
      return remote
    },
    upload(_, tag, name, data) {
      const assets = releases.get(tag).assets
      assert(!assets.has(name))
      assets.set(name, Buffer.from(data))
      this.uploads++
    },
    compareAndSwap(owner, head, hash, bytes, expected) {
      assert.deepEqual(expected, { base: state.base, tag: state.tag }, '基线已变化')
      assert.equal(owner, repo)
      assert.equal(head, state.head)
      assert.equal(hash, digest(state.index))
      state.index = bytes
      state.head = 'writeback-' + ++this.writes
      return state.head
    },
    confirmManaged(owner, guard) {
      guardCurrent(owner, guard)
      for (const latest of guard.latest)
        if (created.has(latest.releaseId)) journal.set(latest.releaseId, structuredClone(latest))
      return structuredClone([...journal.values()].filter(({ tag }) => {
        const remote = releases.get(tag)
        return remote?.repo === owner && remote.draft === false && remote.prerelease === false
      }))
    },
    removeManagedReleaseAndTagIfUnchanged(owner, record, guard) {
      guardCurrent(owner, guard)
      assert.deepEqual(journal.get(record.releaseId), record)
      match(record)
      assert(!JSON.parse(state.index).plugins.some(p => p.release === record.tag))
      assert.equal(record.tag, record.id + '-v' + record.version)
      assert(tags.delete(record.tag))
      releases.delete(record.tag)
      journal.delete(record.releaseId)
      this.deletes++
      return true
    }
  }
}

test('无发行候选时仅在独立目录转换，旧目录拒读、摘要冲突和损坏均不覆盖原件', () => {
  const input = sourceFile
  const output = join(root, 'cutover')
  assert.throws(() => execFileSync('dotnet', [tool, 'verify-index', input], { stdio: 'pipe' }))
  assert.throws(() => stageCatalog(input, output, 'stale'), /摘要/)
  stageCatalog(input, output, digest(signed))
  const next = join(output, catalog)
  execFileSync('dotnet', [tool, 'verify-index', next])
  const expected = JSON.parse(signed)
  for (const p of expected.plugins) for (const pkg of p.packages) {
    delete pkg.signature
    delete pkg.publicKey
  }
  assert.deepEqual(json(next), expected)
  assert.throws(() => stageCatalog(input, output, digest(signed)), /EEXIST/)
  const broken = join(root, 'broken.json')
  expected.plugins[0].packages[0].sha256 = 'bad'
  save(broken, expected)
  assert.throws(() => stageCatalog(broken, join(root, 'invalid'), digest(readFileSync(broken))))
  assert.deepEqual(readFileSync(input), signed)
})

test('四款存量目录隔离切换，保留旁项，失败不写回，重入回读', async () => {
  const rootIndex = join(import.meta.dirname, '../..', catalog)
  const rootHash = digest(readFileSync(rootIndex))
  const legacy = JSON.parse(signed)
  assert(legacy.plugins.every(p => p.packages.every(pkg => pkg.publicKey && pkg.signature)))
  const failed = fixture()
  failed.upload = async () => { throw Error('模拟上传失败') }
  await assert.rejects(run(failed), /模拟上传失败/)
  assert.deepEqual(failed.state.index, original)
  const store = fixture()
  await run(store)
  const updated = JSON.parse(store.state.index)
  assert.equal(updated.plugins.length, 5)
  for (const p of legacy.plugins.filter(p => !ids.includes(p.id))) {
    for (const pkg of p.packages) { delete pkg.publicKey; delete pkg.signature }
    assert.deepEqual(updated.plugins.find(item => item.id === p.id), p)
  }
  assert.equal((await run(store)).publication, 'unchanged')
  const readback = join(root, 'readback')
  const { mkdirSync, copyFileSync } = await import('node:fs')
  mkdirSync(readback)
  writeFileSync(join(readback, catalog), store.state.index)
  for (const id of ids) {
    for (const pkg of updated.plugins.find(p => p.id === id).packages)
      copyFileSync(join(root, version, pkg.asset), join(readback, pkg.asset))
    execFileSync('dotnet', [tool, 'verify', readback, id])
  }
  assert.equal(digest(readFileSync(rootIndex)), rootHash)
})

test('发布入口跨调用复核冻结候选，部分上传只补缺，目录响应丢失后只读', async () => {
  const store = fixture()
  const source = store.state.head
  const parent = '1'.repeat(40)
  const initial = '2'.repeat(40)
  const written = '3'.repeat(40)
  Object.assign(store.state, { base: null, tag: null })
  const event = { ref: 'refs/heads/master', after: source, before: parent, repository: { id: 42, full_name: repo } }
  const env = { GITHUB_SHA: source, GITHUB_REPOSITORY: repo, GITHUB_REPOSITORY_ID: '42', ARTIFACT_ID: '123',
    INDEX_SOURCE: source, CANDIDATE_HASH: digest(readFileSync(join(dir, 'candidate.json'))) }
  const read = (cmd, ...args) => {
    if (cmd === 'rev-list') return [...(store.writes ? [written] : []), source, parent, initial].join('\n')
    if (cmd === 'rev-parse') return args[0] === 'HEAD' ? source : 'false'
    if (cmd === 'tag' || cmd === 'cat-file') return ''
    if (cmd === 'diff') return args[3] === source ? '' : 'extensions/gomoku/build.ps1\0extensions/moonharbor/build.mjs\0'
    if (cmd === 'show' && args[0] === source + ':' + catalog) return original.toString()
    if (cmd === 'show' && args[0] === written + ':' + catalog) return store.state.index.toString()
    if (cmd === 'show') return JSON.stringify({ id: args[0].split('/')[1] })
    assert.fail(cmd)
  }
  let attempt = 0
  const resume = (overrides = {}) => resumePublication(event, { ...env, ...overrides }, dir,
    join(root, 'restart-' + ++attempt), read, () => store)
  await assert.rejects(resume({ ARTIFACT_ID: '' }), /制品 ID/)
  await assert.rejects(resume({ CANDIDATE_HASH: 'other' }), /批次/)
  await assert.rejects(resume({ INDEX_SOURCE: initial }), /主线/)
  const upload = store.upload
  store.upload = function (...args) {
    upload.apply(this, args)
    if (this.uploads === 2) throw Error('上传中断')
  }
  await assert.rejects(resume(), /上传中断/)
  const swap = store.compareAndSwap
  store.compareAndSwap = function (...args) {
    swap.apply(this, args)
    this.state.head = written
    throw Error('目录响应丢失')
  }
  await assert.rejects(resume(), /目录响应丢失/)
  assert.equal(store.uploads, 4)
  assert.equal(store.writes, 1)
  // 全新构建依据最新目录已无候选。单独重跑发布必须复核原事件范围。
  assert.equal(plan(event, source, repo, read), null)
  for (const method of ['upload', 'create', 'compareAndSwap', 'confirmManaged', 'removeManagedReleaseAndTagIfUnchanged'])
    store[method] = () => assert.fail(method)
  const seen = new Set()
  store.read = (_, tag) => { seen.add(tag); return store.releases.get(tag) }
  assert.equal((await resume()).publication, 'unchanged')
  assert.deepEqual([...seen], ids.map(id => id + '-v0.0.3'))
  const assets = store.releases.get('moonharbor-v0.0.3').assets
  const [name, bytes] = [...assets][0]
  assets.delete(name)
  await assert.rejects(resume(), /附件缺失/)
  assets.set(name, Buffer.from('changed'))
  await assert.rejects(resume(), /附件不一致/)
  assets.set(name, bytes)
  store.state.index = original
  await assert.rejects(resume(), /目录提交已变化/)
  assert.equal(store.deletes, 0)
})

test('无基线发行及最后条件写入窗口，真实基线使旧候选失效', async () => {
  const store = fixture()
  await assert.rejects(untagged(store), /基线已变化/)
  assert.equal(store.releases.size, 0)
  Object.assign(store.state, { base: null, tag: null })
  assert.equal((await untagged(store)).publication, 'published')
  const race = fixture()
  Object.assign(race.state, { base: null, tag: null })
  const swap = race.compareAndSwap
  race.compareAndSwap = function (...args) {
    Object.assign(this.state, { base: 'head', tag: 'v1.0' })
    return swap.apply(this, args)
  }
  await assert.rejects(untagged(race), /基线已变化/)
  assert.equal(race.writes, 0)
})

test('并发重复交接只发布一次，仅清理同仓目标插件已托管的较低正式版本，仅移除旧版专用标签', async () => {
  const store = fixture()
  const lower = [store.seed('gomoku', '2.2.1'), store.seed('gomoku', '2.2.3'), store.seed('moonharbor', '1.9.10')]
  const keep = [store.seed('soup', '1.0.0'), store.seed('gomoku-extra', '1.0.0'),
    store.seed('gomoku', '2.2.10'), store.seed('gomoku', '2.2.2', false),
    store.seed('gomoku', '1.0.0-beta'), store.seed('gomoku', '01.0.0')]
  for (const [i, extra] of [{ draft: true }, { prerelease: true }, { repo: 'other/repo' },
    { draft: undefined }, { prerelease: undefined }].entries())
    keep.push(Object.assign(store.seed('moonharbor', '1.0.' + i), extra))
  const [first, repeat] = await Promise.all([run(store), run(store)])
  assert.equal(first.publication, 'published')
  assert.deepEqual(first.cleanup, { removed: lower.map(r => r.tag), failed: null })
  assert.deepEqual(repeat, { publication: 'unchanged', cleanup: { removed: [], failed: null } })
  assert.equal(store.writes, 1)
  assert.equal(store.uploads, 4)
  for (const item of lower) assert(!store.tags.has(item.tag))
  for (const item of keep) assert(store.tags.has(item.tag))
  assert(store.tags.has('v2.2'))
  for (const item of keep) assert(store.releases.has(item.tag))
  for (const id of ids) assert(store.releases.has(id + '-v' + version))
})

test('上传响应丢失仅补缺项，目录写入响应丢失重入后只读回查', async () => {
  const store = fixture()
  store.seed('gomoku', '1.0.0')
  const upload = store.upload
  store.upload = function (...args) {
    upload.apply(this, args)
    if (this.uploads === 3) throw Error('断开')
  }
  await assert.rejects(run(store), /断开/)
  assert.equal(store.writes, 0)
  assert.equal(store.deletes, 0)
  const swap = store.compareAndSwap
  store.compareAndSwap = function (...args) {
    swap.apply(this, args)
    throw Error('写回响应丢失')
  }
  await assert.rejects(run(store), /响应丢失/)
  assert.equal(store.deletes, 0)
  assert.equal((await run(store)).publication, 'unchanged')
  assert.equal(store.deletes, 0)
  assert.equal(store.uploads, 4)
  assert.equal(store.writes, 1)
})

test('无候选、远端附件不符、基线或源码过时均不写回、不清理', async () => {
  const missing = fixture()
  await assert.rejects(publish(missing, {}, dir, undefined))
  assert.equal(missing.releases.size, 0)
  for (const fail of [
    remote => { remote.assets.set('win', Buffer.from('bad')) },
    remote => { remote.repo = 'other' },
    remote => { remote.source = 'wrong' },
    remote => { remote.draft = true },
    remote => { remote.prerelease = true },
    (_, state) => { state.tag = 'v3.0' },
    (_, state) => { state.inputsChanged = true },
    (_, state) => { state.index = Buffer.from('new') },
    (_, state) => { state.head = 'moved' }
  ]) {
    const store = fixture()
    store.seed('gomoku', '1.0.0')
    const upload = store.upload
    store.upload = function (...args) {
      upload.apply(this, args)
      if (this.uploads === 4) fail(this.releases.get(args[1]), this.state)
    }
    await assert.rejects(run(store))
    assert.equal(store.writes, 0)
    assert.equal(store.deletes, 0)
  }
})

test('写入后必须回读精确目录、提交及整批新版实际附件，失败不清理', async () => {
  for (const mutate of [
    (state) => { state.index = original },
    (state) => { state.head = 'advanced' },
    (_, remote) => { remote.assets.clear() },
    (_, remote) => { remote.assets.set([...remote.assets.keys()][0], Buffer.from('wrong')) },
    (_, remote) => { remote.releaseId = 'replaced' }
  ]) {
    const store = fixture()
    const old = store.seed('gomoku', '0.0.2')
    const swap = store.compareAndSwap
    store.compareAndSwap = function (...args) {
      const result = swap.apply(this, args)
      mutate(this.state, this.releases.get('moonharbor-v' + version))
      return result
    }
    await assert.rejects(run(store))
    assert.equal(store.writes, 1)
    assert(store.releases.has(old.tag))
    assert.equal(store.deletes, 0)
  }
})

test('清理部分失败或响应丢失单列，重入不继续删除', async () => {
  for (const lost of [false, true]) {
    const store = fixture()
    const old = ['1.0.0', '1.0.1', '1.0.2'].map(v => store.seed('gomoku', v))
    const remove = store.removeManagedReleaseAndTagIfUnchanged
    store.removeManagedReleaseAndTagIfUnchanged = function (...args) {
      if (this.deletes === 1) {
        if (lost) remove.apply(this, args)
        throw Error('清理中断')
      }
      return remove.apply(this, args)
    }
    const first = await run(store)
    assert.equal(first.publication, 'published')
    assert.deepEqual(first.cleanup.removed, [old[0].tag])
    assert.deepEqual(first.cleanup.failed, { tag: old[1].tag, message: '清理中断' })
    store.removeManagedReleaseAndTagIfUnchanged = remove
    const retry = await run(store)
    assert.equal(retry.publication, 'unchanged')
    assert.deepEqual(retry.cleanup, { removed: [], failed: null })
    assert.equal(store.deletes, lost ? 2 : 1)
    assert.equal(store.writes, 1)
    assert.equal(store.uploads, 4)
    assert(old.slice(lost ? 2 : 1).every(item => store.tags.has(item.tag)))
  }
})

test('托管凭据不符或最终条件操作发生并发变化时保留旧版', async () => {
  for (const mutate of [
    (store, old) => { store.journal.delete(old.releaseId) },
    (store, old) => { old.releaseId = 'replacement' },
    (store, old) => { old.revision = '2' },
    (store, old) => { old.draft = true },
    (store, old) => { old.assets.clear() },
    store => { store.state.index = original },
    store => { store.state.head = 'advanced' },
    store => { store.state.tag = 'v3.0' },
    store => { store.releases.get('moonharbor-v' + version).assets.clear() }
  ]) {
    const store = fixture()
    const old = store.seed('gomoku', '0.0.2')
    const remove = store.removeManagedReleaseAndTagIfUnchanged
    store.removeManagedReleaseAndTagIfUnchanged = function (...args) {
      mutate(this, old)
      return remove.apply(this, args)
    }
    const result = await run(store)
    assert.equal(result.publication, 'published')
    assert.equal(result.cleanup.failed.tag, old.tag)
    assert.equal(store.deletes, 0)
    assert(store.releases.has(old.tag))
  }
  const stale = fixture()
  const item = stale.seed('gomoku', '0.0.2')
  item.source = 'other'
  assert.match((await run(stale)).cleanup.failed.message, /托管依据不符/)
  assert.equal(stale.deletes, 0)
})

test('旧缓存和回退快照不保护已无当前引用的托管发行', async () => {
  const store = fixture()
  const old = store.seed('gomoku', '1.0.0')
  const snapshot = structuredClone(old)
  const result = await run(store)
  assert.deepEqual(result.cleanup, { removed: [snapshot.tag], failed: null })
  assert(!store.tags.has(old.tag) && !store.releases.has(old.tag))
})

test('即使其他插件引用了目标旧版也禁止清理，不接受错误仓库、同版或较高版本', () => {
  const receipt = { repo, ids, version }
  const record = { repo, id: 'gomoku', tag: 'gomoku-v0.0.1', version: '0.0.1' }
  const plugins = [{ id: 'gomoku', release: 'gomoku-v2.2.4' }]
  assert(eligible(record, receipt, plugins))
  assert(!eligible(record, receipt, [...plugins, { id: 'other', release: record.tag }]))
  assert(!eligible({ ...record, repo: 'other/market' }, receipt, plugins))
  for (const v of [version, '2.2.10', '2.3.0', '10.0.0'])
    assert(!eligible({ ...record, version: v, tag: 'gomoku-v' + v }, receipt, []))
})
