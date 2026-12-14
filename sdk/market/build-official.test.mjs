import { strict as assert } from 'node:assert'
import { spawnSync } from 'node:child_process'
import { createHash, generateKeyPairSync } from 'node:crypto'
import { cpSync, symlinkSync, writeFileSync, mkdtempSync, readdirSync, readFileSync, rmSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { test } from 'node:test'

const build = join(import.meta.dirname, 'build-official.ps1')
const json = path => JSON.parse(readFileSync(path, 'utf8'))

function invokeAt(script, output, ...args) {
  const result = spawnSync('pwsh', ['-NoProfile', '-NonInteractive', '-File', script, '-Output', output, ...args],
    { encoding: 'utf8' })
  if (result.error) throw result.error
  return result
}

test('官方脚本拒绝越界 ID 和未指定具体平台的安装包', t => {
  const output = mkdtempSync(join(tmpdir(), 'roundtable-invalid-'))
  t.after(() => rmSync(output, { recursive: true, force: true }))
  const traversal = invokeAt(build, output, '-Id', '../sdk')
  assert.notEqual(traversal.status, 0)
  assert.match(traversal.stderr, / ID/)
  const all = invokeAt(build, output, '-Id', 'gomoku', '-Platform', 'all')
  assert.notEqual(all.status, 0)
  assert.match(all.stderr, /win-x64/)
  const unsigned = invokeAt(build, output, '-Id', 'gomoku')
  assert.notEqual(unsigned.status, 0)
  assert.match(unsigned.stderr, /-Key/)
  assert.deepEqual(readdirSync(output), [])
})

test('独立构建五子棋，生成与市场清单匹配的 Windows 和 Linux 附件', t => {
  const output = mkdtempSync(join(tmpdir(), 'roundtable official-'))
  t.after(() => rmSync(output, { recursive: true, force: true }))
  const secrets = mkdtempSync(join(tmpdir(), 'roundtable-keys-'))
  t.after(() => rmSync(secrets, { recursive: true, force: true }))
  const key = join(secrets, 'test.pem')
  const { privateKey, publicKey: author } = generateKeyPairSync('ec', { namedCurve: 'prime256v1' })
  writeFileSync(key, privateKey.export({ type: 'pkcs8', format: 'pem' }), { flag: 'wx', mode: 0o600 })
  const tool = join(import.meta.dirname, '../../node_modules/@roundtable/scene-kit/market/MarketPack.dll')
  // A real root catalog is signed by its author. Test keys must never touch it.
  const project = join(secrets, 'project')
  const script = join(project, 'sdk/market/build-official.ps1')
  cpSync(build, script)
  cpSync(join(import.meta.dirname, '../../build-client.mjs'), join(project, 'build-client.mjs'))
  cpSync(join(import.meta.dirname, '../../extensions/gomoku'), join(project, 'extensions/gomoku'), {
    recursive: true, filter: file => !/[\\\\/](bin|obj)$/.test(file)
  })
  symlinkSync(join(import.meta.dirname, '../../node_modules'), join(project, 'node_modules'), 'junction')
  const result = invokeAt(script, output, '-Id', 'gomoku', '-Description', '邀请伙伴对弈', '-Key', key)
  assert.equal(result.status, 0, result.stdout + result.stderr)
  const manifest = json(join(import.meta.dirname, '../../extensions/gomoku/extension.json'))
  const { plugins } = json(join(output, 'roundtable-market.json'))
  const game = plugins.find(plugin => plugin.id === manifest.id)
  assert.equal(game.description, '邀请伙伴对弈')
  assert.equal(game.version, manifest.version)
  assert.equal(game.release, 'gomoku-v' + manifest.version)
  assert.deepEqual(game.packages.map(p => p.platform).sort(), ['linux-x64', 'win-x64'])
  for (const { platform, asset, sha256, publicKey, signature } of game.packages) {
    assert.equal(Buffer.from(signature, 'base64').length, 64)
    assert.equal(publicKey, author.export({ type: 'spki', format: 'der' }).toString('base64'))
    assert.equal(asset, ['gomoku', manifest.version, platform].join('-') + '.zip')
    assert.equal(createHash('sha256').update(readFileSync(join(output, asset))).digest('hex'), sha256)
  }
  const checked = spawnSync('dotnet', [tool, 'verify', output, 'gomoku'], { encoding: 'utf8' })
  assert.equal(checked.status, 0, checked.stdout + checked.stderr)
})

test('GitHub 工作流只能读取及校验作者已经签名的发行包', () => {
  const workflow = readFileSync(join(import.meta.dirname, '../../.github/workflows/publish-market.yml'), 'utf8')
  assert.match(workflow, /contents: read/)
  assert.match(workflow, /MarketPack\.dll verify-github/)
  assert.doesNotMatch(workflow, /contents: write|upload-artifact|gh release create|build-official|secrets\.|--key|keygen/)
})

import { validateUpdate } from './accept.mjs'

test('单项发布保留其他条目，拒绝缺失、过期目录及不同签名者', () => {
  const packages = ['win-x64', 'linux-x64'].map(platform => ({ platform, publicKey: 'YQ==' }))
  const fingerprint = createHash('sha256').update('a').digest('hex')
  const before = { plugins: ['gomoku','xiangqi','soup','doudizhu'].map(id =>
    ({ id, version: '1.0.0', release: id + '-v1.0.0', packages })) }
  const next = structuredClone(before)
  Object.assign(next.plugins[0], { version: '1.0.1', release: 'gomoku-v1.0.1' })
  assert.equal(validateUpdate(before, next, 'gomoku', fingerprint).size, 4)
  assert.throws(() => validateUpdate(before, next, 'gomoku', 'wrong'), /指纹/)
  assert.throws(() => validateUpdate(next, before, 'gomoku', fingerprint), /递增/)
  next.plugins[1].description = 'changed'
  assert.throws(() => validateUpdate(before, next, 'gomoku', fingerprint), /覆盖/)
  next.plugins.pop()
  assert.throws(() => validateUpdate(before, next, 'gomoku', fingerprint), /四款/)
})
