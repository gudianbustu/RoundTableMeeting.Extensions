import { execFileSync } from 'node:child_process'
import { cpSync, existsSync, mkdirSync, mkdtempSync, renameSync, rmSync } from 'node:fs'
import { dirname, join } from 'node:path'
import { fileURLToPath } from 'node:url'

const platform = process.argv[2]
if (!platform || !/^[a-z0-9]+(-[a-z0-9]+)*$/.test(platform)) throw new Error('用法：node build.mjs <平台>')
const root = dirname(fileURLToPath(import.meta.url))
const dist = join(root, 'dist')
const output = join(dist, platform)
mkdirSync(dist, { recursive: true })
const stage = mkdtempSync(join(dist, '.build-'))
try {
  execFileSync('dotnet', ['publish', 'server/Moonharbor.csproj', '--configuration', 'Release',
    '--runtime', platform, '--self-contained', 'false', '--source', join(root, 'sdk'),
    '--packages', join(root, 'server/obj/packages'), '--output', join(stage, 'server')],
  { cwd: root, stdio: 'inherit' })
  cpSync(join(root, 'client'), join(stage, 'client'), { recursive: true })
  cpSync(join(root, 'extension.json'), join(stage, 'extension.json'))
  const previous = stage + '-previous'
  if (existsSync(output)) renameSync(output, previous)
  try { renameSync(stage, output) }
  catch (error) {
    if (existsSync(previous)) renameSync(previous, output)
    throw error
  }
  if (existsSync(previous)) console.log('上次构建保留在', previous)
  console.log('成品目录', output)
} finally {
  if (existsSync(stage)) rmSync(stage, { recursive: true, force: true })
}
