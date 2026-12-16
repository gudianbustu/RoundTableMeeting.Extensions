import assert from 'node:assert/strict'
import { execFileSync } from 'node:child_process'
import { mkdirSync, readFileSync, writeFileSync } from 'node:fs'
import { join, resolve } from 'node:path'
import { catalog, checkBaseline, compare, digest, official, platforms } from './plan.mjs'
import { json, checkBuild } from './candidate.mjs'

export const tool = resolve(import.meta.dirname, '../../../RoundTableMeeting/sdk/market/pack/bin/Release/net10.0/MarketPack.dll')
const pack = (...args) => execFileSync('dotnet', [tool, ...args], { stdio: 'inherit' })
const indexById = index => {
  const plugins = new Map(index.plugins.map(plugin => [plugin.id, plugin]))
  assert.equal(plugins.size, index.plugins.length)
  return plugins
}

function normalizedIndex(input, hash) {
  const bytes = readFileSync(input)
  assert.equal(digest(bytes), hash, '市场目录摘要变化')
  const before = JSON.parse(bytes)
  for (const entry of before.plugins) for (const pkg of entry.packages) {
    delete pkg.publicKey
    delete pkg.signature
  }
  return before
}

// 仅为受控切换生成独立副本，不写根目录、创建发行或获得远程权限。
export function stageCatalog(input, output, hash) {
  const before = normalizedIndex(input, hash)
  mkdirSync(output)
  const staging = join(output, catalog + '.pending')
  const bytes = Buffer.from(JSON.stringify(before))
  writeFileSync(staging, bytes, { flag: 'wx' })
  pack('verify-index', staging)
  assert.equal(digest(readFileSync(input)), hash, '市场目录摘要变化')
  assert(readFileSync(staging).equals(bytes))
  const target = join(output, catalog)
  writeFileSync(target, bytes, { flag: 'wx' })
  pack('verify-index', target)
  assert(readFileSync(target).equals(bytes))
}

function review(dir, expected) {
  checkBaseline(expected)
  assert.deepEqual(json(join(dir, 'candidate.json')), expected)
  assert(expected.ids.length && expected.ids.every(id => official.includes(id)))
  assert.equal(new Set(expected.ids).size, expected.ids.length)
  const input = join(dir, catalog)
  const bytes = readFileSync(input)
  assert.equal(digest(bytes), expected.indexHash)
  pack('verify-index', input)
  assert(readFileSync(input).equals(bytes))
  const before = JSON.parse(bytes)
  const old = indexById(before)
  for (const id of expected.ids) {
    if (old.has(id)) assert(compare(expected.version, old.get(id).version) > 0, '拒绝覆盖或降级')
    const manifest = json(join(dir, id, platforms[0], 'extension.json'))
    assert.equal(manifest.id, id)
    assert.equal(manifest.version, expected.version)
    for (const rid of platforms)
      assert.deepEqual(checkBuild(join(dir, id, rid), manifest), expected.files[id + '/' + rid])
  }
  return before
}

export function assemble(dir, output, expected) {
  const before = review(dir, expected)
  mkdirSync(output)
  writeFileSync(join(output, catalog), JSON.stringify(before))
  for (const id of expected.ids) {
    const description = indexById(before).get(id)?.description ?? ''
    for (const rid of platforms)
      pack('pack', join(dir, id, rid), output, rid, '', description, '')
  }
  return verify(dir, output, expected)
}

export function verify(dir, output, expected) {
  const before = review(dir, expected)
  const bytes = readFileSync(join(output, catalog))
  const after = JSON.parse(bytes)
  const next = indexById(after)
  const stable = index => ({ ...index, plugins: index.plugins.filter(p => !expected.ids.includes(p.id)) })
  assert.deepEqual(stable(after), stable(before), '覆盖非目标条目')
  const releases = []
  for (const id of expected.ids) {
    const item = next.get(id)
    const tag = id + '-v' + expected.version
    assert.equal(item.version, expected.version)
    assert.equal(item.release, tag)
    assert.deepEqual(item.packages.map(p => p.platform).sort(), [...platforms].sort())
    const assets = new Map()
    for (const p of item.packages) {
      assert.equal(p.asset, [id, expected.version, p.platform].join('-') + '.zip')
      assert.deepEqual(Object.keys(p).sort(), ['asset', 'platform', 'sha256'])
      const path = join(output, p.asset)
      const content = readFileSync(path)
      assert.equal(digest(content), p.sha256)
      const files = JSON.parse(execFileSync('pwsh', ['-NoProfile', '-NonInteractive', '-File',
        join(import.meta.dirname, 'zip-inventory.ps1'), path], { maxBuffer: Infinity }))
      assert.deepEqual(files, expected.files[id + '/' + p.platform], 'ZIP 与候选不同')
      assets.set(p.asset, content)
    }
    pack('verify', output, id)
    for (const [name, content] of assets) assert(readFileSync(join(output, name)).equals(content))
    releases.push({ tag, assets })
  }
  assert(readFileSync(join(output, catalog)).equals(bytes))
  return { releases, bytes }
}
if (import.meta.main) {
  const [input, output, hash] = process.argv.slice(2)
  assert(input && output && hash, '参数为原目录文件、新输出目录、已核实的原目录 SHA-256')
  stageCatalog(input, output, hash)
}
