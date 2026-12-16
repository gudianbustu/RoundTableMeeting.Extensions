import test from 'node:test'
import { readFileSync } from 'node:fs'

import assert from 'node:assert/strict'
import { checkPush, githubStore } from './github.mjs'
import { digest, plan } from './plan.mjs'

test('只有主线门禁、冻结候选及独立核验全部成功后才允许正式发布', () => {
  const workflow = name => readFileSync(new URL('../../.github/workflows/' + name + '.yml', import.meta.url), 'utf8').replaceAll('\r', '')
  const yaml = workflow('market-candidate')
  const manual = workflow('publish-market')
  const actions = {
    'checkout': '3d3c42e5aac5ba805825da76410c181273ba90b1',
    'setup-node': '8fccf151e3ba8038c300f83b40c8fd1e94f9c5ce',
    'setup-dotnet': '0f4a354dd5547a28c70b7853dbd95d5b67886e73',
    'upload-artifact': 'cf430e030ddbb5b0abf93d22962f4752f3646cd9',
    'download-artifact': '9000827ccba6bdab643e8b6fd33ac0654aef8333'
  }
  for (const file of [yaml, manual]) {
    assert.match(file, /permissions:\n  contents: read/)
    assert.doesNotMatch(file, /REPLACE_WITH|false &&|secrets\.|actions\/cache|persist-credentials: true/)
    assert.match(file, /repository_id == '1495963388'/)
    assert.match(file, /repository == 'gudianbustu\/RoundTableMeeting\.Extensions'/)
    for (const [, name, ref] of file.matchAll(/uses: actions\/([^@]+)@(\S+)/g)) assert.equal(ref, actions[name])
    for (const checkout of file.split('uses: actions/checkout@').slice(1)) {
      const step = checkout.split('\n      - ')[0]
      assert.match(step, /persist-credentials: false/)
      if (step.includes('repository: gudianbustu/RoundTableMeeting'))
        assert.match(step, /ref: 678b4316e2cfadd228bb8b5a40168fc1f15025f1/)
    }
  }
  assert.doesNotMatch(manual, /contents: write|GH_TOKEN|github.token/)
  assert.match(manual, /workflow_dispatch.*refs\/heads\/master/)
  const [readOnly, writer] = yaml.split('\n  publish:')
  assert.doesNotMatch(readOnly, /contents: write|GH_TOKEN|github.token/)
  assert.match(readOnly, /branches: \[master\]/)
  assert.match(readOnly, /tags: \['v\*\.\*'\]/)
  assert.match(readOnly, /node sdk\/market\/github.mjs gate/)
  assert.match(readOnly, /artifact_id: .*steps\.upload\.outputs\.artifact-id/)
  assert.match(readOnly, /node sdk\/market\/github.mjs review/)
  assert.match(writer, /needs: \[gate, candidate, review\]/)
  assert.match(writer, /github.event_name == 'push'.*repository_id == '1495963388'.*needs.review.result == 'success'/)
  assert.equal(writer.match(/contents: write/g)?.length, 1)
  assert.equal(writer.match(/github\.token/g)?.length, 1)
  assert.match(writer, /GH_TOKEN: .*github\.token.*\n        run: node sdk\/market\/github\.mjs publish\s*$/)
  for (const stage of [readOnly.split('\n  review:')[1], writer]) {
    assert.match(stage, /artifact-ids: .*needs\.candidate\.outputs\.artifact_id/)
    assert.match(stage, /CANDIDATE_HASH: .*needs\.candidate\.outputs\.receipt_hash/)
    assert.match(stage, /ref: .*needs\.gate\.outputs\.index_source/)
    assert.match(stage, /package-manager-cache: false/)
    assert.doesNotMatch(stage, /run_attempt|github.sha|pnpm|build\.ps1|candidate\.mjs/)
  }
})

test('拒绝异仓、非主线、非法基线、删除、强推及非 push 事件', () => {
  const repository = { full_name: 'gudianbustu/RoundTableMeeting.Extensions', id: 1495963388, default_branch: 'master' }
  const event = { ref: 'refs/heads/master', after: source, repository, deleted: false, forced: false }
  const check = (change = {}, context = {}) => checkPush({ ...event, ...change }, {
    GITHUB_ACTIONS: 'true', GITHUB_EVENT_NAME: 'push', GITHUB_REF: change.ref ?? event.ref,
    GITHUB_REPOSITORY: repository.full_name, GITHUB_REPOSITORY_ID: String(repository.id), ...context })
  check()
  check({ created: true, ref: 'refs/tags/v2.2' })
  for (const ref of ['refs/heads/dev', 'refs/tags/v02.2', 'refs/tags/v2.2.0', 'refs/tags/v1.2-rc'])
    assert.throws(() => check({ ref, created: true }))
  for (const change of [{ forced: true }, { deleted: true }, { ref: 'refs/tags/v1.0' },
    { repository: { ...repository, id: 42 } }, { repository: { ...repository, default_branch: 'other' } }])
    assert.throws(() => check(change))
  for (const context of [{ GITHUB_EVENT_NAME: 'pull_request' }, { GITHUB_REPOSITORY_ID: '42' },
    { GITHUB_REPOSITORY: 'fork/repo' }, { GITHUB_REF: 'refs/heads/other' }])
    assert.throws(() => check({}, context))
})

test('冻结主线工具不执行事件代码，目录及工作流单独推送无候选', () => {
  const head = 'b'.repeat(40), parent = 'c'.repeat(40)
  const event = { before: parent, after: source, ref: 'refs/heads/master' }
  const run = chain => plan(event, source, repo, (cmd, ...args) => {
    if (cmd === 'rev-parse') return args[0] === 'HEAD' ? head : 'false'
    if (cmd === 'rev-list') return chain.join('\n')
    if (cmd === 'tag') return ''
    if (cmd === 'show') return '{"plugins":[]}'
    if (cmd === 'diff') return 'roundtable-market.json\0.github/workflows/market-candidate.yml\0sdk/market/github.mjs\0README.md\0'
    assert.fail(cmd)
  }, head, head)
  assert.equal(run([head, source, parent]), null)
  assert.throws(() => run([head, parent]), /第一父链/)
})

const repo = 'example/market'
const source = 'a'.repeat(40)
const tag = 'gomoku-v2.2.4'
const receipt = { repo, source }
const state = { sourceOnMainline: true, inputsChanged: false, head: source, index: Buffer.from('old'),
  tag: 'v2.2', base: 'base' }

test('模拟 GitHub 仓库身份、附件回读和带预期 HEAD 的目录提交', async () => {
  let release, bytes, written
  const store = githubStore(receipt, '42', async (url, body, optional, binary) => {
    if (url === '/repos/' + repo) return { id: 42, full_name: repo, default_branch: 'master' }
    if (url.endsWith('/git/ref/tags/' + tag)) return release ? { ref: 'refs/tags/' + tag, object: { sha: source, type: 'commit' } } : null
    if (url.endsWith('/releases/tags/' + tag)) return release
    if (url.endsWith('/releases')) {
      assert.equal(body.target_commitish, source)
      release = { ...body, id: 13, author: { login: 'github-actions[bot]', id: 41898282, type: 'Bot' }, updated_at: 'rev', assets: [] }
      return release
    }
    if (url.endsWith('/releases/13/assets?name=sample.zip')) {
      bytes = Buffer.from(body)
      release.assets.push({ state: 'uploaded', name: 'sample.zip', id: 17, size: bytes.length })
      return {}
    }
    if (url.endsWith('/releases/assets/17')) {
      assert(binary)
      return bytes
    }
    assert.equal(url, '/graphql')
    const input = body.variables.input
    assert.equal(input.expectedHeadOid, source)
    const [file] = input.fileChanges.additions
    assert.equal(file.path, 'roundtable-market.json')
    written = Buffer.from(file.contents, 'base64')
    return { data: { createCommitOnBranch: { commit: { oid: 'next' } } } }
  }, () => state)
  await store.create(repo, tag, source)
  await store.upload(repo, tag, 'sample.zip', Buffer.from('sample'))
  assert.equal((await store.read(repo, tag)).assets.get('sample.zip').toString(), 'sample')
  await assert.rejects(store.create(repo, tag, source))
  await assert.rejects(store.compareAndSwap(repo, 'stale', digest(state.index), Buffer.from('new'), state))
  const changed = await store.compareAndSwap(repo, source, digest(state.index), Buffer.from('new'),
    { base: state.base, tag: state.tag })
  assert.equal(changed, 'next')
  assert.equal(written.toString(), 'new')
  release.author.login = 'manual'
  await assert.rejects(store.read(repo, tag))
  await assert.rejects(store.confirmManaged(repo, {}))
})

test('同名仓库 ID 变化拒绝写入', async () => {
  const store = githubStore(receipt, '42', async () => ({ id: 43, full_name: repo, default_branch: 'master' }))
  await assert.rejects(store.create(repo, tag, source))
})


// Exercise the production store with an in-memory Git history and HTTP transport.
function cleanupFixture(extra = []) {
  const repo = 'gudianbustu/RoundTableMeeting.Extensions'
  const path = '/repos/' + repo
  const repository = { id: 1495963388, node_id: 'repo-node', permissions: { push: true }, full_name: repo, default_branch: 'master' }
  const actor = { id: 41898282, login: 'github-actions[bot]', type: 'Bot' }
  const [head, indexSource, write, old, root] = [...'dcbae'].map(c => c.repeat(40))
  const version = '0.0.2', tag = 'gomoku-v' + version
  const receipt = { repo, source: indexSource, indexSource, version: '0.0.4', ids: ['gomoku'] }
  const message = 'docs: 更新插件市场目录'
  const date = '2026-01-01T10:00:00Z'
  const commit = { sha: write, parents: [{ sha: old }], author: { ...actor },
    commit: { message, verification: { verified: true }, committer: { date } },
    files: [{ filename: 'roundtable-market.json', status: 'modified' }] }
  const bytes = [Buffer.from('win'), Buffer.from('linux')]
  const packages = ['win-x64', 'linux-x64'].map((platform, i) =>
    ({ platform, asset: 'gomoku-' + version + '-' + platform + '.zip', sha256: digest(bytes[i]) }))
  const item = { id: 'gomoku', version, release: tag, packages }
  const current = JSON.stringify({ plugins: [{ id: 'gomoku', version: '0.0.4', release: 'gomoku-v0.0.4' }, ...extra] })
  const read = (cmd, ...args) => {
    if (cmd === 'rev-list') return [head, indexSource, write, old, root].join('\n')
    if (cmd === 'tag') return f.baseline ?? ''
    if (cmd === 'rev-parse') return root
    if (cmd === 'log') return write
    assert.equal(cmd, 'show')
    if (args[0] === '-s') return message
    const sha = args[0].split(':')[0]
    if (sha === head) return current
    assert([write, old].includes(sha))
    return JSON.stringify({ plugins: sha === write ? [item] : [] })
  }
  const state = { head, base: null, tag: null, index: Buffer.from(current), inputsChanged: false, sourceOnMainline: true }
  const guard = { head, base: null, tag: null, indexHash: digest(current), latest: [] }
  const f = { repository, commit, state, item, bytes, writes: [], checks: 0,
    ref: { ref: 'refs/tags/' + tag, object: { sha: old, type: 'commit' } },
    release: { id: 321, immutable: false, name: tag, tag_name: tag, target_commitish: old, updated_at: date, published_at: date,
      author: { ...actor }, body: 'RoundTable market 1495963388 ' + tag + ' ' + old, draft: false, prerelease: false,
      assets: packages.map((p, i) => ({ id: i + 1, name: p.asset, size: bytes[i].length, state: 'uploaded',
        uploader: { ...actor }, digest: 'sha256:' + p.sha256, updated_at: date })) } }
  const request = async (url, body, optional, binary, method) => {
    if (url === path) return repository
    if (url === path + '/git/ref/heads/master')
      return { ref: 'refs/heads/master', object: { type: 'commit', sha: state.head } }
    if (url === path + '/commits/' + write) return commit
    if (url === path + '/git/ref/tags/' + tag) return f.ref
    if (url === path + '/releases/tags/' + tag) return f.release
    if (url.startsWith(path + '/releases/assets/')) {
      assert(binary)
      return bytes[Number(url.split('/').at(-1)) - 1]
    }
    if (url.startsWith(path + '/releases?per_page=100&page=')) {
      const page = Number(url.split('=').at(-1))
      f.pages ??= []
      f.pages.push(page)
      if (f.listPage) return f.listPage(page)
      return f.release ? [f.release] : []
    }
    if (url === path + '/releases/321') {
      if (method !== 'DELETE') return f.release
      f.writes.push('release')
      f.release = null
      f.afterDelete?.()
      return null
    }
    assert.equal(url, '/graphql')
    assert.match(body.query, /updateRefs\(input:\$input\)/)
    assert.deepEqual(body.variables.input, { repositoryId: 'repo-node',
      refUpdates: [{ name: 'refs/tags/' + tag, beforeOid: old, afterOid: '0'.repeat(40) }] })
    f.beforeUpdate?.()
    if (f.ref.object.sha !== old) return { errors: ['changed'] }
    f.writes.push('tag')
    f.ref = null
    f.afterUpdate?.()
    return { data: { updateRefs: {} } }
  }
  const store = githubStore(receipt, '1495963388', request, () => state, read)
  f.list = () => store.confirmManaged(repo, guard)
  f.remove = record => store.removeManagedReleaseAndTagIfUnchanged(repo, record, guard, async () => {
    f.checks++
    f.onCheck?.()
  })
  return f
}

test('真实适配器按验证历史定位旧发行，按 ID 删除后按原 OID 删除专用标签', async () => {
  const f = cleanupFixture()
  const [record] = await f.list()
  assert.equal(record.releaseId, '321')
  f.release.assets[0].download_count = 19
  assert(await f.remove(record))
  assert.deepEqual(f.writes, ['release', 'tag'])
  assert.equal(f.checks, 4)
  assert.deepEqual(f.pages, [1, 1])
  assert.deepEqual(await f.list(), [])
  await assert.rejects(f.remove(record))
})

test('跳过其他条目引用、非托管、草稿、预发和伪造的历史', async () => {
  const f = cleanupFixture([{ id: 'other', release: 'gomoku-v0.0.2' }])
  assert.deepEqual(await f.list(), [])
  for (const change of [
    f => f.commit.author.id++, f => f.commit.commit.verification.verified = false,
    f => f.commit.files.push({ filename: 'other' }), f => f.release.author.id++,
    f => f.release.body += ' ', f => f.release.immutable = true, f => f.release.draft = true, f => f.release.prerelease = true
  ]) {
    const f = cleanupFixture()
    change(f)
    assert.deepEqual(await f.list(), [])
    assert.deepEqual(f.writes, [])
  }
})

test('旧附件、标签或仓库不符和清理前并发变化均阻断删除', async () => {
  for (const change of [
    f => f.release.assets[0].digest += '0', f => f.release.assets[1].uploader.id++,
    f => f.release.assets.pop(), f => f.release.updated_at = '2026-01-02T00:00:00Z',
    f => f.repository.id++, f => f.ref.object.sha = 'b'.repeat(40), f => f.ref.object.type = 'tag'
  ]) {
    const f = cleanupFixture()
    change(f)
    await assert.rejects(f.list())
    assert.deepEqual(f.writes, [])
  }
  for (const change of [
    f => f.release.id++, f => f.release.updated_at += 'x', f => f.release.assets[1].id++,
    f => f.bytes[0][0]++, f => f.baseline = 'v0.1', f => f.state.head = 'moved', f => f.state.index = Buffer.from('{}'),
    f => f.onCheck = () => { if (f.checks === 2) f.release.assets[0].id++ }
  ]) {
    const f = cleanupFixture()
    const [record] = await f.list()
    change(f)
    await assert.rejects(f.remove(record))
    assert.deepEqual(f.writes, [])
  }
})

test('两步间丢响应、同名重建、主线变化和改指均停删，重入不凭名称补删', async () => {
  for (const fault of ['release', 'recreate', 'head', 'move', 'cas', 'tag']) {
    const f = cleanupFixture()
    const [record] = await f.list()
    const lost = () => { throw Error('response lost') }
    const move = () => { f.ref.object.sha = 'b'.repeat(40) }
    if (fault === 'release') f.afterDelete = lost
    if (fault === 'recreate') f.afterDelete = () => { f.release = { id: 322 } }
    if (fault === 'head') f.afterDelete = () => { f.state.head = 'changed' }
    if (fault === 'move') f.afterDelete = move
    if (fault === 'cas') f.beforeUpdate = move
    if (fault === 'tag') f.afterUpdate = lost
    await assert.rejects(f.remove(record))
    await assert.rejects(f.remove(record))
    assert.deepEqual(f.writes, fault === 'tag' ? ['release', 'tag'] : ['release'])
  }
})

test('完整翻页核对写权限与同名草稿，分页失败、重复或发行锁定时停止', async () => {
  const page = Array.from({ length: 100 }, (_, i) => ({ id: i + 1000, tag_name: 'other-' + i }))
  for (const fault of ['ok', 'denied', 'locked', 'missing', 'repeat', 'error', 'draft', 'late', 'head', 'tag']) {
    const f = cleanupFixture()
    const [record] = await f.list()
    const draft = { id: 333, tag_name: record.tag, draft: true }
    if (fault === 'denied') f.repository.permissions.push = false
    if (fault === 'locked') f.release.immutable = true
    f.listPage = n => {
      if (n === 1) return page
      if (fault === 'head') f.state.head = 'moved'
      if (fault === 'tag') f.ref.object.sha = 'b'.repeat(40)
      if (fault === 'repeat') return page
      if (fault === 'error') throw Error('rate limited')
      if (fault === 'missing') return []
      if (fault === 'draft') return [f.release, draft]
      if (fault === 'late' && !f.release) return [draft]
      return f.release ? [f.release] : []
    }
    if (fault === 'ok') {
      assert(await f.remove(record))
      assert.deepEqual(f.pages, [1, 2, 1, 2])
      assert.deepEqual(f.writes, ['release', 'tag'])
    } else {
      await assert.rejects(f.remove(record))
      assert.deepEqual(f.writes, fault === 'late' ? ['release'] : [])
    }
  }
})