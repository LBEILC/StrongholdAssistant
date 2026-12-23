import type { MatchInfo, ReplayTable, ShopAdvice } from './api/types'

type Stock = Extract<ReplayTable['shop'], { offers: unknown }>

// 本席事件可能先于 match 的回读到达。只在同一张普通货架展示，买人必须能对上商品。
export function liveAdvice(table: ReplayTable | undefined, advice: ShopAdvice | null) {
  if (!advice || table?.shop?.state !== 'open' ||
      advice.liveMatchId !== table.matchId || advice.liveSequence !== table.sequence) return null
  const a = advice.action
  if (a?.kind === 'buy' && !table.shop.offers.some(o =>
    o.slot === a.shopSlot && o.kind === 'char' && o.charId && o.charId === a.targetId)) return null
  return advice
}

export function shopMark(marks: MatchInfo['liveShopMarks'], slot: number): 'key' | 'tracked' | 'pickable' | null {
  const mark = marks?.find(m => m.slot === slot)
  return mark?.tracked ? mark.key ? 'key' : 'tracked' : mark?.secondary ? 'pickable' : null
}

// 调度中心 1 / 2–3 / 4–6 级对应 4 / 5 / 6 格。保留服务端槽号，包括购买后的空位。
export function replaySlots(shop: Stock) {
  const count = shop.state === 'choice' ? 3 : shop.level >= 4 ? 6 : shop.level >= 2 ? 5 : 4
  const slots = Array<Stock['offers'][number] | undefined>(count).fill(undefined)
  for (const offer of shop.offers) slots[offer.slot] = offer
  return slots
}
