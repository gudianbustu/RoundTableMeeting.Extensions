import { createHash, randomUUID } from 'node:crypto'
import { execFileSync } from 'node:child_process'
import { closeSync, existsSync, openSync, readFileSync, renameSync, rmSync, writeFileSync } from 'node:fs'
import { join, resolve } from 'node:path'
import { isDeepStrictEqual } from 'node:util'

const root = resolve(import.meta.dirname, '../..')
const tool = join(root, 'node_modules/@roundtable/scene-kit/market/MarketPack.dll')
const games = ['gomoku', 'xiangqi', 'soup', 'doudizhu']
const name = 'roundtable-market.json'
const index = join(root, name)
const sha = bytes => createHash('sha256').update(bytes).digest('hex')

function byId(snapshot) {
  const plugins = new Map(snapshot.plugins.map(p => [p.id, p]))
  if (snapshot.plugins.length !== games.length || games.some(id => !plugins.has(id)))
    throw Error('必须包含四款游戏且 ID 唯一。')
  return plugins
}

export function validateUpdate(before, next, id, fingerprint) {
  if (!games.includes(id) && id !== 'all') throw Error('未知插件。')
  if (!before && id !== 'all') throw Error('首次须整体发布。')
  const old = before && byId(before)
  const plugins = byId(next)
  if (before && (before.name !== next.name || before.description !== next.description))
    throw Error('不允许覆盖市场元数据。')
  for (const [key, game] of plugins) {
    const previous = old?.get(key)
    if (previous && key !== id && id !== 'all' && !isDeepStrictEqual(previous, game))
      throw Error('候选目录覆盖了其他游戏 ' + key)
    if (game.release !== key + '-v' + game.version) throw Error('发行标签不匹配。')
    for (const platform of ['win-x64', 'linux-x64'])
      if (!game.packages.some(item => item.platform === platform)) throw Error('缺少平台 ' + platform)
    for (const item of [...game.packages, ...(previous?.packages ?? [])])
      if (sha(Buffer.from(item.publicKey, 'base64')) !== fingerprint) throw Error('作者指纹不匹配。')
    if (previous && !isDeepStrictEqual(previous, game) &&
        game.version.localeCompare(previous.version, 'en', { numeric: true }) <= 0)
      throw Error('更新须递增版本。')
  }
  return plugins
}

function accept([directory, id, fingerprint, expected]) {
  if (process.env.GITHUB_ACTIONS === 'true') throw Error('仅限作者本地执行。')
  if (!expected) throw Error('参数为候选目录、游戏 ID 或 all、作者指纹、原目录 SHA-256 或 new。')
  const lock = index + '.lock'
  const handle = openSync(lock, 'wx')
  const temp = index + '.' + randomUUID() + '.tmp'
  try {
    const current = () => existsSync(index) ? readFileSync(index) : null
    const before = current()
    const digest = bytes => bytes ? sha(bytes) : 'new'
    if (digest(before) !== expected) throw Error('原目录已变化，请重新构建。')
    const file = resolve(directory, name)
    const bytes = readFileSync(file)
    const plugins = validateUpdate(before && JSON.parse(before), JSON.parse(bytes), id, fingerprint)
    for (const key of id === 'all' ? games : [id]) {
      const manifest = JSON.parse(readFileSync(join(root, 'extensions', key, 'extension.json')))
      if (manifest.id !== key || plugins.get(key).version !== manifest.version) throw Error('源码版本不匹配。')
      execFileSync('dotnet', [tool, 'verify', resolve(directory), key], { stdio: 'inherit' })
    }
    writeFileSync(temp, bytes, { flag: 'wx' })
    if (digest(current()) !== expected || sha(readFileSync(file)) !== sha(bytes)) throw Error('校验期间目录发生变化。')
    renameSync(temp, index)
  } finally {
    closeSync(handle)
    rmSync(lock)
    rmSync(temp, { force: true })
  }
}

if (import.meta.main) accept(process.argv.slice(2))
