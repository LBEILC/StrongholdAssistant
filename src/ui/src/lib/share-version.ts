// 阵容码跨游戏版本（431）：码的数据指纹 → 游戏版本，以及从那个版本到当前，这份阵容里哪些干员、盟约变了。
// 宿主导入、广场网站、广场服务端共用这一份数据和判断。
//
// share-versions.json 由 scripts/update-gamedata.ps1 每次换游戏版本时自动追加，旧 → 新：
//   client：客户端版本（上游提交说明里的 Client:x.y.zz）；fingerprints：这个版本下出现过的数据指纹（同版本只追加数据会有多个）；
//   changes：相对上一条的变化，第一条没有。
// 同一游戏版本内的指纹互相导入不算换版本，不提示。
import type { CovenantGoal, LineupMember } from './api'
import log from './share-versions.json'

/** 一名干员从旧到新的变化（效果是普通状态的特质说明，多条用「；」连起来） */
export type Change<T> = { name: string; from: T; to: T }
export type FieldChange = { label: string; from: string; to: string }
export type CatalogDiff = {
  added: string[]
  removed: string[]
  changed: { name: string; fields: FieldChange[] }[]
}
export type CovenantTier = { condition: string; text: string }
export type GameVersionChanges = {
  /** 进池 */
  added: string[]
  /** 出池 */
  removed: string[]
  /** 特质效果改了（不含只是界面占位符不同的） */
  effect: Change<string>[]
  /** 盟约归属变了（核心 + 附加，按游戏里的顺序） */
  covenant: Change<string[]>[]
  /** 盟约本身的效果数值或说明改了 */
  covenants: { id: string; name: string; from: CovenantTier[]; to: CovenantTier[] }[]
  tier: Change<number>[]
  equipment: CatalogDiff
  strategies: CatalogDiff
  bosses: CatalogDiff
  enemies: CatalogDiff
}
export type GameVersion = { client: string; season: string; date: string; fingerprints: string[]; changes?: GameVersionChanges }

const versions: GameVersion[] = log.versions

/** 当前数据的游戏版本 */
export const currentGameVersion = versions[versions.length - 1].client
/** 当前游戏版本的更新日期（YYYY-MM-DD）；我的阵容「管理」里按它挑出更新前保存的阵容（435） */
export const currentGameVersionDate = versions[versions.length - 1].date

/** 指纹对应的最近游戏版本；不在记录里（更早的赛季）返回 null */
export function gameVersionOf(fp: number) {
  const hex = fp.toString(16).padStart(4, '0')
  for (let i = versions.length - 1; i >= 0; i--)
    if (versions[i].fingerprints.includes(hex)) return versions[i].client
  return null
}

/** 导入提示：这份阵容在 from 版本之后受影响的内容，只列阵容里用到的；同版本或没有受影响的返回 null */
export type VersionNotice = {
  from: string
  to: string
  removed: string[]
  effect: Change<string>[]
  covenant: Change<string[]>[]
  covenants: { id: string; name: string }[]
}

type LineupLike = {
  goals: CovenantGoal[]
  members: LineupMember[]
  stages?: { goals: CovenantGoal[]; members: LineupMember[]; groups?: { members: LineupMember[] }[] }[]
  groups?: { members: LineupMember[] }[]
}

export function versionNotice(from: string | null, lineup: LineupLike): VersionNotice | null {
  const i = versions.findIndex((v) => v.client === from)
  if (!from || i < 0 || from === currentGameVersion) return null
  const parts = [lineup, ...(lineup.stages ?? [])]
  const names = new Set(parts.flatMap((p) => [...p.members, ...(p.groups ?? []).flatMap((g) => g.members)]).map((m) => m.name))
  const goals = new Set(parts.flatMap((p) => p.goals.map((g) => g.id as string)))
  // 跨了几个版本时合并：同一名干员取最早的旧值、最新的新值
  const merge = <T,>(list: Change<T>[]) => {
    const out = new Map<string, Change<T>>()
    for (const c of list) if (names.has(c.name)) out.set(c.name, { ...c, from: out.get(c.name)?.from ?? c.from })
    return [...out.values()]
  }
  const later = versions.slice(i + 1).map((v) => v.changes!)
  const n: VersionNotice = {
    from,
    to: currentGameVersion,
    removed: [...new Set(later.flatMap((c) => c.removed))].filter((x) => names.has(x)),
    effect: merge(later.flatMap((c) => c.effect)),
    covenant: merge(later.flatMap((c) => c.covenant)),
    covenants: [...new Map(later.flatMap((c) => c.covenants).filter((x) => goals.has(x.id)).map((x) => [x.id, x])).values()],
  }
  return n
}

/** 提示里有没有要核对的内容 */
export const affected = (n: VersionNotice) => n.removed.length + n.effect.length + n.covenant.length + n.covenants.length > 0
