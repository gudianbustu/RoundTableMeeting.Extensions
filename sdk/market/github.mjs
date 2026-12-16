import assert from 'node:assert/strict'
import { execFileSync } from 'node:child_process'
import { join } from 'node:path'
import { readFileSync, writeFileSync } from 'node:fs'
import { catalog, digest, git, plan, resolveVersion, affected, compare, platforms } from './plan.mjs'
import { json } from './candidate.mjs'
import { assemble } from './handoff.mjs'
import { publish, eligible, identity as identityOf } from './publish.mjs'

const api = 'https://api.github.com'
const encode = encodeURIComponent
const lines = text => text.trim().split('\n').filter(Boolean)

// Only a verified, single-parent catalog write on master can attest to a prior publication.
const bot = actor => actor?.id === 41898282 && actor.login === 'github-actions[bot]' && actor.type === 'Bot'
const headline = 'docs: 更新插件市场目录'
const oid = /^[0-9a-f]{40}$/
const positive = id => Number.isSafeInteger(id) && id > 0

function historyEntries(read, sha) {
  const { plugins } = JSON.parse(read('show', sha + ':' + catalog))
  const entries = new Map(plugins.map(item => [item.id, item]))
  assert.equal(entries.size, plugins.length, '目录历史存在重复插件')
  return entries
}

function historicalHashes(item) {
  assert.equal(item.packages.length, platforms.length)
  const hashes = {}
  for (const platform of platforms) {
    const name = [item.id, item.version, platform].join('-') + '.zip'
    const pkg = item.packages.find(pkg => pkg.platform === platform)
    assert.equal(pkg?.asset, name)
    assert.match(pkg.sha256, /^[0-9a-f]{64}$/)
    hashes[name] = pkg.sha256
  }
  return hashes
}

function baselines(read) {
  return lines(read('tag', '--list')).sort().filter(t => /^v\d+\.\d+$/.test(t))
    .map(t => [t, read('rev-parse', '--verify', 'refs/tags/' + t + '^{commit}').trim()])
}

async function* publishedHistory(receipt, head, requestCommit, read) {
  const chain = lines(read('rev-list', '--first-parent', head))
  assert.equal(chain[0], head)
  assert.equal(chain[1], receipt.indexSource)
  const tags = baselines(read)
  const current = [...historyEntries(read, head).values()]
  const writes = lines(read('log', '--first-parent', '--format=%H', receipt.indexSource, '--', catalog))
  for (const sha of writes) {
    assert.match(sha, oid)
    const pos = chain.indexOf(sha)
    assert(pos > 0)
    if (read('show', '-s', '--format=%s', sha).trim() !== headline) continue
    const commit = await requestCommit(sha)
    if (!bot(commit.author) || commit.commit.verification?.verified !== true ||
        commit.commit.message !== headline || commit.parents.length !== 1 ||
        commit.files.length !== 1 || commit.files[0].filename !== catalog ||
        commit.files[0].status !== 'modified') continue
    const parent = chain[pos + 1]
    assert.equal(commit.sha, sha)
    assert.equal(commit.parents[0].sha, parent)
    const before = historyEntries(read, parent)
    const after = historyEntries(read, sha)
    for (const id of receipt.ids) {
      const item = after.get(id)
      if (!item || (before.has(id) && compare(item.version, before.get(id).version) <= 0)) continue
      const tag = item.release
      if (!eligible({ repo: receipt.repo, id, tag, version: item.version }, receipt, current)) continue
      // Resolve the historical version without counting newer baselines.
      yield { item, date: Date.parse(commit.commit.committer.date), original: chain.slice(pos + 1), tags }
    }
  }
}


// Downloads can change counters between reads. Compare immutable identity and revision fields.
function releaseProof(release) {
  const { id, name, tag_name, target_commitish, body, draft, prerelease, updated_at, published_at } = release
  assert(bot(release.author))
  assert.equal(release.immutable, false, '不可变发行或状态不明')
  const assets = release.assets.map(({ id, name, size, digest, state, updated_at, uploader }) => {
    assert(bot(uploader))
    return { id, name, size, digest, state, updated_at }
  }).sort((a, b) => a.id - b.id)
  return { id, name, tag_name, target_commitish, body, draft, prerelease, updated_at, published_at, assets }
}

// Only the final step receives GH_TOKEN. Never execute files from the artifact.
export function githubStore(receipt, repositoryId, request, refresh, readHistory = git) {
  const { repo, source } = receipt
  const path = '/repos/' + repo
  const releases = path + '/releases'
  const checkRepo = async owner => {
    assert.equal(owner, repo)
    const identity = await request(path)
    assert.equal(String(identity.id), repositoryId)
    assert.equal(identity.full_name, repo)
    assert.equal(identity.default_branch, 'master')
    return identity
  }
  const managed = new Map()
  const marker = (tag, target = source) => 'RoundTable market ' + repositoryId + ' ' + tag + ' ' + target
  const byTag = tag => request(releases + '/tags/' + encode(tag), null, true)
  // The tag endpoint hides drafts. Use the write token's full list before each destructive step.
  const checkList = async (record, expected) => {
    const seen = new Set()
    let matched = false
    for (let page = 1; ; page++) {
      const items = await request(releases + '?per_page=100&page=' + page)
      assert(Array.isArray(items) && items.length <= 100, '发行列表分页异常')
      for (const item of items) {
        assert(positive(item.id) && typeof item.tag_name === 'string' && !seen.has(item.id),
          '发行列表分页重复或身份不明')
        seen.add(item.id)
        if (item.tag_name !== record.tag && String(item.id) !== record.releaseId) continue
        assert(expected && !matched && String(item.id) === record.releaseId, '同名发行或草稿冲突')
        assert.deepEqual(releaseProof(item), expected, '发行列表与托管证据不符')
        matched = true
      }
      if (items.length < 100) break
    }
    assert.equal(matched, !!expected, '发行列表未确认目标')
  }
  const checkTag = async record => {
    const target = await ref(record.tag)
    assert.equal(target?.ref, 'refs/tags/' + record.tag)
    assert.equal(target.object.type, 'commit')
    assert.equal(target.object.sha, record.source)
  }
  const ref = tag => request(path + '/git/ref/tags/' + encode(tag), null, true)
  const find = async tag => {
    const release = await byTag(tag)
    const expected = managed.get(tag)?.record.source ?? source
    if (!release) return null
    assert(bot(release.author) && positive(release.id))
    assert.equal(release.target_commitish, expected)
    assert.equal(release.name, tag)
    assert.equal(release.body, marker(tag, expected))
    assert.equal(release.tag_name, tag)
    assert(!release.draft && !release.prerelease)
    await checkTag({ tag, source: expected })
    return release
  }
  return {
    async serial(owner, action) {
      await checkRepo(owner)
      return action()
    },
    async snapshot(owner) {
      await checkRepo(owner)
      return refresh()
    },
    async read(owner, tag) {
      await checkRepo(owner)
      const release = await find(tag)
      if (!release) return null
      const assets = new Map()
      for (const file of release.assets) {
        assert(file.state === 'uploaded' && !assets.has(file.name))
        const bytes = await request(releases + '/assets/' + file.id, null, false, true)
        assert.equal(bytes.length, file.size)
        assets.set(file.name, bytes)
      }
      return { repo, tag, source: managed.get(tag)?.record.source ?? source, assets, releaseId: String(release.id), revision: release.updated_at,
        draft: release.draft, prerelease: release.prerelease }
    },
    async create(owner, tag, target) {
      await checkRepo(owner)
      assert.equal(target, source)
      assert.equal(await ref(tag), null, '同名标签已存在')
      await request(releases, { tag_name: tag, target_commitish: source, name: tag, body: marker(tag),
        draft: false, prerelease: false, make_latest: 'false' })
    },
    async upload(owner, tag, name, bytes) {
      await checkRepo(owner)
      const release = await find(tag)
      assert(release && !release.assets.some(a => a.name === name))
      await request(releases + '/' + release.id + '/assets?name=' + encode(name), bytes)
    },
    async compareAndSwap(owner, head, hash, bytes, expected) {
      const now = await this.snapshot(owner)
      assert.equal(now.head, head)
      assert.equal(digest(now.index), hash)
      assert.deepEqual({ base: now.base, tag: now.tag }, expected)
      assert(now.sourceOnMainline && !now.inputsChanged)
      const query = 'mutation($input:CreateCommitOnBranchInput!){createCommitOnBranch(input:$input){commit{oid}}}'
      const input = { branch: { repositoryNameWithOwner: owner, branchName: 'master' },
        expectedHeadOid: head, message: { headline },
        fileChanges: { additions: [{ path: catalog, contents: bytes.toString('base64') }] } }
      const result = await request('/graphql', { query, variables: { input } })
      assert(!result.errors, '目录条件提交失败')
      return result.data.createCommitOnBranch.commit.oid
    },
    async confirmManaged(owner, guard) {
      await checkRepo(owner)
      assert.equal(repo, 'gudianbustu/RoundTableMeeting.Extensions')
      assert.equal(repositoryId, '1495963388')
      assert.equal(digest(readHistory('show', guard.head + ':' + catalog)), guard.indexHash)
      managed.clear()
      const history = publishedHistory(receipt, guard.head, sha => request(path + '/commits/' + sha), readHistory)
      for await (const { item, date, original, tags } of history) {
        const tag = item.release
        const release = await byTag(tag)
        if (release?.immutable === true) continue
        if (!release || !bot(release.author) || release.draft !== false || release.prerelease !== false) continue
        const target = release.target_commitish
        if (!oid.test(target) || release.body !== marker(tag, target) || release.name !== tag) continue
        assert.equal(release.tag_name, tag)
        assert(positive(release.id) && Date.parse(release.published_at) <= date &&
          Date.parse(release.updated_at) <= date, '发行晚于托管记录或身份不明')
        assert(original.includes(target), '发行源码不在目录回写之前的主线')
        const prior = original.slice(original.indexOf(target))
        assert.equal(resolveVersion(prior, tags.filter(([, t]) => prior.includes(t)), target).version,
          item.version, '发行版本与主线不符')
        const hashes = historicalHashes(item)
        assert.equal(release.assets.length, platforms.length)
        assert.equal(new Set(release.assets.map(a => a.id)).size, platforms.length)
        const names = new Set()
        for (const asset of release.assets) {
          assert(positive(asset.id) && bot(asset.uploader) && asset.state === 'uploaded' &&
            Date.parse(asset.updated_at) <= date && Object.hasOwn(hashes, asset.name) &&
            !names.has(asset.name) && asset.digest === 'sha256:' + hashes[asset.name], '旧附件身份或摘要不符')
          names.add(asset.name)
        }
        const record = { repo, id: item.id, version: item.version, tag, source: target, hashes,
          releaseId: String(release.id), revision: release.updated_at }
        assert(!managed.has(tag), '托管记录不唯一')
        await checkTag(record)
        managed.set(tag, { record, tags, release: releaseProof(release), guard: structuredClone(guard) })
      }
      return [...managed.values()].map(({ record }) => structuredClone(record))
    },
    async removeManagedReleaseAndTagIfUnchanged(owner, record, guard, confirm) {
      const proof = managed.get(record.tag)
      assert(proof, '没有本批托管证据')
      assert.deepEqual(record, proof.record)
      assert.deepEqual(guard, proof.guard)
      const endpoint = releases + '/' + record.releaseId
      const checkCurrent = async () => {
        await confirm()
        const now = await this.snapshot(owner)
        assert(now.head === guard.head && digest(now.index) === guard.indexHash &&
          now.base === guard.base && now.tag === guard.tag && now.sourceOnMainline && !now.inputsChanged,
        '清理期间目录或基线已变化')
        assert.deepEqual(baselines(readHistory), proof.tags, '历史基线已变化')
        assert(eligible(record, receipt, JSON.parse(now.index).plugins))
        await checkTag(record)
        const identity = await checkRepo(owner)
        assert.equal(identity.permissions?.push, true, '无法确认可读取草稿的仓库写权限')
        assert(identity.node_id)
        return identity.node_id
      }
      const checkRefs = async () => {
        const master = await request(path + '/git/ref/heads/master')
        assert.equal(master.ref, 'refs/heads/master')
        assert.equal(master.object.type, 'commit')
        assert.equal(master.object.sha, guard.head, '分页期间主线已变化')
        await checkTag(record)
      }
      const absent = async () => {
        assert.equal(await request(endpoint, null, true), null, '旧发行仍存在')
        assert.equal(await byTag(record.tag), null, '同名发行已重建')
      }
      await checkCurrent()
      const remote = await this.read(owner, record.tag)
      assert.deepEqual(remote && identityOf(remote, record.id, record.version), record, '旧发行内容已变')
      assert.deepEqual(releaseProof(await request(endpoint)), proof.release, '旧发行修订或附件已变')
      await checkCurrent()
      await checkList(record, proof.release)
      await checkRefs()
      assert.deepEqual(releaseProof(await byTag(record.tag)), proof.release, '同名发行已变')
      assert.deepEqual(releaseProof(await request(endpoint)), proof.release, '删除前发行已变')
      managed.delete(record.tag)
      await request(endpoint, null, false, false, 'DELETE')
      await absent()
      const nodeId = await checkCurrent()
      await checkList(record, null)
      await checkRefs()
      await absent()
      const query = 'mutation($input:UpdateRefsInput!){updateRefs(input:$input){clientMutationId}}'
      const input = { repositoryId: nodeId, refUpdates: [{ name: 'refs/tags/' + record.tag,
        beforeOid: record.source, afterOid: '0'.repeat(40) }] }
      const result = await request('/graphql', { query, variables: { input } })
      assert(!result.errors && result.data?.updateRefs, '专用标签条件删除失败')
      await checkRepo(owner)
      await absent()
      assert.equal(await ref(record.tag), null, '标签删除回读不符')
      await confirm()
      return true
    }
  }
}

async function request(path, body, optional = false, binary = false, method = body ? 'POST' : 'GET') {
  if (method === 'DELETE') {
    assert(!body && !optional && !binary)
    assert.match(path, /^\/repos\/gudianbustu\/RoundTableMeeting\.Extensions\/releases\/[1-9]\d*$/)
  }
  assert(path.startsWith('/repos/') || path === '/graphql')
  const upload = Buffer.isBuffer(body)
  const headers = { Accept: binary ? 'application/octet-stream' : 'application/vnd.github+json',
    Authorization: 'Bearer ' + process.env.GH_TOKEN }
  if (body) headers['Content-Type'] = upload ? 'application/zip' : 'application/json'
  let response = await fetch((upload ? 'https://uploads.github.com' : api) + path,
    { method, headers, body: body ? upload ? body : JSON.stringify(body) : undefined,
      redirect: 'manual' })
  if (optional && response.status === 404) return null
  if (binary && response.status === 302) {
    const asset = new URL(response.headers.get('location'))
    assert.equal(asset.origin, 'https://release-assets.githubusercontent.com')
    assert(asset.pathname.startsWith('/github-production-release-asset/' + process.env.GITHUB_REPOSITORY_ID + '/'))
    response = await fetch(asset, { redirect: 'error' })
  }
  assert(response.ok, 'GitHub HTTP ' + response.status)
  if (method === 'DELETE') {
    assert.equal(response.status, 204)
    return null
  }
  if (path.startsWith('/repos/') && path.includes('/releases?per_page=')) {
    const items = await response.json()
    if (response.headers.get('link')?.includes('rel="next"'))
      assert.equal(items.length, 100, '发行分页未完整返回')
    return items
  }
  return binary ? Buffer.from(await response.arrayBuffer()) : response.json()
}

function synchronize() {
  execFileSync('git', ['fetch', '--no-recurse-submodules', '--prune', '--prune-tags', 'origin',
    'refs/heads/master:refs/remotes/origin/master', 'refs/tags/*:refs/tags/*'], { stdio: 'inherit' })
}

function snapshot(receipt) {
  synchronize()
  const chain = lines(git('rev-list', '--first-parent', 'refs/remotes/origin/master'))
  const tags = baselines(git)
  const { base, tag, version } = resolveVersion(chain, tags, receipt.source)
  assert.equal(version, receipt.version)
  const head = chain[0]
  const later = affected(git('diff', '--no-renames', '--name-only', '-z', receipt.source, head, '--').split('\0'))
  return { base, tag, head, sourceOnMainline: true, inputsChanged: receipt.ids.some(id => later.has(id)),
    index: execFileSync('git', ['show', head + ':' + catalog], { maxBuffer: Infinity }) }
}

// Freeze tools and catalog at a trusted master commit before running any plugin code.
export function checkPush(event, env) {
  assert.equal(env.GITHUB_ACTIONS, 'true')
  assert.equal(env.GITHUB_EVENT_NAME, 'push')
  assert.equal(env.GITHUB_REPOSITORY, 'gudianbustu/RoundTableMeeting.Extensions')
  assert.equal(env.GITHUB_REPOSITORY_ID, '1495963388')
  assert.equal(event.repository.full_name, env.GITHUB_REPOSITORY)
  assert.equal(String(event.repository.id), env.GITHUB_REPOSITORY_ID)
  assert.equal(event.repository.default_branch, 'master')
  assert.equal(event.ref, env.GITHUB_REF)
  assert.equal(event.deleted, false)
  assert.equal(event.forced, false)
  assert.match(event.after, /^[a-f0-9]{40}$/)
  assert(event.ref === 'refs/heads/master' ||
    (event.created === true && /^refs\/tags\/v(0|[1-9]\d*)\.(0|[1-9]\d*)$/.test(event.ref)))
}

// The gate pins the catalog. The candidate job supplies the receipt digest.
// Recompute the scope against that commit even after our own catalog write advanced master.
export function reviewCandidate(event, env, dir, output, read = git) {
  assert.match(env.ARTIFACT_ID ?? '', /^[1-9][0-9]*$/, '候选制品 ID 缺失')
  assert.match(env.INDEX_SOURCE ?? '', /^[a-f0-9]{40}$/, '候选目录提交缺失')
  assert.equal(String(event.repository.id), env.GITHUB_REPOSITORY_ID)
  assert.equal(event.repository.full_name, env.GITHUB_REPOSITORY)
  const raw = readFileSync(join(dir, 'candidate.json'))
  assert.equal(digest(raw), env.CANDIDATE_HASH, '候选批次不匹配')
  const approved = plan(event, env.GITHUB_SHA, env.GITHUB_REPOSITORY, read, env.INDEX_SOURCE, env.INDEX_SOURCE)
  assert(approved, '事件和冻结目录未产生候选')
  const { files, ...candidate } = JSON.parse(raw)
  assert.deepEqual(candidate, approved)
  const receipt = { ...approved, files }
  assemble(dir, output, receipt)
  return receipt
}

export async function resumePublication(event, env, dir, output, read = git,
  open = receipt => githubStore(receipt, env.GITHUB_REPOSITORY_ID, request, () => snapshot(receipt))) {
  const receipt = reviewCandidate(event, env, dir, output, read)
  return publish(open(receipt), receipt, dir, output)
}

if (import.meta.main) {
  const env = process.env
  const event = json(env.GITHUB_EVENT_PATH)
  checkPush(event, env)
  const mode = process.argv[2]
  if (mode === 'gate') {
    const head = git('rev-parse', 'HEAD').trim()
    assert.equal(head, git('rev-parse', 'refs/remotes/origin/master').trim())
    const info = plan(event, env.GITHUB_SHA, env.GITHUB_REPOSITORY, git, head, head)
    if (info) writeFileSync(env.GITHUB_OUTPUT, 'ready=true\nindex_source=' + head + '\n', { flag: 'a' })
  } else {
    const dir = join(env.RUNNER_TEMP, 'market-candidate')
    const output = join(env.RUNNER_TEMP, 'market-pack')
    if (mode === 'review') reviewCandidate(event, env, dir, output)
    else {
      assert(mode === 'publish' && env.GH_TOKEN)
      synchronize()
      const result = await resumePublication(event, env, dir, output)
      console.log(result)
      if (result.cleanup.failed) process.exitCode = 1
    }
  }
}
