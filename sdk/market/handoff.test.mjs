import assert from 'node:assert/strict'
import { execFileSync } from 'node:child_process'
import { mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import test from 'node:test'
import { catalog, digest, git } from './plan.mjs'
import { buildCandidate, json, save } from './candidate.mjs'
import { assemble, verify, tool } from './handoff.mjs'
import { publish } from './publish.mjs'
import { offlineRestore } from './offline-fixture.mjs'

for (const info of [
  { version: '0.0.3', base: null, tag: null },
  { version: '2.2.4', base: 'fixture-base', tag: 'v2.2' }
]) test(info.version + ' 隔离双入口、双平台、无签名独立验包', async t => {
  const root = mkdtempSync(join(tmpdir(), 'market-test-'))
  t.after(() => rmSync(root, { recursive: true, force: true }))
  const dir = join(root, 'candidate')
  const output = join(root, 'packed')
  const source = git('rev-parse', 'HEAD').trim()
  const receipt = buildCandidate({
    source, indexSource: source, ids: ['gomoku', 'moonharbor'], ...info,
    repo: 'test/market', indexHash: digest(git('show', source + ':' + catalog))
  }, dir, process.execArgv.includes('--conditions=offline') ? offlineRestore : undefined)
  for (const id of receipt.ids) {
    for (const rid of ['linux-x64', 'win-x64'])
      assert.equal(json(join(dir, id, rid, 'extension.json')).version, info.version)
  }
  const seed = join(dir, 'gomoku', 'win-x64')
  const path = join(seed, 'extension.json')
  const manifest = json(path)
  save(path, { ...manifest, version: '0.0.1' })
  execFileSync('dotnet', [tool,
    'pack', seed, join(root, 'seed'), 'win-x64', '测试', '', ''])
  save(path, manifest)
  save(join(dir, catalog), json(join(root, 'seed', catalog)))
  receipt.indexHash = digest(readFileSync(join(dir, catalog)))
  save(join(dir, 'candidate.json'), receipt)
  const { releases } = assemble(dir, output, receipt)
  assert.deepEqual(releases.map(r => r.tag), receipt.ids.map(id => id + '-v' + info.version))
  assert.throws(() => verify(dir, output, { ...receipt, base: undefined }), /基线/)
  const after = json(join(output, catalog))
  const store = { serial() { assert.fail('未通过校验不得进入发布锁') } }
  const hash = after.plugins[0].packages[0].sha256
  after.plugins[0].packages[0].sha256 = '0'.repeat(64)
  save(join(output, catalog), after)
  await assert.rejects(publish(store, receipt, dir, output), /Expected values/)
  after.plugins[0].packages[0].sha256 = hash
  save(join(output, catalog), after)
  writeFileSync(join(output, after.plugins[0].packages[0].asset), 'bad')
  assert.throws(() => verify(dir, output, receipt), /Expected values/)
})
