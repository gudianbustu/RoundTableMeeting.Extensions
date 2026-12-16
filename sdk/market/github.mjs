import assert from 'node:assert/strict'
import { execFileSync } from 'node:child_process'
import { join } from 'node:path'
import { readFileSync, writeFileSync } from 'node:fs'
import { catalog, digest, git, plan, resolveVersion, affected } from './plan.mjs'
import { json } from './candidate.mjs'
import { assemble } from './handoff.mjs'
import { publish } from './publish.mjs'

const api = 'https://api.github.com'
const encode = encodeURIComponent
const lines = text => text.trim().split('\n').filter(Boolean)

// Only the final step receives GH_TOKEN. Never execute files from the artifact.
export function githubStore(receipt, repositoryId, request, refresh) {
  const { repo, source } = receipt
  const path = '/repos/' + repo
  const releases = path + '/releases'
  const checkRepo = async owner => {
    assert.equal(owner, repo)
    const identity = await request(path)
    assert.equal(String(identity.id), repositoryId)
    assert.equal(identity.full_name, repo)
    assert.equal(identity.default_branch, 'master')
  }
  const marker = tag => 'RoundTable market ' + repositoryId + ' ' + tag + ' ' + source
  const ref = tag => request(path + '/git/ref/tags/' + encode(tag), null, true)
  const find = async tag => {
    const release = await request(releases + '/tags/' + encode(tag), null, true)
    if (!release) return null
    assert.equal(release.author.login, 'github-actions[bot]')
    assert.equal(release.body, marker(tag))
    assert.equal(release.tag_name, tag)
    assert(!release.draft && !release.prerelease)
    const target = await ref(tag)
    assert.equal(target.object.type, 'commit')
    assert.equal(target.object.sha, source)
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
      return { repo, tag, source, assets, releaseId: String(release.id), revision: release.updated_at,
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
        expectedHeadOid: head, message: { headline: 'docs: 更新插件市场目录' },
        fileChanges: { additions: [{ path: catalog, contents: bytes.toString('base64') }] } }
      const result = await request('/graphql', { query, variables: { input } })
      assert(!result.errors, '目录条件提交失败')
      return result.data.createCommitOnBranch.commit.oid
    },
    async confirmManaged() {
      // GitHub does not fence external caches, rollback snapshots and both deletion APIs together.
      console.warn('无法证明跨系统引用已解除，保留旧发行及标签。')
      return []
    }
  }
}

async function request(path, body, optional = false, binary = false) {
  assert(path.startsWith('/repos/') || path === '/graphql')
  const upload = Buffer.isBuffer(body)
  const headers = { Accept: binary ? 'application/octet-stream' : 'application/vnd.github+json',
    Authorization: 'Bearer ' + process.env.GH_TOKEN }
  if (body) headers['Content-Type'] = upload ? 'application/zip' : 'application/json'
  let response = await fetch((upload ? 'https://uploads.github.com' : api) + path,
    { method: body ? 'POST' : 'GET', headers, body: body ? upload ? body : JSON.stringify(body) : undefined,
      redirect: 'manual' })
  if (optional && response.status === 404) return null
  if (binary && response.status === 302) {
    const asset = new URL(response.headers.get('location'))
    assert.equal(asset.origin, 'https://release-assets.githubusercontent.com')
    assert(asset.pathname.startsWith('/github-production-release-asset/' + process.env.GITHUB_REPOSITORY_ID + '/'))
    response = await fetch(asset, { redirect: 'error' })
  }
  assert(response.ok, 'GitHub HTTP ' + response.status)
  return binary ? Buffer.from(await response.arrayBuffer()) : response.json()
}

function synchronize() {
  execFileSync('git', ['fetch', '--no-recurse-submodules', '--prune', '--prune-tags', 'origin',
    'refs/heads/master:refs/remotes/origin/master', 'refs/tags/*:refs/tags/*'], { stdio: 'inherit' })
}

function snapshot(receipt) {
  synchronize()
  const chain = lines(git('rev-list', '--first-parent', 'refs/remotes/origin/master'))
  const tags = lines(git('tag', '--list')).filter(t => /^v\d+\.\d+$/.test(t))
    .map(t => [t, git('rev-parse', '--verify', 'refs/tags/' + t + '^{commit}').trim()])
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
      console.log(await resumePublication(event, env, dir, output))
    }
  }
}
