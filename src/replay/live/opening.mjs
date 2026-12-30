import { parseChessBanPool, parseChessEnemyTypes, parseChessHeader, parseChessSyncTail, parseGamePhase } from '../vendor/arknights-live/parsers.ts'
import { detectVersionFrom300 } from '../vendor/arknights-live/version.ts'
import { Bytes } from './bytes.mjs'
import { bossIds, enemyTypes } from './tables.mjs'

// 实时 300 混有玩家档案，不能整帧交给 LiveEngine、parseChessLoadouts 或版本扫描。
// 只以棋子键前的席号、池大小为起点，按 v0.2.8 编队表格式跳过非业务字段。
function poolAt(p, start, count) {
  let pos = start
  const entries = []
  function skip() {
    if (pos + 2 > p.length) throw Error()
    pos += 2 + p.readUInt16BE(pos)
    if (pos > p.length) throw Error()
  }
  for (let i = 0; i < count; i++) {
    const begin = pos
    skip()
    const middle = pos
    skip()
    const chessId = p.toString('latin1', begin + 2, middle)
    const charId = p.toString('latin1', middle + 2, pos)
    if (!/^chess_char_[a-z0-9_]+$/.test(chessId) || !/^char_[a-z0-9_]+$/.test(charId)) throw Error()
    entries.push({ chessId, charId, pair: p.subarray(begin, pos) })
    for (let n = 0; n < 4; n++) skip()
    pos += 3
    const bonds = p.readUInt16BE(pos)
    if (bonds > 16) throw Error()
    pos += 2
    for (let n = 0; n < bonds; n++) skip()
    pos++
  }
  if (p.toString('latin1', pos + 2, pos + 7) !== 'band_') throw Error()
  // 只读池尾这一项，后续档案不进入快照。待版本、本席确认后再查策略表。
  const length = p.readUInt16BE(pos)
  const band = length <= 32 && pos + 2 + length <= p.length ? p.toString('latin1', pos + 2, pos + 2 + length) : null
  return { entries, end: pos, band }
}

export function opening(p, data) {
  const header = parseChessHeader(p)
  if (!header) throw Error()
  const pools = new Map()
  const pairs = []
  for (let i = p.findKey('chess_char_'); i >= 0; i = p.findKey('chess_char_', i + 1)) {
    if (i < 5 || p.readUInt16BE(i - 2) < 11 || p.readUInt16BE(i - 2) > 64) continue
    const seat = p[i - 5], count = p.readUInt16BE(i - 4)
    if (seat < 1 || seat > 4 || count < 10 || count > 250) continue
    if (pools.has(seat)) throw Error()
    const { entries, end, band } = poolAt(p, i - 2, count)
    pools.set(seat, { band, entries: entries.map(({ chessId, charId }) => ({ chessId, charId })) })
    for (const entry of entries) pairs.push(entry.pair)
    i = end
  }
  const tail = parseChessSyncTail(p, enemyTypes)
  const sync = tail && parseGamePhase(tail)
  const loading = tail && tail[1] === 1 && tail[2] === 1
  return {
    header, pools, bans: parseChessBanPool(p), loading,
    types: parseChessEnemyTypes(p, enemyTypes).filter(t => t !== 'SPECIAL'),
    version: detectVersionFrom300(Bytes.concat(pairs), data),
    // 接收席位取同步段，允许 300 加载阶段的 code=1。存留的对象不引用 300。
    seat: (sync || loading) && tail[0] >= 1 && tail[0] <= 4 ? tail[0] : null,
    sync: sync ? tail : null,
  }
}

export function matchOpening({ header, bans, types }, data) {
  // 仅按服务端禁用编号认普通棋子，自选位没有唯一对应干员。
  const excluded = new Set([...(bans?.bannedMap.values() ?? [])].flat())
  const names = data.regularChars.filter(c => excluded.has(c.identifier)).map(c => c.name)
  return {
    bossId: bossIds[header.bossId], hiddenBossId: bossIds[header.hiddenBossId],
    enemyTypes: types.length ? types : undefined,
    bannedOperators: names.length ? [...new Set(names)] : undefined,
  }
}
