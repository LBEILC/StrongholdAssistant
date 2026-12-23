import { existsSync, readFileSync, writeFileSync } from 'node:fs'
import { SourceBridge } from './bridge.mts'

// 离线验收使用独立文件，只记来源选择。局次、手动修正和回放字段不落盘。
export function openBridge(file) {
  const mode = existsSync(file) ? readFileSync(file, 'utf8').trim() : 'passive'
  if (mode !== 'passive' && mode !== 'screenshot') throw Error('来源选择无效')
  return new SourceBridge(mode, next => writeFileSync(file, next))
}
