import assert from 'node:assert/strict'
import { execFileSync } from 'node:child_process'
import { cpSync, mkdirSync, mkdtempSync, readFileSync, readdirSync, rmSync, symlinkSync, writeFileSync } from 'node:fs'
import { join, resolve } from 'node:path'
import { tmpdir } from 'node:os'
import { catalog, digest, git, official, plan, platforms } from './plan.mjs'

export const json = path => JSON.parse(readFileSync(path))
export const save = (path, value) => writeFileSync(path, JSON.stringify(value, null, 2).replaceAll('\n', '\r\n') + '\r\n')

export function inventory(root, prefix = '') {
  const files = {}
  for (const file of readdirSync(join(root, prefix), { withFileTypes: true })) {
    const path = prefix + file.name
    if (file.isDirectory()) Object.assign(files, inventory(root, path + '/'))
    else {
      assert(file.isFile(), '不接受链接')
      files[path] = digest(readFileSync(join(root, path)))
    }
  }
  return files
}

export function checkBuild(root, manifest) {
  const files = inventory(root)
  assert.deepEqual(json(join(root, 'extension.json')), manifest)
  for (const entry of [manifest.client, manifest.server, ...(manifest.reminder ? [manifest.reminder] : [])])
    assert(Object.hasOwn(files, entry.entry), '成品缺少入口 ' + entry.entry)
  return files
}

export function buildCandidate(info, output, prepare) {
  const work = mkdtempSync(join(tmpdir(), 'market-build-'))
  const root = join(work, 'source')
  const files = {}
  try {
    mkdirSync(output)
    mkdirSync(root)
    assert(info.ids.length && info.ids.every(id => official.includes(id)))
    // Extract only committed build inputs. No workspace state, .git or author keys.
    const tar = join(work, 'source.tar')
    execFileSync('git', ['archive', '-o', tar, info.source, '--', 'build-client.mjs', 'package.json',
      ...info.ids.map(id => 'extensions/' + id)])
    execFileSync('tar', ['-xf', tar, '-C', root])
    symlinkSync(resolve('node_modules'), join(root, 'node_modules'), 'junction')
    prepare?.(root)
    const snapshot = git('show', info.indexSource + ':' + catalog)
    assert.equal(digest(snapshot), info.indexHash)
    writeFileSync(join(output, catalog), snapshot)
    for (const id of info.ids) {
      const dir = join(root, 'extensions', id)
      const path = join(dir, 'extension.json')
      const manifest = { ...json(path), version: info.version }
      assert.equal(manifest.id, id)
      save(path, manifest)
      for (const rid of platforms) {
        const dest = join(output, id, rid)
        const options = { cwd: dir, stdio: 'inherit' }
        if (id === 'moonharbor') {
          execFileSync(process.execPath, ['build.mjs', rid], options)
          cpSync(join(dir, 'dist', rid), dest, { recursive: true })
        } else {
          execFileSync('pwsh', ['-NoProfile', '-NonInteractive', '-File', 'build.ps1',
            '-Configuration', 'Release', '-Destination', dest, '-Platform', rid], options)
        }
        files[id + '/' + rid] = checkBuild(dest, manifest)
      }
    }
    const receipt = { ...info, files }
    save(join(output, 'candidate.json'), receipt)
    return receipt
  } finally {
    rmSync(work, { recursive: true, force: true })
  }
}

if (import.meta.main) {
  const info = plan(json(process.env.GITHUB_EVENT_PATH), process.env.GITHUB_SHA, process.env.GITHUB_REPOSITORY, git, process.env.INDEX_SOURCE)
  if (info) {
    buildCandidate(info, resolve(process.env.RUNNER_TEMP, 'market-candidate'))
    const hash = digest(readFileSync(resolve(process.env.RUNNER_TEMP, 'market-candidate', 'candidate.json')))
    writeFileSync(process.env.GITHUB_OUTPUT,
      'ready=true\nreceipt_hash=' + hash + '\n', { flag: 'a' })
    console.log('候选已生成，等待独立校验', info)
  }
}
