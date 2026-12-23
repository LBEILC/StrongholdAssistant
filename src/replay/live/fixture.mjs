import { createHash } from 'node:crypto'
import { readFileSync } from 'node:fs'
import { resolve } from 'node:path'
import upstream from '../upstream.json' with { type: 'json' }

export const samples = Object.keys(upstream.files).filter(file => file.endsWith('.jsonl'))
  .map(file => file.split('fixture-')[1].slice(0, -6))

// 测试只接纳清单内的六个匿名样本。
export function sample(name) {
  if (!samples.includes(name)) throw Error('请选择清单中的匿名样本')
  const path = 'scripts/fixtures/records/fixture-' + name + '.jsonl'
  const root = process.env.SA_REPLAY_REFS ?? resolve(import.meta.dirname, '../../../docs/research/refs/arknights-live-028')
  const bytes = readFileSync(resolve(root, path.replaceAll('/', '_')))
  if (createHash('sha256').update(bytes).digest('hex') !== upstream.files[path]) throw Error('样本校验失败')
  const lines = bytes.toString('utf8').trim().split(/\r?\n/)
  const frames = lines.slice(1).map(line => JSON.parse(line)).filter(row => row.type === 'frame')
    .map(({ t, dir, msg, data }) => ({ t, dir, msg, data }))
  return { lines, frames }
}
