import { createHash, randomUUID } from 'node:crypto'
import { execFileSync } from 'node:child_process'
import { closeSync, existsSync, openSync, readFileSync, renameSync, rmSync, writeFileSync } from 'node:fs'
import { join, resolve } from 'node:path'
import { isDeepStrictEqual } from 'node:util'

const root = resolve(import.meta.dirname, '../..')
const tool = join(root, '../RoundTableMeeting/sdk/market/pack/bin/Release/net10.0/MarketPack.dll')
const games = ['gomoku', 'xiangqi', 'soup', 'doudizhu']
const name = 'roundtable-market.json'
const index = join(root, name)
const sha = bytes => createHash('sha256').update(bytes).digest('hex')

function byId(snapshot) {
  const plugins = new Map(snapshot.plugins.map(p => [p.id, p]))
  if (snapshot.plugins.length !== plugins.size || games.some(id => !plugins.has(id)))
    throw Error('必须包含四款游戏且 ID 唯一。')
  return plugins
}

export function validateUpdate(before, next, id) {
  if (!games.includes(id) && id !== 'all') throw Error('未知插件。')
  if (!before && id !== 'all') throw Error('首次须整体发布。')
  const old = before && byId(before)
  const plugins = byId(next)
  if (old && (old.size !== plugins.size || [...old.keys()].some(key => !plugins.has(key))))
    throw Error('不允许改变其他插件集合。一次只接收原目录的指定游戏。')
  if (!old && plugins.size !== games.length) throw Error('首次只接收四款游戏。')
  if (before && (before.name !== next.name || before.description !== next.description))
    throw Error('不允许覆盖市场元数据。')
  for (const [key, game] of plugins) {
    const previous = old?.get(key)
    if (previous && (!games.includes(key) || (key !== id && id !== 'all')) && !isDeepStrictEqual(previous, game))
      throw Error('候选目录覆盖了其他游戏 ' + key)
    if (!games.includes(key)) continue
    if (game.release !== key + '-v' + game.version) throw Error('发行标签不匹配。')
    for (const platform of ['win-x64', 'linux-x64'])
      if (!game.packages.some(item => item.platform === platform)) throw Error('缺少平台 ' + platform)
    for (const item of game.packages)
      if (!/^[a-f0-9]{64}$/.test(item.sha256)) throw Error('摘要无效。')
    if (previous && !isDeepStrictEqual(previous, game) &&
        game.version.localeCompare(previous.version, 'en', { numeric: true }) <= 0)
      throw Error('更新须递增版本。')
  }
  return plugins
}

function accept([directory, id, expected]) {
  if (process.env.GITHUB_ACTIONS === 'true') throw Error('仅限作者本地执行。')
  if (!expected) throw Error('参数为候选目录、游戏 ID 或 all、原目录 SHA-256 或 new。')
  const lock = index + '.lock'
  const handle = openSync(lock, 'wx')
  const temp = index + '.' + randomUUID() + '.tmp'
  try {
    const current = () => existsSync(index) ? readFileSync(index) : null
    const before = current()
    if (before) execFileSync('dotnet', [tool, 'verify-index', index], { stdio: 'inherit' })
    const digest = bytes => bytes ? sha(bytes) : 'new'
    if (digest(before) !== expected) throw Error('原目录已变化，请重新构建。')
    const file = resolve(directory, name)
    const bytes = readFileSync(file)
    execFileSync('dotnet', [tool, 'verify-index', file], { stdio: 'inherit' })
    const plugins = validateUpdate(before && JSON.parse(before), JSON.parse(bytes), id)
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
