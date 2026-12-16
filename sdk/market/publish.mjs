import assert from 'node:assert/strict'
import { isDeepStrictEqual } from 'node:util'
import { checkBaseline, compare, digest, platforms } from './plan.mjs'
import { verify } from './handoff.mjs'

// Keep the verified bytes private. Re-entry rechecks the store without trusting
// caller-supplied "verified" flags or rereading mutable files between uploads.
export function preparePublication(receipt, candidate, output) {
  const reviewed = structuredClone(receipt)
  const checked = verify(candidate, output, reviewed)
  return store => reconcile(store, reviewed, checked)
}

export async function publish(store, receipt, candidate, output) {
  return preparePublication(receipt, candidate, output)(store)
}

function formal(remote, repo, tag) {
  return remote?.repo === repo && remote.tag === tag &&
    remote.draft === false && remote.prerelease === false &&
    typeof remote.releaseId === 'string' && !!remote.releaseId &&
    typeof remote.revision === 'string' && !!remote.revision &&
    typeof remote.source === 'string' && !!remote.source
}

// Only independent, confirmed publication records can nominate an old release.
// A tag, release title, mutable description or author name is never sufficient.
export function eligible(record, receipt, plugins) {
  const { repo, ids, version } = receipt
  const old = record.version
  return record.repo === repo && ids.includes(record.id) &&
    typeof old === 'string' && /^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$/.test(old) &&
    record.tag === record.id + '-v' + old && !plugins.some(p => p.release === record.tag) &&
    compare(old, version) < 0
}

function identity(remote, id, version) {
  const { repo, releaseId, revision, source, tag } = remote
  const hashes = {}
  assert.equal(remote.assets.size, platforms.length, '附件不完整')
  for (const platform of platforms) {
    const name = [id, version, platform].join('-') + '.zip'
    hashes[name] = digest(remote.assets.get(name))
  }
  return { repo, id, version, releaseId, revision, source, tag, hashes }
}

async function reconcile(store, receipt, checked) {
  checkBaseline(receipt)
  const { repo, source, base, tag, ids, version, indexHash } = receipt
  const { releases, bytes } = checked
  const { plugins } = JSON.parse(bytes)
  assert(plugins.every(p => typeof p.release === 'string' && p.release), '目录引用不明确')
  return store.serial(repo, async () => {
    const current = async () => {
      const state = await store.snapshot(repo, source, [...ids])
      assert(state.sourceOnMainline === true && state.inputsChanged === false, '源码已过时')
      assert.equal(state.base, base, '基线已变化')
      assert.equal(state.tag, tag, '基线已变化')
      assert(state.head && (state.index.equals(bytes) || digest(state.index) === indexHash), '市场目录已变化')
      return state
    }
    const initial = await current()
    const done = initial.index.equals(bytes)
    if (!done) assert.equal(initial.head, receipt.indexSource, '候选目录提交已变化，须重新构建')
    const read = async release => {
      const remote = await store.read(repo, release.tag)
      if (!remote) return null
      assert(formal(remote, repo, release.tag) && remote.source === source, '正式发行身份不符')
      for (const [name, data] of remote.assets)
        assert(release.assets.get(name)?.equals(data), '同仓附件不一致 ' + name)
      return remote
    }
    for (const release of releases) {
      let remote = await read(release)
      if (!remote) {
        assert(!done, '已入市的 Release 不存在')
        await current()
        await store.create(repo, release.tag, source)
        remote = await read(release)
      }
      for (const [name, data] of release.assets) {
        if (remote.assets.has(name)) continue
        assert(!done, '已入市的附件缺失')
        await current()
        await store.upload(repo, release.tag, name, Buffer.from(data))
      }
    }
    const download = async () => {
      const records = []
      for (const [i, release] of releases.entries()) {
        const remote = await read(release)
        assert(remote, '正式发行缺失')
        records.push(identity(remote, ids[i], version))
      }
      assert.equal(new Set(records.map(r => r.releaseId)).size, records.length, '重复发行身份')
      return records
    }
    const latest = await download()
    const final = await current()
    assert(final.head === initial.head && final.index.equals(bytes) === done, '发布期间 master 已变化')
    const head = done ? final.head :
      await store.compareAndSwap(repo, final.head, indexHash, Buffer.from(bytes), { base, tag })
    const guard = { head, base, tag, indexHash: digest(bytes), latest }
    const confirm = async () => {
      const state = await current()
      assert(state.head === head && state.index.equals(bytes), '上架后目录回读不符')
      assert.deepEqual(await download(), latest, '上架后发行已变化')
    }
    await confirm()

    // Publication is confirmed. Cleanup failures must never cause republishing.
    const cleanup = { removed: [], failed: null }
    if (done) return { publication: 'unchanged', cleanup }
    let pending = null
    try {
      const records = await store.confirmManaged(repo, structuredClone(guard))
      assert(Array.isArray(records), '未取得托管记录')
      const seen = new Set(latest.map(r => r.releaseId))
      const candidates = []
      for (const record of records) {
        if (!eligible(record, receipt, plugins)) continue
        pending = record.tag
        const remote = await store.read(repo, record.tag)
        if (!formal(remote, repo, record.tag)) continue
        assert(!seen.has(remote.releaseId), '重复托管身份')
        seen.add(remote.releaseId)
        assert(isDeepStrictEqual(identity(remote, record.id, record.version), record), '旧版托管依据不符')
        candidates.push(structuredClone(record))
      }
      for (const record of candidates) {
        pending = record.tag
        await confirm()
        // The store must atomically fence the old object, journal, market and
        // current releases. Require proof covering the dedicated tag and all retained references.
        assert.equal(await store.removeManagedReleaseAndTagIfUnchanged(repo, record, structuredClone(guard)), true,
          '无法确认清理结果')
        cleanup.removed.push(pending)
        pending = null
      }
    } catch (error) {
      cleanup.failed = { tag: pending, message: String(error.message ?? error) }
    }
    return { publication: 'published', cleanup }
  })
}
