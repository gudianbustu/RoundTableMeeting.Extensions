import { mkdir, writeFile } from 'node:fs/promises'
import { dirname, join } from 'node:path'
import { fileURLToPath, pathToFileURL } from 'node:url'
import { build } from 'vite'
import { rendererAssets } from '@roundtable/scene-kit/renderer'

// The scene iframe imports one module. Shared attachment viewers use their own assets.
export async function bundle(entry, destination) {
  const root = import.meta.dirname
  const result = await build({
    configFile: false, logLevel: 'error', root,
    plugins: [rendererAssets()],
    define: { 'process.env.NODE_ENV': JSON.stringify('production') },
    resolve: {
      alias: { '@': dirname(fileURLToPath(import.meta.resolve('@roundtable/scene-kit/chat'))),
        '@roundtable/scene-sdk': fileURLToPath(import.meta.resolve('@roundtable/scene-kit/sdk')) },
      dedupe: ['react', 'react-dom', 'antd', '@ant-design/icons', '@roundtable/scene-sdk']
    },
    oxc: { jsx: { runtime: 'automatic' } },
    build: {
      write: false, rolldownOptions: { output: { codeSplitting: false } },
      lib: { entry: fileURLToPath(entry), formats: ['es'] }
    }
  })
  const output = result[0].output
  if (destination) {
    await mkdir(join(destination, 'assets'), { recursive: true })
    for (const file of output.filter(f => f.type === 'asset' && f.fileName.startsWith('assets/'))) {
      await writeFile(join(destination, file.fileName), file.source)
    }
  }
  const css = output.filter(f => f.type === 'asset' && f.fileName.endsWith('.css')).map(f => f.source).join('\n')
  return Buffer.from('document.head.appendChild(document.createElement("style")).textContent=' +
    JSON.stringify(css) + ';\n' + output.find(f => f.type === 'chunk' && f.isEntry).code)
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href)
  await writeFile(process.argv[3], await bundle(pathToFileURL(join(process.argv[2], 'client/index.js')), dirname(process.argv[3])))
