import { readdirSync, writeFileSync } from 'node:fs'
import { join, resolve } from 'node:path'

// Opt in only for offline tests. The source is an existing local NuGet package cache.
export function offlineRestore(root) {
  const cache = resolve('.local/restore')
  const sources = readdirSync(cache).map(name => join(cache, name).replaceAll('&', '&amp;')).join(';')
  writeFileSync(join(root, 'Directory.Build.props'),
    '<Project><PropertyGroup><RestoreSources>' + sources +
    '</RestoreSources><NuGetAudit>false</NuGetAudit></PropertyGroup></Project>\r\n')
}
