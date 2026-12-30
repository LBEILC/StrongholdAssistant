import { readFileSync } from 'node:fs'
import { resolve } from 'node:path'
import { openBridge } from './profile.mjs'
import { replay } from './replay.mjs'

const args = process.argv.slice(2)
const print = snapshot => console.log(JSON.stringify(snapshot))
try {
  const bridge = openBridge(resolve(import.meta.dirname, '../../out/replay/mode'))
  if (args[0] === '--mode' && args.length === 2) {
    bridge.select(args[1])
    print(bridge.snapshot())
  } else {
    const events = args[0] === '--events'
    if (events) args.shift()
    if (!args.length || args.some(arg => !arg.endsWith('.jsonl'))) {
      throw Error('用法：node src/replay/cli.mjs [--events] <匿名.jsonl> ... 或 --mode passive|screenshot')
    }
    if (bridge.mode !== 'passive') throw Error('当前选择截图，未读取旁路文件')
    for (const file of args) {
      let last
      for (const snapshot of replay(readFileSync(file, 'utf8').split(/\r?\n/), bridge)) {
        if (events) print(snapshot)
        else if (last && last.matchId !== snapshot.matchId) print(last)
        last = snapshot
      }
      if (!events) print(last)
      if (last.status === 'invalid' || last.status === 'incompatible') process.exitCode = 1
    }
  }
} catch (error) {
  console.error(error.code ? '读取或写入离线文件失败 ' + error.code : error.message)
  process.exitCode = 1
}
