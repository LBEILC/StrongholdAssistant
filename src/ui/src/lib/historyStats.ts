import type { MatchRecord, SklandRecord } from './api/types'

/** 结果文字：通关 / 8 回合中断 / 开局中断（游戏里显示「[8] 模拟中断」） */
export const resultText = (s: SklandRecord) => (s.success == null ? '没有结果' : s.success ? '通关' : s.passRound == null ? '中断' : s.passRound ? `${s.passRound} 回合中断` : '开局中断')

export type RangeId = '7' | '30' | 'all'
export type ModeId = 'all' | 'MULTI' | 'SINGLE'

export interface Stats {
  total: number
  wins: number
  bossKills: number | null
  hiddenKills: number | null
  durationMs: number | null
  coverage: string[]
  strategies: { id: string; n: number; wins: number }[]
  /** 常用盟约：叠层局数、其中的通关局数、最高层数 */
  covenants: { id: string; n: number; wins: number; bestLayer: number }[]
  operators: { id: string; n: number; wins: number }[]
  /** 最近 20 局，旧到新 */
  trend: SklandRecord[]
}

// 同局同盟约只取最高层。明确的 0 层有意义，缺失值不参与平均。
function layersOf(s: SklandRecord, layerable: ReadonlySet<string>) {
  const layers = new Map<string, number>()
  for (const { id, layer } of s.covenants)
    if (layerable.has(id) && layer != null && layer >= 0)
      layers.set(id, Math.max(layers.get(id) ?? 0, layer))
  return layers
}

/** 全部取每局最高层，指定盟约只看含它的局。最近十局中的空缺保留位置。 */
export function layerTrend(rs: SklandRecord[], layerable: ReadonlySet<string>, covenantId = 'all') {
  const counts = new Map<string, number>()
  for (const s of rs)
    for (const id of new Set(s.covenants.map((c) => c.id).filter((id) => layerable.has(id))))
      counts.set(id, (counts.get(id) ?? 0) + 1)
  const options = [...counts].sort(([a, n], [b, m]) => m - n || a.localeCompare(b)).map(([id]) => id)
  const games = covenantId === 'all' ? rs : rs.filter((s) => s.covenants.some((c) => c.id === covenantId))
  const points = games.slice(-10).map((s) => {
    let layer: number | null = null
    let topId: string | null = null
    for (const [id, value] of layersOf(s, layerable))
      if ((covenantId === 'all' || id === covenantId) && (layer === null || value > layer)) {
        layer = value
        topId = id
      }
    return { time: recordTime(s), layer, result: resultText(s), topId }
  })
  const values = points.flatMap((p) => p.layer == null ? [] : [p.layer])
  const average = values.length ? values.reduce((n, v) => n + v, 0) / values.length : null
  return { options, points, average }
}

export const recordTime = (s: SklandRecord) => s.time ?? s.startTime

export function durationMs(s: SklandRecord) {
  if (!s.time || !s.startTime) return null
  const ms = Date.parse(s.time) - Date.parse(s.startTime)
  return ms >= 0 ? ms : null
}

// 先按毫秒累加，展示时再换算。不到一分钟也保留秒数。
export function durationText(ms: number | null) {
  if (ms === null) return '—'
  const mins = Math.floor(ms / 60000)
  if (!mins) return `${Math.floor(ms / 1000)} 秒`
  if (mins < 60) return `${mins} 分`
  return `${Math.floor(mins / 60)} 时 ${mins % 60} 分`
}

function totals(rs: SklandRecord[]) {
  const times = rs.map(durationMs).filter((ms) => ms !== null)
  const reported = rs.filter((s) => s.bossesRecorded || s.bosses.length)
  const bosses = reported.flatMap((s) => s.bosses)
  const known = bosses.filter((b) => b.killed != null)
  const killed = known.filter((b) => b.killed)
  const identified = killed.filter((b) => b.hidden != null)
  const hasResult = known.length > 0 || reported.some((s) => !s.bosses.length)
  const coverage: string[] = []
  if (reported.length && reported.length < rs.length) coverage.push(`首领记录 ${reported.length}/${rs.length} 局`)
  if (known.length < bosses.length) coverage.push(`已知结果 ${known.length}/${bosses.length} 名首领`)
  if (identified.length < killed.length) coverage.push(`已知是否隐秘 ${identified.length}/${killed.length} 次击杀`)
  if (times.length && times.length < rs.length) coverage.push(`时长 ${times.length}/${rs.length} 局`)
  return {
    bossKills: hasResult ? killed.length : null,
    hiddenKills: hasResult && (!killed.length || identified.length) ? identified.filter((b) => b.hidden).length : null,
    durationMs: times.length ? times.reduce((total, ms) => total + ms, 0) : null,
    coverage,
  }
}

/** 当前模式 / 时间范围里有结果（对上了森空岛战绩）的局 */
export function results(records: MatchRecord[], mode: ModeId, range: RangeId) {
  const since = range === 'all' ? -Infinity : Date.now() - Number(range) * 86400_000
  const stamp = (s: SklandRecord) => recordTime(s) ? Date.parse(recordTime(s)!) : -Infinity
  return records
    .flatMap((r) => (typeof r.skland?.success === 'boolean' ? [r.skland] : []))
    .filter((s) => (mode === 'all' || s.mode === mode) && stamp(s) >= since)
    .sort((a, b) => stamp(a) - stamp(b))
}

/** 只算有结果（对上了森空岛战绩）的局 */
export function stats(rs: SklandRecord[], layerable: ReadonlySet<string>): Stats {
  const group = (keys: (s: SklandRecord) => string[]) => {
    const m = new Map<string, { id: string; n: number; wins: number }>()
    for (const s of rs)
      for (const id of new Set(keys(s))) {
        const g = m.get(id) ?? m.set(id, { id, n: 0, wins: 0 }).get(id)!
        g.n++
        if (s.success) g.wins++
      }
    return [...m.values()].sort((a, b) => b.n - a.n || b.wins - a.wins)
  }
  const covenants = new Map<string, { id: string; n: number; wins: number; bestLayer: number }>()
  for (const s of rs) {
    for (const [id, layer] of layersOf(s, layerable)) {
      if (!layer) continue
      const g = covenants.get(id) ?? covenants.set(id, { id, n: 0, wins: 0, bestLayer: 0 }).get(id)!
      g.n++
      if (s.success) g.wins++
      g.bestLayer = Math.max(g.bestLayer, layer)
    }
  }
  return {
    total: rs.length,
    wins: rs.filter((s) => s.success).length,
    ...totals(rs),
    strategies: group((s) => (s.strategyId ? [s.strategyId] : [])).slice(0, 8),
    covenants: [...covenants.values()].sort((a, b) => b.n - a.n || b.bestLayer - a.bestLayer || b.wins - a.wins).slice(0, 8),
    operators: group((s) => s.operators.map((o) => o.id)).slice(0, 20),
    trend: rs.filter((r) => r.passRound != null).slice(-20),
  }
}

export const pct = (wins: number, n: number) => (n ? `${Math.round((wins / n) * 100)}%` : '—')
