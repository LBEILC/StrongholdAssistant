// Tips（436）在网站上用的小工具：对象的名字和图片、旧版本判断、「之后改过」。和助手 src/ui/src/lib/tips.svelte.ts 的同名函数一致。
import raw from '../../../ui/src/lib/mock/catalog.json'
import { currentGameVersion } from '../../../ui/src/lib/share-version'
import { gameVersions } from '../../../ui/src/lib/game-versions'
import type { TipKind, TipTarget } from './api'
import { asset, cov, strategy } from './data'

const c = raw as unknown as {
  operators: { name: string }[]
  equipment: { name: string }[]
  covenants: { id: string; name: string }[]
  bosses: { id: string; name: string }[]
  enemies: { id: string; name: string; level: string }[]
  strategies: { id: string; name: string }[]
}

export const KIND_LABEL: Record<TipKind, string> = { pitfall: '踩坑', trick: '技巧' }
export const TARGET_LABEL: Record<TipTarget['kind'], string> = { operator: '干员', equipment: '装备', covenant: '盟约', boss: '首领', enemy: '敌人', strategy: '策略' }
export const MAX_TEXT = 300
export const MAX_TARGETS = 3

export function targetName(t: TipTarget) {
  switch (t.kind) {
    case 'operator':
    case 'equipment':
      return t.id
    case 'covenant':
      return cov(t.id).name
    case 'boss':
      return c.bosses.find((x) => x.id === t.id)?.name ?? t.id
    case 'enemy':
      return c.enemies.find((x) => x.id === t.id)?.name ?? t.id
    case 'strategy':
      return strategy(t.id)?.name ?? t.id
  }
}

export function targetExists(t: TipTarget) {
  const list: { id?: string; name: string }[] = { operator: c.operators, equipment: c.equipment, covenant: c.covenants, boss: c.bosses, enemy: c.enemies, strategy: c.strategies }[t.kind]
  return list.some((x) => (t.kind === 'operator' || t.kind === 'equipment' ? x.name : x.id) === t.id)
}

export function targetImage(t: TipTarget) {
  switch (t.kind) {
    case 'operator':
      return asset.operator(t.id)
    case 'equipment':
      return asset.equipment(t.id)
    case 'covenant':
      return asset.bond(t.id)
    case 'strategy':
      return asset.strategy(t.id)
    case 'boss':
      return `/assets/data/bosses/${t.id}.webp`
    case 'enemy':
      return `/assets/data/enemies/${t.id}.webp`
  }
}

/** 写 Tip 时挂对象的候选：干员、装备、盟约、首领、策略、敌人（首领级敌人只算首领） */
export const allTargets: TipTarget[] = [
  ...c.operators.map((x) => ({ kind: 'operator' as const, id: x.name })),
  ...c.equipment.map((x) => ({ kind: 'equipment' as const, id: x.name })),
  ...c.covenants.map((x) => ({ kind: 'covenant' as const, id: x.id })),
  ...c.bosses.map((x) => ({ kind: 'boss' as const, id: x.id })),
  ...c.strategies.map((x) => ({ kind: 'strategy' as const, id: x.id })),
  ...c.enemies.filter((x) => x.level !== 'BOSS').map((x) => ({ kind: 'enemy' as const, id: x.id })),
]

export const sameTarget = (a: TipTarget, b: TipTarget) => a.kind === b.kind && a.id === b.id
export const targetParam = (t: TipTarget) => `${t.kind}:${t.id}`
export function parseTarget(s: string | null): TipTarget | null {
  const i = s?.indexOf(':') ?? -1
  if (!s || i < 0) return null
  const kind = s.slice(0, i) as TipTarget['kind']
  return kind in TARGET_LABEL ? { kind, id: s.slice(i + 1) } : null
}

export { currentGameVersion }
export const isOld = (v: string) => v !== currentGameVersion

/** 挂载对象里，在 v 之后的版本改动中出现过的那些的名字（同助手） */
export function changedSince(v: string, targets: TipTarget[]) {
  const i = gameVersions.findIndex((x) => x.client === v)
  const later = (i < 0 ? gameVersions : gameVersions.slice(0, i)).flatMap((x) => (x.changes ? [x.changes] : []))
  if (!later.length) return []
  return targets
    .filter((t) =>
      later.some((ch) => {
        const name = targetName(t)
        const inDiff = (d: { added: string[]; removed: string[]; changed: { name: string }[] }) => d.added.includes(name) || d.removed.includes(name) || d.changed.some((x) => x.name === name)
        switch (t.kind) {
          case 'operator':
            return [ch.added, ch.removed].some((l) => l.includes(name)) || [ch.effect, ch.covenant, ch.tier].some((l) => l.some((x) => x.name === name))
          case 'covenant':
            return ch.covenants.some((x) => x.id === t.id)
          case 'equipment':
            return inDiff(ch.equipment)
          case 'strategy':
            return inDiff(ch.strategies)
          case 'boss':
            return inDiff(ch.bosses)
          case 'enemy':
            return inDiff(ch.enemies)
        }
      }),
    )
    .map(targetName)
}
