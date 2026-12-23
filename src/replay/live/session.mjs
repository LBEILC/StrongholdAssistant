import { LiveEngine, buildBanOptionView } from '../vendor/arknights-live/engine.ts'
import { loadChessData } from '../vendor/arknights-live/chess.ts'
import { parseDecisionPool, parseGamePhase } from '../vendor/arknights-live/parsers.ts'
import { detectVersionFromFrame } from '../vendor/arknights-live/version.ts'
import { Bytes } from './bytes.mjs'
import { OwnTable } from '../board.mjs'
import { SourceBridge } from '../bridge.mts'
import { project, roundOffset } from '../projection.mjs'
import { matchOpening, opening } from './opening.mjs'

// 只放行投影依赖的同步、回执、布阵请求和伤害上报。在此之前不取载荷。
function wanted({ dir, msg }) {
  return dir === 's2c' ? [300, 302, 306, 328, 354, 379].includes(msg)
    : dir === 'c2s' && (msg === 327 || msg === 341)
}

// 只在本席决策阶段使用服务端有序候选。装备付费与免费使用不同的模型特征。
function decision(p) {
  const pool = parseDecisionPool(p)
  if (!pool || ![3, 6].includes(pool.options.length)) return
  const event = pool.eventId ?? ''
  const family = /^(enemy_initial|bossInitial|bounty_hunter|hunter_band)_/.test(event) ? 'bounty'
    : /^(buff_select|hardbuff_select)_/.test(event) ? 'tactic'
      : event.startsWith('equip_free_') ? 'supply'
        : event.startsWith('artifact_paid_') ? 'shop' : undefined
  if (family) return { family, ids: pool.options }
}

class Match {
  bridge = new SourceBridge()
  sequence = 0
  roundStart = Infinity

  constructor(data) {
    this.data = data
    this.bridge.startMatch()
    this.writer = this.bridge.connect('passive')
  }

  push({ t, dir, msg, data: p }) {
    if (!Number.isSafeInteger(t) || t < 0 || t > 253402300799999) throw Error()
    if (msg === 300) {
      const { seat, version, sync, ...start } = opening(p, this.data)
      this.start = start
      this.seat = seat
      this.version = version
      this.startTime = t
      // 重连可能只有内嵌同步，单独交给引擎和本席投影。
      if (sync) return this.push({ t, dir: 's2c', msg: 302, data: sync })
    }
    if (roundOffset.has(msg)) {
      const round = p[roundOffset.get(msg)]
      if (!round || round > 15) throw Error()
      if (round < this.engine?.current.round) return
    }
    if (msg === 302) {
      if (!parseGamePhase(p)) throw Error()
      if (p[0] && this.seat && this.seat !== p[0]) throw Error()
      if (p[0]) this.seat = p[0]
    }
    // 306 可能在观战，不能用它认本席。版本只看业务证据，不按时间或最新版本猜。
    const frame = { t, dir, msg, data: p }
    if (msg !== 300) this.version ??= detectVersionFromFrame(frame, this.data)
    if (!this.seat || !this.version) return
    if (msg === 354 && (p[7] !== this.seat || this.engine?.current.round && p[10] !== this.engine.current.round)) return
    if (!this.engine) {
      const data = this.data.versions.get(this.version)
      this.engine = new LiveEngine({ ...data, versions: new Map([[this.version, data]]) }, this.seat, true)
      const pool = this.start?.pools.get(this.seat)
      this.table = new OwnTable(data, this.seat, pool?.entries)
      if (this.start) {
        this.header = this.start.header
        this.opening = matchOpening(this.start, data)
        this.table.strategyId = data.bands.get(pool?.band)?.id
        this.loading = this.start.loading
        if (this.start.bans) this.banPool = { source: 'battle', ...buildBanOptionView(this.start.bans, data) }
        this.start = undefined
      }
    }
    const before = this.engine.current.round
    if (msg !== 300) this.engine.push(frame)
    const state = this.engine.current
    if (state.mySeat !== this.seat) throw Error()
    if (state.round !== before) this.roundStart = t
    const inventory = msg !== 300 ? this.table.project(frame, state.round) : {}
    // 不同回合的帧可能有同一毫秒时间。增量不能把上一回合的整张表带回来。
    const covenants = this.table.bondsConfirmed ? state.covenants : []
    const reading = project({ ...state, ...this.header, banPool: this.banPool, covenants }, this.roundStart)
    Object.assign(reading.values, inventory)
    const { phase, hp, funds, strategyId } = this.table
    if (phase?.code !== 2) this.decision = undefined
    else if (msg === 302) this.decision = p[0] === this.seat ? decision(p) : undefined
    // 在内置页保留跨批次的回合起始读数，避免一次合并买卖后把余款当成初始资金。
    if (state.round !== before) {
      const observed = state.round === before + 1 && (before > 0 || this.loading)
      this.startMoney = observed && phase?.phase === 'prep' ? funds?.money : undefined
    }
    this.writer.publish({
      sequence: ++this.sequence, eventTime: t, round: state.round || null,
      gameVersion: this.version, ...reading,
    })
    const snapshot = this.bridge.snapshot()
    // 只扩展正式脚本的证据，保留离线字段和无叠层盟约的未知层数。
    const levels = covenants.filter(c => c.source === 'server' && c.syncedAt >= this.roundStart)
      .map(c => ({ id: c.id.replace(/Ship$/, ''), level: c.tier }))
    snapshot.fields.live = {
      source: 'passive', valid: true, confirmation: 'server',
      value: {
        ...this.opening, strategyId, phase: phase?.phase, hp, decision: this.decision,
        funds: funds && { ...funds, startMoney: this.startMoney },
        levels: levels.length ? levels : undefined,
      },
    }
    return snapshot
  }
}

const tables = loadChessData('')
let match, matchId = 1, sequence = 0, signature, changed, invalid = false

// 只按业务变化推进。帧序和时间不参与去重，同批后续重复帧不抹去之前的变化。
function publish({ status, gameVersion = null, round = null, eventTime = null, fields = {} }) {
  const state = { matchId, mode: 'passive', status, gameVersion, round, fields }
  const key = JSON.stringify(state)
  if (key === signature) return
  signature = key
  changed = { ...state, sequence: ++sequence, eventTime }
}

function clear(status = 'waiting') {
  if (match) matchId++
  match = undefined
  invalid = status === 'invalid'
  publish({ status })
}

function start() {
  clear()
  match = new Match(tables)
}

// 一个空白页只供一条来源使用。显式清退后允许下一局使用独立时间轴。
globalThis.saLive = batch => {
  changed = null
  if (batch === null) {
    if (signature) clear()
    return changed
  }
  try {
    if (!Array.isArray(batch)) throw Error()
    if (!batch.length) return null
    if (!match && !invalid) start()
    for (const frame of batch) {
      if (!wanted(frame)) continue
      // 损坏的一局不能被随后的旧同步重新激活。等待宿主清退或新的开局。
      if (invalid) {
        if (frame.msg !== 300) continue
        start()
      }
      if (frame.t < match.startTime) continue
      if (frame.msg === 300) {
        if (match.startTime !== undefined && frame.t === match.startTime) continue
        if (match.start || match.engine) start()
      }
      const { t, dir, msg } = frame
      const snapshot = match.push({ t, dir, msg, data: Bytes.decode(frame.data) })
      if (snapshot) publish(snapshot)
    }
  } catch {
    clear('invalid')
  }
  return changed
}
