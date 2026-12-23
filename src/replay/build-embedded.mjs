// 内置页只编入本仓库的引擎、投影和裁剪表。构建不读取样本、外部源码或离线回放产物。
import { createHash } from 'node:crypto'
import { mkdirSync, readFileSync, writeFileSync } from 'node:fs'
import { basename, resolve } from 'node:path'
import { build } from '../ui/node_modules/rolldown/dist/index.mjs'
import upstream from './upstream.json' with { type: 'json' }

const root = import.meta.dirname
const vendor = resolve(root, 'vendor/arknights-live')
for (const [name, hash] of Object.entries(upstream.files)) {
  if (!name.startsWith('src/engine/')) continue
  const source = readFileSync(resolve(vendor, basename(name)), 'utf8').replaceAll('\r\n', '\n')
  if (createHash('sha256').update(source).digest('hex') !== hash) throw Error('校验失败 ' + name)
}

const { output } = await build({
  write: false,
  input: resolve(root, 'live/session.mjs'),
  platform: 'browser',
  plugins: [{
    name: 'embedded-tables',
    resolveId(id) {
      if (id === 'node:fs' || id === 'node:path') return resolve(root, 'live/tables.mjs')
      // board.mjs 与离线回放共用，改从同一批已校验的 TS 源码打包。
      if (id.startsWith('../../out/replay/')) return resolve(vendor, basename(id, '.js') + '.ts')
    },
  }],
  output: { format: 'iife', minify: true },
})
if (output.length !== 1 || output[0].imports.length || output[0].dynamicImports.length) throw Error('内置脚本有外部依赖')
const dir = resolve(root, '../../out/embedded')
mkdirSync(dir, { recursive: true })
// 压缩器会移除无副作用的尾表达式，须在压缩后加入 ExecuteScriptAsync 的返回值。
const notice = '/* StrongholdAssistant · GPL-3.0-only | Arknights Live v0.2.8 · c-x-b and contributors · GPL-3.0-or-later */'
writeFileSync(resolve(dir, 'live.js'), notice + '\n' + output[0].code + '\ntrue;\n')
