import { parseBattleBondTables, parseLayoutReceipt, parsePlayerBondTable, parseTeamBondTables } from '../../out/replay/bonds.js'
import { isGolden } from '../../out/replay/chess.js'
import {
  parseChessLoadouts, parseCommandTokens, parseGamePhase, parseLayout, parsePlayerContents, parseShop,
} from '../../out/replay/parsers.js'

const facing = ['up', 'right', 'down', 'left']
const byCol = (a, b) => (a.col ?? Infinity) - (b.col ?? Infinity)
const reserve = ({ x, y }) => (x === 0 && y === 0) || (x === -1 && y < 0)

// 328 没有回合号。只接纳本回合最近一次布阵请求对应的本席回执，服务端可能改变条目顺序。
const signature = units => units.map(u => [u.e, u.f, u.x, u.y, u.d].join(',')).sort().join('|')

// 与上游展示视图分开，避免买卖、刷新、拖动等客户端暂估进入已确认字段。
export class OwnTable {
  #data
  #seat
  #bonds
  #characters = new Map()
  #round
  phase
  hp
  funds
  strategyId
  bondsConfirmed = false
  #roster
  #pending
  #layout = {}
  #shop

  constructor(data, seat, entries = []) {
    this.#data = data
    this.#seat = seat
    this.#bonds = new Set([...data.bonds.values()].map(b => b.identifier))
    this.#loadCharacters(entries)
  }

  #loadCharacters(entries) {
    for (const { chessId, charId } of entries) {
      if (this.#data.charNames.has(charId)) this.#characters.set(chessId, charId)
    }
  }

  #operator(chess) {
    const data = this.#data
    const chessId = data.charIds.get(chess)
    const base = data.upgradeOf.get(chessId) ?? chessId
    return {
      chessId, elite: isGolden(data, chess), charId: this.#characters.get(base) ?? null,
      tier: data.levels.get(base) ?? null,
    }
  }

  #item(chess) {
    return { chessId: this.#data.itemIds.get(chess), elite: isGolden(this.#data, chess) }
  }

  #positions(units) {
    // 召唤物与主人可能共用实体号。只按本席拥有表逐一配对，不为缺失的坐标分配空位。
    const positions = new Map()
    const occupied = new Set()
    for (const u of units) {
      if (u.f === 3) continue
      const key = [u.f, u.x, u.y].join(',')
      if (positions.has(u.e) || occupied.has(key)) return {}
      positions.set(u.e, u)
      occupied.add(key)
    }

    const board = [], bench = { units: [], items: [] }
    const items = new Map(this.#roster.items.map(it => [it.entityId, this.#item(it.chess)]))
    for (const c of this.#roster.chars) {
      const pos = positions.get(c.entityId)
      if (pos?.f !== 0) return {}
      positions.delete(c.entityId)
      const equipment = []
      for (const id of c.equips) {
        if (!items.has(id)) return {}
        equipment.push(items.get(id))
        items.delete(id)
      }
      const unit = { ...this.#operator(c.chess), equipment }
      const { x, y, d } = pos
      if (x >= 2 && x <= 5 && y >= 3 && y <= 9) {
        board.push({ ...unit, zone: 'board', col: y - 3, row: 5 - x, facing: facing[d] ?? null })
      } else if (reserve(pos)) {
        bench.units.push({ ...unit, zone: 'bench', col: y >= -9 ? 1 - y : null, row: 0 })
      } else return {}
    }
    for (const [id, item] of items) {
      const pos = positions.get(id)
      if (pos?.f !== 1) return {}
      positions.delete(id)
      const col = reserve(pos) && pos.y >= -6 ? Math.abs(pos.y) : null
      bench.items.push({ ...item, col })
    }
    if (positions.size) return {}
    board.sort((a, b) => a.row - b.row || a.col - b.col)
    bench.units.sort(byCol)
    bench.items.sort(byCol)
    return { board, bench }
  }

  #shelf(p, shelf) {
    // 战斗同步中仍可包含休整期货架。只在服务端明确进入休整后展示。
    if (this.phase?.code !== 3 || !this.funds) return
    const rows = p[shelf] === 0 ? [] : parseShop(p, shelf)
    if (!rows || new Set(rows.map(o => o.index)).size !== rows.length) return
    const offers = []
    for (const { chess, index, price, flag } of rows) {
      if (index > 5 || flag > 1) return
      const offer = { slot: index, price, locked: flag === 1 }
      if (this.#data.charIds.has(chess)) offers.push({ ...offer, kind: 'char', ...this.#operator(chess) })
      else if (this.#data.itemIds.has(chess)) offers.push({ ...offer, kind: 'item', ...this.#item(chess) })
      else return
    }
    return {
      state: offers.length === 3 && offers.every(o => o.price === 0) ? 'choice' : 'open',
      ...this.funds,
      offers: offers.sort((a, b) => a.slot - b.slot),
    }
  }

  #sync(p, shelf, table, end = p.length) {
    const { charIds, itemIds } = this.#data
    const contents = table && parsePlayerContents(p, shelf, charIds, itemIds)
    this.#roster = contents?.roster
    this.#layout = contents ? this.#positions(contents.units) : {}
    this.#pending = undefined
    this.hp = this.funds = this.#shop = undefined
    if (!table) return
    this.bondsConfirmed = true
    if (p[shelf - 11] !== 0 || p[shelf - 10] > 50) return
    this.hp = p[shelf - 10]
    const level = p[shelf - 8]
    if (level >= 1 && level <= 6) {
      this.funds = { money: p[shelf - 7], level, upgradeCost: level < 6 ? p[shelf - 6] : null }
      this.#shop = this.#shelf(p, shelf)
    }
    // 306/354 可能先列候选，当前指令有独立尾标。
    const tail = p.subarray(table.end, Math.min(end, table.end + 1200))
    const commands = parseCommandTokens(tail).filter(({ at, id }) => {
      const pos = at + id.length
      return at >= 2 && tail.readUInt16BE(at - 2) === id.length && pos + 13 <= tail.length &&
        tail[pos] === 1 && tail.readUInt32BE(pos + 4) === 0 && tail[pos + 8] === 1 && tail.readUInt32BE(pos + 9) === 1
    })
    if (commands.length === 1) this.strategyId = this.#data.skills.get(commands[0].id)?.bid
    return contents
  }

  #receive({ msg, dir, data: p }) {
    if (dir === 'c2s') {
      if (msg === 327 && this.#roster && this.phase?.code === 3) {
        const units = parseLayout(p)
        this.#pending = units && signature(units)
      }
      return
    }
    if (msg === 300) {
      const pool = parseChessLoadouts(p).find(g => g.seat === this.#seat)
      this.#loadCharacters(pool?.entries ?? [])
    } else if (msg === 302) {
      const phase = parseGamePhase(p)
      if (phase?.round !== this.#round) return
      this.phase = phase
      const players = parseTeamBondTables(p, this.#bonds)
      const mine = players.find(g => g.seat === this.#seat)
      // 302 表头人数与可定位的段数不一致时，不跨过缺失段查策略。
      // 下一席从货架前 12 字节的席号开始，席号前四字节仍属于上一条指令尾部。
      const next = players.find(g => g.shelf > mine?.shelf)
      const complete = p.length >= 13 && p.readUInt16BE(11) === players.length
      const contents = this.#sync(p, mine?.shelf, mine?.table, !complete ? 0 : next ? next.shelf - 12 : p.length)
      // 只供相邻两次本席同步核对。实体号跨局会复用，必须连同棋种、装备归属、位置和朝向逐项一致。
      if (complete && p[0] === this.#seat && this.funds && this.#layout.board?.length >= 3) {
        const { chars, items } = contents.roster
        this.syncKey = JSON.stringify([players.length, this.hp, this.funds.level,
          chars.map(c => [c.entityId, c.chess, ...c.equips]).sort(),
          items.map(i => [i.entityId, i.chess]).sort(), signature(contents.units)])
      }
    } else if (msg === 306 || msg === 354) {
      const shelf = msg === 306 ? 12 : 19
      if (p[shelf - 12] !== this.#seat || p[shelf - 9] !== this.#round) return
      this.#sync(p, shelf, parsePlayerBondTable(p, shelf, this.#bonds))
    } else if (msg === 379 && !this.bondsConfirmed) {
      this.bondsConfirmed = parseBattleBondTables(p, this.#bonds).some(g => g.seat === this.#seat)
    } else if (msg === 328 && this.#pending != null) {
      const receipt = parseLayoutReceipt(p, this.#bonds)
      if (receipt?.seat !== this.#seat || signature(receipt.units) !== this.#pending) return
      this.#pending = undefined
      this.#layout = this.#positions(receipt.units)
    }
  }

  project(frame, round) {
    this.syncKey = undefined
    if (round !== this.#round) {
      this.#round = round
      this.bondsConfirmed = false
      this.phase = this.hp = this.funds = this.#roster = this.#pending = this.#shop = undefined
      this.#layout = {}
    }
    this.#receive(frame)
    const closed = [4, 5, 6, 7, 8].includes(this.phase?.code)
    return { ...this.#layout, shop: closed ? { state: 'closed' } : this.#shop }
  }
}
