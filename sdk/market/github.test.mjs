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
    if (url.endsWith('/git/ref/tags/' + tag)) return release ? { object: { sha: source, type: 'commit' } } : null
    if (url.endsWith('/releases/tags/' + tag)) return release
    if (url.endsWith('/releases')) {
      assert.equal(body.target_commitish, source)
      release = { ...body, id: 13, author: { login: 'github-actions[bot]' }, updated_at: 'rev', assets: [] }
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
  assert.deepEqual(await store.confirmManaged(), [])
})

test('同名仓库 ID 变化拒绝写入', async () => {
  const store = githubStore(receipt, '42', async () => ({ id: 43, full_name: repo, default_branch: 'master' }))
  await assert.rejects(store.create(repo, tag, source))
})
