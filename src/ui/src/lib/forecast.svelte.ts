// 定向检索预测（SA-37，v1.4.0）：寻呼模块、简易通讯机按干员的第一盟约给人，伊桑售出时按当前人数最多的盟约给人。
// 规则：有这个盟约、不高于调度中心等级、可招募（排除策略赠送和已出池）、本局没被禁；自选干员只算本局选了的。
// 一个都没有时给同名干员，不受等级限制。概率按候选里每人等可能估算（游戏没公开权重）
import { app } from './state.svelte'
import { diyPool } from './roster.svelte'
import type { Operator } from './api'

/** 干员的第一盟约：有核心盟约取第一个核心，否则取第一个附加 */
export const firstCovenant = (o: Operator) => o.core[0] ?? o.extra[0] ?? null

export function searchPool(cov: string, level: number, exclude?: string): Operator[] {
  const diy = diyPool()
  return app.catalog.operators
    .filter(
      (o) =>
        (o.core.includes(cov) || o.extra.includes(cov)) &&
        o.tier <= level &&
        !o.obtain &&
        (!o.diy || (diy?.from === 'match' && diy.names.has(o.name))) &&
        !app.banned.has(o.name) &&
        o.name !== exclude,
    )
    .sort((a, b) => a.tier - b.tier)
}

/** 概率写成百分比：不到 1% 写「<1%」 */
export const pct = (p: number) => (p >= 1 ? '100%' : p < 0.01 ? '<1%' : `${Math.round(p * 100)}%`)

/** 调度中心等级：手选的值在这次运行里记住；读到商店等级时由组件同步过来（SearchForecast 的 $effect） */
export const forecastLevel = $state({ value: 3 })
