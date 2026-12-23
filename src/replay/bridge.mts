export type Mode = 'passive' | 'screenshot'
export type Source = Mode | 'manual' | 'unknown'
type Failure = 'disconnected' | 'incompatible' | 'invalid'
type Confirmation = 'server' | 'reported' | 'observed' | 'manual' | 'unknown'

type Piece = { chessId: string; elite: boolean }
type Operator = Piece & { charId: string | null; tier: number | null }
type Unit = Operator & { equipment: Piece[] }
type Offer = ({ kind: 'char' } & Operator | { kind: 'item' } & Piece) & {
  slot: number; price: number; locked: boolean
}

export interface Values {
  opening: { modeId: string; mapId: string }
  banOptions: string[][]
  bans: string[]
  enemies: { scope: 'team' | 'local'; items: { id: string; name: string; count: number }[] }
  layers: { id: string; layers: number }[]
  damage: number
  board: (Unit & { zone: 'board'; col: number; row: number; facing: 'up' | 'right' | 'down' | 'left' | null })[]
  bench: {
    units: (Unit & { zone: 'bench'; col: number | null; row: 0 })[]
    items: (Piece & { col: number | null })[]
  }
  shop: { state: 'closed' } | {
    state: 'open' | 'choice'; money: number; level: number; upgradeCost: number | null; offers: Offer[]
  }
}

type Key = keyof Values
const roundKeys: Key[] = ['enemies', 'layers', 'damage', 'board', 'bench', 'shop']
const keys: Key[] = ['opening', 'banOptions', 'bans', ...roundKeys]

// 一次输入是选定来源的完整有效视图。缺项即未知，不从上次输入或另一模式补值。
export interface Reading {
  sequence: number
  eventTime: number
  round: number | null
  gameVersion?: string
  values: Partial<Values>
  damageEvidence?: 'reported' | 'settlement'
}

interface Field<T> {
  source: Source
  valid: boolean
  confirmation: Confirmation
  value: T | null
}

type Fields = { [K in Key]: Field<Values[K]> }

export class SourceBridge {
  #mode: Mode
  #save: (mode: Mode) => void
  #matchId = 0
  #generation = 0
  #status: 'waiting' | 'ready' | Failure = 'waiting'
  #reading?: Reading
  #eventTime: number | null = null
  #manual: Partial<Values> = {}
  #manualRound: number | null = null

  constructor(mode: Mode = 'passive', save: (mode: Mode) => void = () => {}) {
    this.#mode = mode
    this.#save = save
  }

  get mode() { return this.#mode }

  #reset(status: 'waiting' | Failure, at: number | null) {
    this.#generation++
    this.#reading = undefined
    this.#status = status
    this.#eventTime = at
  }

  startMatch() {
    this.#matchId++
    this.#manual = {}
    this.#manualRound = null
    this.#reset('waiting', null)
  }

  select(mode: Mode) {
    if (mode !== 'passive' && mode !== 'screenshot') throw Error('未知来源')
    if (mode === this.#mode) return
    this.#save(mode)
    this.#mode = mode
    this.#reset('waiting', null)
  }

  // 采集开始时绑定一次。切换再切回、换局或失联后，旧回调全部失效。
  connect(mode: Mode) {
    if (mode !== this.#mode) return null
    const generation = ++this.#generation
    return {
      active: () => generation === this.#generation,
      publish: (next: Reading) => {
        if (generation !== this.#generation) return false
        const last = this.#reading
        if (last && (next.sequence <= last.sequence ||
          (last.round !== null && (next.round === null || next.round < last.round)))) return false
        if (this.#manualRound !== null && next.round !== null && next.round !== this.#manualRound) {
          if (next.round < this.#manualRound) return false
          for (const key of roundKeys) delete this.#manual[key]
          this.#manualRound = null
        }
        this.#reading = next
        this.#eventTime = next.eventTime
        // 记录头未给版本时，最初几帧还不能投影业务值。保留时序，等待版本确认。
        this.#status = mode === 'passive' && !next.gameVersion && !Object.keys(next.values).length
          ? 'waiting' : 'ready'
        return true
      },
      fail: (reason: Failure, at: number | null) => {
        if (generation === this.#generation) this.#reset(reason, at)
      },
    }
  }

  // null 撤销修正。空名单和实报零值都可显式保留。
  correct<K extends Key>(key: K, value: Values[K] | null, at: number) {
    if (value === null) {
      delete this.#manual[key]
    } else {
      if (roundKeys.includes(key)) {
        const round = this.#reading?.round ?? this.#manualRound
        if (round === null) throw Error('尚未确定回合')
        this.#manualRound = round
      }
      this.#manual[key] = value
    }
    if (!roundKeys.some(k => k in this.#manual)) this.#manualRound = null
    this.#eventTime = at
  }

  #field<K extends Key>(key: K): Field<Values[K]> {
    const manual = this.#manual[key]
    if (manual !== undefined) return { source: 'manual', valid: true, confirmation: 'manual', value: manual }
    const reading = this.#reading
    const value = reading?.values[key]
    if (value == null || (roundKeys.includes(key) && !reading?.round)) {
      return { source: 'unknown', valid: false, confirmation: 'unknown', value: null }
    }
    const confirmation = this.#mode === 'screenshot' ? 'observed'
      : key === 'damage' && reading?.damageEvidence !== 'settlement' ? 'reported' : 'server'
    return { source: this.#mode, valid: true, confirmation, value }
  }

  snapshot() {
    const reading = this.#reading
    return {
      matchId: this.#matchId, mode: this.#mode, status: this.#status,
      round: reading?.round ?? this.#manualRound, gameVersion: reading?.gameVersion ?? null,
      sequence: reading?.sequence ?? null, eventTime: this.#eventTime,
      fields: Object.fromEntries(keys.map(key => [key, this.#field(key)])) as Fields,
    }
  }
}
