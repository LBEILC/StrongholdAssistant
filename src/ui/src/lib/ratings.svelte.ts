// 社区评分（SA-7，v1.4.0）：图鉴显示广场 /rate 的干员、装备评分。
// 第一次打开图鉴或详情时才联网，先用本机缓存（6 小时内不再问），不在启动时请求；失败就不显示，不打扰。
import { PLAZA } from './plaza.svelte'
import type { RatingKind, RatingSummary } from '../../../plaza/shared/api'

const KEY = 'stronghold.ratings'
const TTL = 6 * 3600_000
type Cache = { at: number; operator: RatingSummary[]; equipment: RatingSummary[] }

function readCache(): Cache | null {
  try {
    return JSON.parse(localStorage.getItem(KEY) ?? 'null')
  } catch {
    return null
  }
}

class Ratings {
  operator = $state.raw(new Map<string, RatingSummary>())
  equipment = $state.raw(new Map<string, RatingSummary>())
  private started = false

  private apply(c: Cache) {
    this.operator = new Map(c.operator.map((x) => [x.name, x]))
    this.equipment = new Map(c.equipment.map((x) => [x.name, x]))
  }

  /** 图鉴、详情打开时调用；重复调用无副作用 */
  load() {
    if (this.started) return
    this.started = true
    const cache = readCache()
    if (cache) this.apply(cache)
    if (cache && Date.now() - cache.at < TTL) return
    void this.fetch()
  }

  private async fetch() {
    try {
      const get = async (kind: RatingKind) => {
        const r = await fetch(`${PLAZA}/api/public/ratings?kind=${kind}`)
        if (!r.ok) throw new Error(String(r.status))
        return ((await r.json()) as { items: RatingSummary[] }).items
      }
      const [operator, equipment] = await Promise.all([get('operator'), get('equipment')])
      const c = { at: Date.now(), operator, equipment }
      this.apply(c)
      try {
        localStorage.setItem(KEY, JSON.stringify(c))
      } catch {
        /* 存不下就下次再问 */
      }
    } catch {
      /* 连不上广场时不显示评分 */
    }
  }

  get(kind: RatingKind, name: string) {
    return (kind === 'operator' ? this.operator : this.equipment).get(name)
  }

  /** 广场评分页，带上目标 */
  url(kind: RatingKind, name: string) {
    return `${PLAZA}/rate?${kind === 'equipment' ? 'kind=equipment&' : ''}name=${encodeURIComponent(name)}`
  }
}

export const ratings = new Ratings()
