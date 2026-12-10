// Tips 与我的错题本（436，设计见 docs/specs/436-可共享Tips与错题本.md）。
// 本机的错题本经宿主存（api.tips），登录并打开云同步时跟着账号走（sync.svelte.ts）；
// 勾「共享到广场」才发到广场（POST /api/tips），本地记下 sharedId，之后改了自动同步过去。
// 列表里把本地的和广场的合成一种 TipView：自己共享过的那条两边合一张卡（文字用本地的、计数用广场的）。
import { api, type MyTip, type TipKind, type TipTarget, type TipTargetKind } from './api'
import { app } from './state.svelte'
import { plaza } from './plaza.svelte'
import { asset } from './assets'
import { currentGameVersion } from './share-version'
import { gameVersions } from './game-versions'
import { TIP_STALE_AT, type Tip, type TipList } from '../../../plaza/shared/api'

export type { Tip }
export { TIP_STALE_AT }

export const KIND_LABEL: Record<TipKind, string> = { pitfall: '踩坑', trick: '技巧' }
export const TARGET_LABEL: Record<TipTargetKind, string> = {
  operator: '干员',
  equipment: '装备',
  covenant: '盟约',
  boss: '首领',
  enemy: '敌人',
  strategy: '策略',
}
export const MAX_TEXT = 300
export const MAX_TARGETS = 3

/** 卡片要显示的一条：本地的、广场的，或者自己共享过的（两个都有） */
export interface TipView {
  key: string
  kind: TipKind
  text: string
  targets: TipTarget[]
  gameVersion: string
  local: MyTip | null
  remote: Tip | null
}

export const sameTarget = (a: TipTarget, b: TipTarget) => a.kind === b.kind && a.id === b.id
export const targetKey = (t: TipTarget) => `${t.kind}:${t.id}`

/** 对象的名字；已出池、不在当期目录里的按 id 原样显示 */
export function targetName(t: TipTarget) {
  const c = app.catalog
  switch (t.kind) {
    case 'operator':
    case 'equipment':
      return t.id
    case 'covenant':
      return c.covenants.find((x) => x.id === t.id)?.name ?? t.id
    case 'boss':
      return c.bosses.find((x) => x.id === t.id)?.name ?? t.id
    case 'enemy':
      return c.enemies.find((x) => x.id === t.id)?.name ?? t.id
    case 'strategy':
      return c.strategies.find((x) => x.id === t.id)?.name ?? t.id
  }
}

/** 还在当期目录里（出池的不能点开详情，图片也没有） */
export function targetExists(t: TipTarget) {
  const c = app.catalog
  switch (t.kind) {
    case 'operator':
      return c.operators.some((x) => x.name === t.id)
    case 'equipment':
      return c.equipment.some((x) => x.name === t.id)
    case 'covenant':
      return c.covenants.some((x) => x.id === t.id)
    case 'boss':
      return c.bosses.some((x) => x.id === t.id)
    case 'enemy':
      return c.enemies.some((x) => x.id === t.id)
    case 'strategy':
      return c.strategies.some((x) => x.id === t.id)
  }
}

export function targetImage(t: TipTarget) {
  switch (t.kind) {
    case 'operator':
      return asset.operator(t.id)
    case 'equipment':
      return asset.equipment(t.id)
    case 'boss':
      return asset.boss(t.id)
    case 'enemy':
      return asset.enemy(t.id)
    case 'strategy':
      return asset.strategy(t.id)
    case 'covenant':
      return null
  }
}

/** 点对象打开它的详情（策略没有详情面板） */
export function openTarget(t: TipTarget) {
  if (!targetExists(t) || t.kind === 'strategy') return
  app.pushDetail(t.kind === 'operator' || t.kind === 'equipment' ? { kind: t.kind, name: t.id } : { kind: t.kind, id: t.id })
}

/** 写下时的版本不是当前版本 */
export const isOld = (v: string) => v !== currentGameVersion

/**
 * 挂载对象里，在 v 之后的版本改动（434）中出现过的那些的名字：进出池、效果、盟约归属、档位、盟约效果、装备、策略、首领、敌人。
 * v 不在记录里（更早）时按全部记录算
 */
export function changedSince(v: string, targets: TipTarget[]) {
  const i = gameVersions.findIndex((x) => x.client === v)
  const later = (i < 0 ? gameVersions : gameVersions.slice(0, i)).flatMap((x) => (x.changes ? [x.changes] : []))
  if (!later.length) return []
  return targets
    .filter((t) =>
      later.some((c) => {
        const name = targetName(t)
        const inDiff = (d: { added: string[]; removed: string[]; changed: { name: string }[] }) =>
          d.added.includes(name) || d.removed.includes(name) || d.changed.some((x) => x.name === name)
        switch (t.kind) {
          case 'operator':
            return [c.added, c.removed].some((l) => l.includes(name)) || [c.effect, c.covenant, c.tier].some((l) => l.some((x) => x.name === name))
          case 'covenant':
            return c.covenants.some((x) => x.id === t.id)
          case 'equipment':
            return inDiff(c.equipment)
          case 'strategy':
            return inDiff(c.strategies)
          case 'boss':
            return inDiff(c.bosses)
          case 'enemy':
            return inDiff(c.enemies)
        }
      }),
    )
    .map(targetName)
}

/** 广场那条算「可能已过时」；本地的只看自己标没标 */
export const isStale = (v: TipView) => !!(v.remote?.stale || v.local?.fixed)

const fromLocal = (t: MyTip, remote: Tip | null = null): TipView => ({
  key: 'l:' + t.id,
  kind: t.kind,
  text: t.text,
  targets: t.targets,
  gameVersion: remote?.gameVersion ?? t.gameVersion,
  local: t,
  remote,
})
const fromRemote = (t: Tip): TipView => ({ key: 'r:' + t.id, kind: t.kind, text: t.text, targets: t.targets, gameVersion: t.gameVersion, local: null, remote: t })

/** 正在编辑：新建时 local、remote 都为 null；网站上写的（本机没有）只有 remote */
export interface TipDraft {
  kind: TipKind
  text: string
  targets: TipTarget[]
  share: boolean
  /** 旧版本的那条改完顺便「按当前版本确认」 */
  confirm: boolean
  local: MyTip | null
  remote: Tip | null
}

class Tips {
  /** 我的错题本（本机），新的在前 */
  mine = $state<MyTip[]>([])
  /** 编辑面板 */
  draft = $state<TipDraft | null>(null)
  /** 举报面板 */
  reporting = $state<Tip | null>(null)
  /** 图鉴 Tips 子页：从详情「全部」点进来时筛这个对象；mineView 切到「我的错题本」 */
  focus = $state<{ target: TipTarget | null; mineView?: boolean; tipId?: string } | null>(null)
  /** 广场列表的短缓存（详情面板、首领卡反复开关时不重复联网），2 分钟；有改动就清掉 */
  private cache = new Map<string, { at: number; list: Tip[] }>()
  /** 广场那边变了的单条（点有用、收藏后），列表直接拿新的 */
  patched = $state<Record<string, Tip>>({})

  async init() {
    this.mine = await api.tips()
  }

  /** 本地错题本里挂了这个对象的（不传就是全部） */
  localFor = (t: TipTarget | null) => (t ? this.mine.filter((x) => x.targets.some((y) => sameTarget(y, t))) : this.mine)

  private req<T>(method: string, path: string, body?: unknown) {
    return plaza.call<T>(method, path, body)
  }

  /**
   * 广场列表。没登录走公开列表（可缓存）；favorite 只给登录的人。
   * 返回的 tips 已换成 patched 里最新的
   */
  async list(q: { target?: TipTarget | null; kind?: TipKind | null; q?: string; sort?: 'useful' | 'new'; favorite?: boolean; author?: string; cursor?: string | null; limit?: number }) {
    const p = new URLSearchParams({ limit: String(q.limit ?? 20) })
    if (q.target) p.set('target', targetKey(q.target))
    if (q.kind) p.set('kind', q.kind)
    if (q.q?.trim()) p.set('q', q.q.trim())
    if (q.sort) p.set('sort', q.sort)
    if (q.favorite) p.set('favorite', '1')
    if (q.author) p.set('author', q.author)
    if (q.cursor) p.set('cursor', q.cursor)
    const path = (!plaza.token && !q.favorite && !q.author ? '/public/tips?' : '/tips?') + p
    const hit = this.cache.get(path)
    if (hit && Date.now() - hit.at < 120000 && !q.cursor) return { tips: hit.list, cursor: null as string | null }
    const r = await this.req<TipList>('GET', path)
    if (!q.cursor && !r.cursor) this.cache.set(path, { at: Date.now(), list: r.tips })
    return r
  }

  /** 卡片要用的广场那条：点过有用之类的用最新的 */
  fresh = (t: Tip) => this.patched[t.id] ?? t

  /** 把本地和广场的合成卡片：本地的在前（共享过的带上广场那条），再接广场上别人的 */
  merge(local: MyTip[], remote: Tip[]): TipView[] {
    const byId = new Map(remote.map((r) => [r.id, this.fresh(r)]))
    const shared = new Set(local.flatMap((l) => (l.sharedId ? [l.sharedId] : [])))
    return [...local.map((l) => fromLocal(l, (l.sharedId && byId.get(l.sharedId)) || null)), ...remote.filter((r) => !shared.has(r.id)).map((r) => fromRemote(this.fresh(r)))]
  }
  /** 只有广场的（收藏列表、全部列表）：自己共享过的那条换成本地合一的 */
  views(remote: Tip[]) {
    return remote.map((r) => {
      const l = this.mine.find((x) => x.sharedId === r.id)
      return l ? fromLocal(l, this.fresh(r)) : fromRemote(this.fresh(r))
    })
  }

  private touched(t?: Tip) {
    this.cache.clear()
    if (t) this.patched[t.id] = t
  }

  // ── 编辑 ──

  /** 写一条：从详情面板点进来时带上这个对象 */
  write(target: TipTarget | null = null) {
    this.draft = { kind: 'pitfall', text: '', targets: target ? [target] : [], share: false, confirm: false, local: null, remote: null }
  }
  /** share：从「共享到广场」点进来，勾好共享 */
  edit(v: TipView, share = !!(v.local ? v.local.sharedId : v.remote)) {
    this.draft = { kind: v.kind, text: v.text, targets: [...v.targets], share, confirm: isOld(v.gameVersion), local: v.local, remote: v.remote }
  }

  /** 保存编辑面板。共享要登录（没登录先弹登录窗口，取消就不存）；出错时抛出，面板显示 */
  async save(d: TipDraft) {
    const body = { kind: d.kind, text: d.text.trim(), targets: d.targets }
    if (d.share && !plaza.me && !(await plaza.login())) return false
    // 网站上写的（本机没有）：直接改广场那条
    if (d.remote && !d.local) {
      this.touched(await this.req<Tip>('PATCH', `/tips/${d.remote.id}`, { ...body, ...(d.confirm && { confirm: true }) }))
      return true
    }
    const now = currentGameVersion
    let t: MyTip = d.local
      ? { ...d.local, ...body, ...(d.confirm && { gameVersion: now, fixed: false }) }
      : { id: '', ...body, gameVersion: now, createdAt: '', updatedAt: '' }
    if (d.share) {
      const r = t.sharedId
        ? await this.req<Tip>('PATCH', `/tips/${t.sharedId}`, { ...body, ...(d.confirm && { confirm: true, fixed: false }) })
        : await this.req<Tip>('POST', '/tips', body)
      t = { ...t, sharedId: r.id, gameVersion: r.gameVersion }
      this.touched(r)
    } else if (t.sharedId) {
      await this.unshareRemote(t.sharedId)
      t = { ...t, sharedId: undefined }
    }
    this.put(await api.saveTip($state.snapshot(t) as MyTip))
    return true
  }

  private put(t: MyTip) {
    this.mine = [t, ...this.mine.filter((x) => x.id !== t.id)]
  }

  private async unshareRemote(id: string) {
    await this.req<void>('DELETE', `/tips/${id}`)
    this.touched()
    delete this.patched[id]
  }

  /** 删除：本地的连同共享出去的一起删；网站上写的只删广场那条 */
  async remove(v: TipView) {
    const sid = v.local?.sharedId ?? v.remote?.id
    if (sid && (v.local?.sharedId || v.remote?.mine)) await this.unshareRemote(sid)
    if (v.local) {
      await api.deleteTip(v.local.id)
      this.mine = this.mine.filter((x) => x.id !== v.local!.id)
      onDeleted?.(v.local.id)
    }
  }

  /** 取消共享：广场那条删掉，本地留着 */
  async unshare(v: TipView) {
    await this.unshareRemote(v.local!.sharedId!)
    this.put(await api.saveTip({ ...($state.snapshot(v.local!) as MyTip), sharedId: undefined }))
  }

  /** 按当前版本确认（作者）：版本换成当前、清掉过时反馈和已修复 */
  async confirm(v: TipView) {
    if (v.remote && (v.remote.mine || v.local)) this.touched(await this.req<Tip>('PATCH', `/tips/${v.remote.id}`, { confirm: true, fixed: false }))
    else if (v.local?.sharedId) this.touched(await this.req<Tip>('PATCH', `/tips/${v.local.sharedId}`, { confirm: true, fixed: false }))
    if (v.local) this.put(await api.saveTip({ ...($state.snapshot(v.local) as MyTip), gameVersion: currentGameVersion, fixed: false }))
  }

  /** 作者标「已修复 / 已过时」或取消 */
  async setFixed(v: TipView, fixed: boolean) {
    const sid = v.local?.sharedId ?? (v.remote?.mine ? v.remote.id : null)
    if (sid) this.touched(await this.req<Tip>('PATCH', `/tips/${sid}`, { fixed }))
    if (v.local) this.put(await api.saveTip({ ...($state.snapshot(v.local) as MyTip), fixed }))
  }

  // ── 互动（要登录；没登录先弹登录窗口）──

  private async need(nickname = false) {
    if (!plaza.me && !(await plaza.login())) return false
    if (nickname && !plaza.me?.nickname) throw new Error('请先在设置 →「阵容广场账号」中设置昵称。')
    return true
  }
  async like(t: Tip) {
    if (!(await this.need(true))) return
    const r = await this.req<{ likes: number; liked: boolean }>(t.liked ? 'DELETE' : 'POST', `/tips/${t.id}/like`)
    this.touched({ ...t, ...r })
  }
  async favorite(t: Tip) {
    if (!(await this.need())) return
    const r = await this.req<{ favorited: boolean }>(t.favorited ? 'DELETE' : 'POST', `/tips/${t.id}/favorite`)
    this.touched({ ...t, ...r, favorites: t.favorites + (r.favorited ? 1 : -1) })
  }
  async outdated(t: Tip) {
    if (!(await this.need())) return
    const r = await this.req<{ outdated: number; outdatedMine: boolean; stale: boolean }>(t.outdatedMine ? 'DELETE' : 'POST', `/tips/${t.id}/outdated`)
    this.touched({ ...t, ...r })
  }
  async report(t: Tip, reason: string, detail: string) {
    if (!(await this.need())) return false
    await plaza.report({ target: { kind: 'tip', id: t.id }, reason: reason as never, ...(detail.trim() && { detail: detail.trim() }) })
    return true
  }

  /** 云同步写回（sync.svelte.ts 用） */
  async putAll(put: MyTip[], removed: string[]) {
    this.mine = await api.putTips(put, removed)
  }
}

/** 删除本地一条时通知云同步记墓碑（sync.svelte.ts 设置，免得循环引用） */
let onDeleted: ((id: string) => void) | undefined
export const onTipDeleted = (f: (id: string) => void) => (onDeleted = f)

export const tips = new Tips()
