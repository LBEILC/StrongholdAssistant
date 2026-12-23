// 仅编译仓库内已纳入的状态机。外部目录只读清单中固定的 JSON 表。
import { createHash } from 'node:crypto'
import { mkdirSync, readFileSync, writeFileSync } from 'node:fs'
import { basename, dirname, join, resolve } from 'node:path'
import ts from '../ui/node_modules/typescript/lib/typescript.js'
import upstream from './upstream.json' with { type: 'json' }

const root = resolve(import.meta.dirname, '../../out/replay')
const refs = process.argv[2] ?? resolve(import.meta.dirname, '../../docs/research/refs/arknights-live-028')

for (const [name, hash] of Object.entries(upstream.files)) {
  const source = name.startsWith('src/engine/')
  if (!source && !name.startsWith('data/')) continue
  const input = source
    ? readFileSync(join(import.meta.dirname, 'vendor/arknights-live', basename(name)), 'utf8').replaceAll('\r\n', '\n')
    : readFileSync(join(refs, name.replaceAll('/', '_')))
  if (createHash('sha256').update(input).digest('hex') !== hash) throw Error('校验失败 ' + name)

  const target = join(root, source ? basename(name, '.ts') + '.js' : name)
  mkdirSync(dirname(target), { recursive: true })
  writeFileSync(target, source ? ts.transpileModule(input, {
    compilerOptions: { target: ts.ScriptTarget.ES2022, module: ts.ModuleKind.CommonJS },
  }).outputText : input)
}
