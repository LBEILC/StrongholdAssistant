// 游戏版本改动（434）：图鉴「版本」子页和换版本后弹一次的「本版改动」共用。
// 数据是 431 的 share-versions.json（update-gamedata.ps1 换版本时自动追加），从 2.7.91 开始记。
import log from './share-versions.json'
import type { CatalogDiff, Change, GameVersion, GameVersionChanges } from './share-version'

/** 新的在前 */
export const gameVersions = ([...log.versions] as GameVersion[]).reverse()

/** 一名干员在这一版的全部变化：档位、效果、盟约合成一条 */
export type OpChange = { name: string; tier?: Change<number>; effect?: Change<string>; covenant?: Change<string[]> }
export function opChanges(c: GameVersionChanges): OpChange[] {
  const out = new Map<string, OpChange>()
  const at = (name: string) => out.get(name) ?? out.set(name, { name }).get(name)!
  for (const x of c.tier) at(x.name).tier = x
  for (const x of c.effect) at(x.name).effect = x
  for (const x of c.covenant) at(x.name).covenant = x
  return [...out.values()]
}

/** 去掉上游富文本标记（<$ba.stun>晕眩</> → 晕眩），图鉴目录生成时也是这样去的 */
export const plain = (s: string) => s.replace(/<\$[^>]*>|<\/>/g, '')

/** 目录类（装备、策略、首领、敌人）的条目数 */
export const diffCount = (d: CatalogDiff) => d.added.length + d.removed.length + d.changed.length

export const CATALOGS = [
  { key: 'equipment', label: '装备' },
  { key: 'strategies', label: '策略' },
  { key: 'bosses', label: '首领' },
  { key: 'enemies', label: '敌人' },
] as const

/** 卡头摘要：只列有改动的类别 */
export function summary(c: GameVersionChanges) {
  return [
    { label: '进池', n: c.added.length },
    { label: '出池', n: c.removed.length },
    { label: '干员改动', n: opChanges(c).length },
    { label: '盟约', n: c.covenants.length },
    ...CATALOGS.map((x) => ({ label: x.label, n: diffCount(c[x.key]) })),
  ].filter((x) => x.n)
}

/** 上次看过的游戏版本记在本机；换了版本（含第一次装）就弹一次 */
const SEEN_KEY = 'stronghold.seenGameVersion'
export function unseenGameVersion(): GameVersion | null {
  const v = gameVersions[0]
  if (!v.changes) return null
  let seen: string | null = null
  try {
    seen = localStorage.getItem(SEEN_KEY)
  } catch {}
  return seen === v.client ? null : v
}
export function markGameVersionSeen() {
  try {
    localStorage.setItem(SEEN_KEY, gameVersions[0].client)
  } catch {}
}
