// 仅按雅雅本局、图鉴和玩家名单推导。所有排序使用副本。
import type { Catalog, MatchInfo, Operator, Lineup, CovenantGoal } from './api'

// 宿主没有单独的对局编号。记录识别时间和影响选人的局面，避免资金等无关推送打断保存。
export function starterContext(m: MatchInfo) {
  return JSON.stringify([
    m.source, m.recognizedAt, m.awaitingDetail, m.solo, m.mode?.id, m.bossId, m.economy?.round,
    m.strategyId, m.enemyTypes, m.covenants, m.bannedOperators, m.bansScanned, m.banGroups, m.customPicks,
  ])
}

export function availability(catalog: Pick<Catalog, 'covenants' | 'operators'>, m: MatchInfo, eliteId: string) {
  const states = new Map<string, boolean>()
  for (const c of m.covenants) states.set(c.id, !!states.get(c.id) || c.incomplete)
  const ready = m.source !== 'none' && !m.awaitingDetail && catalog.covenants.some((c) => c.id !== eliteId && states.has(c.id))
  const partial =
    !m.bansScanned ||
    m.banGroups.some((g) => !g.complete || g.slots.some((s) => !s.name || s.inferred)) ||
    catalog.covenants.some((c) => !states.has(c.id)) ||
    states.size !== m.covenants.length
  const excluded = new Set(m.bannedOperators)
  // 只用「确定自选编队」的本局结果，物资调配页和场上推测都不能确认本局选了谁。
  const custom = new Set(m.customPicks ? [...m.customPicks[5], ...m.customPicks[6]] : [])
  const available = (o: Operator) => !excluded.has(o.name) && !o.obtain && (!o.diy || custom.has(o.name))
  const pool = catalog.operators.filter(available)
  const names = new Set(pool.map((o) => o.name))
  const ids = (o: Operator) => [...new Set([...o.core, ...o.extra])]

  const bonds = catalog.covenants
    .filter((c) => states.has(c.id))
    .map((c) => {
      const ops = pool.filter((o) => ids(o).includes(c.id))
      const need = c.thresholds[0]
      const inc = !!states.get(c.id)
      const possible = need > 0 && ops.length >= need
      const blocked = inc && c.kind === 'core'
      return { c, need, ops, inc, possible, blocked, canStart: !blocked && possible }
    })
    .sort(
      (a, b) =>
        +b.canStart - +a.canStart ||
        +a.inc - +b.inc ||
        +b.possible - +a.possible ||
        b.ops.length - b.need - (a.ops.length - a.need) ||
        b.ops.length - a.ops.length,
    )
  const byId = new Map(bonds.map((b) => [b.c.id, b]))
  const ranks = new Map(bonds.map((b, i) => [b.c.id, i]))
  const rank = (id: string) => ranks.get(id) ?? Infinity
  // 先比较与目标的交集，再比较完整盟约覆盖。只对当前候选集计算一次排序键。
  function sortOps(list: Operator[], goals: CovenantGoal[] = []) {
    if (!ready) return list
    return list
      .map((o) => {
        const memberOf = ids(o)
        const complete = memberOf.filter((id) => states.get(id) === false).length
        const hits = goals.filter((g) => memberOf.includes(g.id)).length
        return { o, hits, complete, restricted: memberOf.length - complete, best: Math.min(...memberOf.map(rank)) }
      })
      .sort((a, b) => b.hits - a.hits || b.complete - a.complete || a.restricted - b.restricted || a.best - b.best || a.o.tier - b.o.tier)
      .map((x) => x.o)
  }

  for (const b of bonds) b.ops = sortOps(b.ops)

  // 每阶段都要能凑齐固定名单和「任 N 个」，分组内只看可选人数是否足够。
  function assess(l: Lineup) {
    const missing = new Set<string>()
    const key = new Set<string>()
    let shortage = 0,
      blocked = 0,
      limited = 0,
      spare = 0,
      relevant = false
    for (const part of [l, ...(l.stages ?? [])]) {
      for (const op of part.members) {
        relevant = true
        if (!names.has(op.name)) {
          missing.add(op.name)
          if (op.key) key.add(op.name)
        }
      }
      for (const group of part.groups ?? []) {
        relevant = true
        const n = new Set(group.members.filter((x) => names.has(x.name)).map((x) => x.name)).size
        shortage += Math.max(0, group.need - n)
      }
      for (const goal of part.goals) {
        relevant = true
        const b = byId.get(goal.id)
        // 绝技按精锐人数激活，没有原生盟约成员，不能按空名单否决收藏。
        const count = goal.id === eliteId ? pool.length : b?.ops.length ?? 0
        const need = b?.c.thresholds[goal.level - 1]
        if (!b || b.blocked || !need || count < need) blocked++
        else {
          if (b.inc) limited++
          if (goal.id !== eliteId) spare += Math.min(6, count - need)
        }
      }
    }
    const conflict = !relevant || !!(missing.size + shortage + blocked)
    const reason = !relevant
      ? '空阵容'
      : key.size
        ? '关键缺 ' + key.size
        : missing.size
          ? '名单缺 ' + missing.size
          : shortage
            ? '分组缺 ' + shortage
            : blocked
              ? '盟约待调整'
              : limited
                ? '部分受限'
                : '名单可用'
    return { conflict, reason, missing: key.size, gaps: shortage + missing.size + blocked, limited, spare }
  }
  return { ready, partial, bonds: bonds.filter((b) => b.c.id !== eliteId), rank, available, sortOps, assess }
}

// 不用当前目标加权。置顶只打破同等适配的平局，不写回收藏或设置。
export function rankLineups(
  plan: ReturnType<typeof availability>,
  lineups: Lineup[],
  pinned: string[],
  conditions: (l: Lineup) => { good: boolean }[],
) {
  if (!plan.ready) return []
  const pins = new Map(pinned.map((id, i) => [id, i]))
  return lineups
    .map((l) => {
      const a = plan.assess(l)
      const hits = conditions(l)
      const avoid = hits.some((h) => !h.good)
      return {
        ...a,
        l,
        fit: !a.conflict && !avoid,
        reason: avoid ? '条件不合' : a.reason,
        score: hits.reduce((s, h) => s + (h.good ? 60 : -150), 0) - a.limited * 100,
        pin: pins.get(l.id) ?? Infinity,
      }
    })
    .sort((a, b) => +b.fit - +a.fit || a.missing - b.missing || a.gaps - b.gaps || b.score - a.score || b.spare - a.spare || a.pin - b.pin)
}
