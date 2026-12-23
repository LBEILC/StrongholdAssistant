import { resolve } from 'node:path'
import { LiveEngine } from '../../out/replay/engine.js'
import { loadChessData } from '../../out/replay/chess.js'
import { detectVersionFromFrame } from '../../out/replay/version.js'
import { SourceBridge } from './bridge.mts'
import { project, roundOffset } from './projection.mjs'
import { OwnTable } from './board.mjs'

const root = resolve(import.meta.dirname, '../../out/replay')

function decodeFrame(row) {
  if (row.type !== 'frame' || !Number.isSafeInteger(row.t) || !Number.isInteger(row.msg)
    || !['c2s', 's2c'].includes(row.dir) || typeof row.data !== 'string') throw Error()
  const data = Buffer.from(row.data, 'base64')
  if (data.toString('base64') !== row.data || (row.dir === 'c2s' && row.msg === 5 && data.length)) throw Error()
  if (row.dir === 's2c' && roundOffset.has(row.msg) && !data[roundOffset.get(row.msg)]) throw Error()
  return { t: row.t, dir: row.dir, msg: row.msg, data }
}

// 逐行消费，不预读后续帧推断席位、版本或回合。文件末尾只表示停录。
export function* replay(lines, bridge = new SourceBridge()) {
  if (bridge.mode !== 'passive') return
  let header, writer, engine, data, table, version, roundStart, sequence, lastStart
  let lineNumber = 0
  function start() {
    bridge.startMatch()
    writer = bridge.connect('passive')
    data = loadChessData(root, header.gameVersion)
    version = header.gameVersion
    engine = new LiveEngine(data, header.seat, true)
    table = undefined
    sequence = 0
    roundStart = Infinity
    lastStart = null
  }

  for (const line of lines) {
    if (writer && !writer.active()) return
    lineNumber++
    if (!line.trim()) continue
    try {
      const row = JSON.parse(line)
      if (row.type === 'header') {
        if (row.privacy !== 'anonymized' || row.schema !== 1 || ![1, 2, 3, 4].includes(row.seat)) throw Error()
        header = { seat: row.seat, gameVersion: row.gameVersion }
        start()
        if (version !== undefined && !data.versions.has(version)) writer.fail('incompatible', null)
        yield bridge.snapshot()
        continue
      }
      if (!header) throw Error()
      if (row.type === 'end') {
        header = null
        continue
      }

      const frame = decodeFrame(row)
      const { msg, t } = frame
      const server = frame.dir === 's2c'
      if (server && (msg === 300 || msg === 802)) {
        if (lastStart?.msg === msg && lastStart.t === t && lastStart.data.equals(frame.data)) continue
        // 300 可能是重连。缺少可靠局号时宁可重建，不能继承上一局的字段。
        if (engine.current.mapId || engine.current.round) start()
        lastStart = frame
      }

      sequence++
      const before = engine.current.round
      if (server && roundOffset.has(msg) && frame.data[roundOffset.get(msg)] < before) continue
      if (server && (msg === 300 || !version)) {
        const detected = detectVersionFromFrame(frame, data)
        if (version && detected && version !== detected) {
          writer.fail('incompatible', t)
          yield bridge.snapshot()
          return
        }
        version ??= detected
      }
      engine.push(frame)
      const state = engine.current
      if (state.mySeat !== header.seat || (server && msg === 300 && !state.mapId)) throw Error()
      if (version && state.gameVersion !== version) {
        writer.fail('incompatible', t)
        yield bridge.snapshot()
        return
      }
      if (state.round !== before) roundStart = t
      const reading = version ? project(state, roundStart) : { values: {} }
      if (version) {
        table ??= new OwnTable(data.versions.get(version), header.seat)
        Object.assign(reading.values, table.project(frame, state.round))
      }
      writer.publish({
        sequence, eventTime: t, round: state.round || null, gameVersion: version,
        ...reading,
      })
      yield bridge.snapshot()
    } catch {
      writer ??= bridge.connect('passive')
      writer.fail('invalid', null)
      yield { ...bridge.snapshot(), errorLine: lineNumber }
      return
    }
  }
  if (!writer) {
    bridge.connect('passive').fail('invalid', null)
    yield { ...bridge.snapshot(), errorLine: 1 }
  }
}
