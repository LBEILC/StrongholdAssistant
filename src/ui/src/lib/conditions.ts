// 阵容适用条件（SA-36，v1.4.0）：玩家给阵容标「适合 / 不适合」的地图、首领、特训敌人，和「需要 / 被禁更好」的盟约。
// 本局页、我的阵容据此在卡片上标注，并参与排序。本局还没认出的维度不判断
import { app } from './state.svelte'
import { field } from './field.svelte'
import type { Lineup, LineupCondition } from './api'

export const COND_KINDS: { value: LineupCondition['kind']; label: string }[] = [
  { value: 'map', label: '地图' },
  { value: 'boss', label: '首领' },
  { value: 'enemyType', label: '特训敌人' },
  { value: 'covenant', label: '盟约' },
]

/** 条件对象的名字 */
export function condName(c: LineupCondition) {
  if (c.kind === 'map') return app.catalog.maps.find((x) => x.id === c.id)?.name ?? c.id
  if (c.kind === 'boss') return app.catalog.bosses.find((x) => x.id === c.id)?.name ?? c.id
  if (c.kind === 'enemyType') return app.catalog.enemyTypes.find((x) => x.code === c.id)?.name ?? c.id
  return app.cov(c.id).name
}

/** 编辑器里一条条件的写法：「适合 宫殿」「需要 卡西米尔」 */
export const condVerb = (c: Pick<LineupCondition, 'kind' | 'fit'>) => (c.kind === 'covenant' ? (c.fit ? '需要' : '被禁更好') : c.fit ? '适合' : '不适合')

export type CondHit = { good: boolean; text: string }

/** 本局对上的条件：good 为加分，否则减分。没对上、本局还不知道的不列 */
export function conditionHits(l: Lineup): CondHit[] {
  const m = app.match
  const mapId = field.state?.mapId ?? null
  const known = m.source !== 'none'
  return (l.conditions ?? []).flatMap((c): CondHit[] => {
    const name = condName(c)
    if (c.kind === 'map') return mapId === c.id ? [{ good: c.fit, text: `${c.fit ? '适合' : '不适合'}${name}` }] : []
    if (c.kind === 'boss') return m.bossId === c.id ? [{ good: c.fit, text: `${c.fit ? '适合' : '不适合'}${name}` }] : []
    if (c.kind === 'enemyType') return m.enemyTypes.includes(c.id) ? [{ good: c.fit, text: `${c.fit ? '适合' : '不适合'}${name}` }] : []
    if (!known) return []
    const mc = app.matchCovenant(c.id)
    const usable = !!mc && !mc.incomplete
    if (c.fit) return [usable ? { good: true, text: `${name}可用` } : { good: false, text: mc ? `${name}被禁` : `本局无${name}` }]
    return usable ? [] : [{ good: true, text: mc ? `${name}被禁` : `本局无${name}` }]
  })
}

/**
 * 排序用的本局适合度，越小越好：原有的禁用惩罚（lineupPenalty）+ 条件。
 * 不合适的一条 +150（重于一个目标盟约不完整），合适的一条 −60；名单大半被禁（+1000）仍然垫底
 */
export function fitPenalty(l: Lineup) {
  return app.lineupPenalty(l) + conditionHits(l).reduce((s, h) => s + (h.good ? -60 : 150), 0)
}
