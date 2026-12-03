// Tips 假数据（436）：?demo 预览时广场的 Tips 接口用这几条，不连线上。
// t-1 是「我的错题本」里共享过的那条（mock.ts 的 mt1），作者是演示账号自己
import type { Tip, TipTarget } from '../../../../plaza/shared/api'
import { TIP_STALE_AT } from '../../../../plaza/shared/api'
import { currentGameVersion } from '../share-version'

const ME = { id: 'demo-me', nickname: '我' }
const ago = (h: number) => new Date(Date.now() - h * 3600_000).toISOString()
let seq = 10

function tip(id: string, kind: Tip['kind'], text: string, targets: TipTarget[], o: Partial<Tip> = {}): Tip {
  const t = { id, author: { id: 'demo', nickname: '罗德岛干员' }, kind, text, targets, gameVersion: currentGameVersion, confirmedAt: ago(30), createdAt: ago(30), updatedAt: ago(30), likes: 0, liked: false, favorites: 0, favorited: false, outdated: 0, outdatedMine: false, fixed: false, stale: false, mine: false, ...o }
  return { ...t, stale: t.fixed || t.outdated >= TIP_STALE_AT }
}

const list: Tip[] = [
  tip('t-1', 'pitfall', '塔露拉带双模机械臂触发不了侵蚀损伤，别给她带。', [{ kind: 'operator', id: '塔露拉' }, { kind: 'equipment', id: '双模机械臂' }], { author: ME, mine: true, likes: 23, favorites: 4, createdAt: ago(20), confirmedAt: ago(20) }),
  tip('t-2', 'pitfall', '主力输出别放在昆图斯正前方：盐晶落地会把最前排秒掉，整局打不出伤害。放第二排，前面摆一个能扛的。', [{ kind: 'boss', id: 'enemy_1521_dslily' }], { author: { id: 'u2', nickname: '叙拉古家族成员' }, likes: 41, favorites: 9, liked: true }),
  tip('t-3', 'trick', '昆图斯回合前一回合留 2 块钱，开打前刷一下商店补一个盾，比硬升本稳。', [{ kind: 'boss', id: 'enemy_1521_dslily' }], { author: { id: 'u3', nickname: '炎客' }, likes: 12, gameVersion: '2.7.91', confirmedAt: ago(200), createdAt: ago(200) }),
  tip('t-4', 'trick', '叙拉古 6 人以后，缄默德克萨斯放在路口第一格，拉普兰德跟在她后面，两个人的叠层吃得最快。', [{ kind: 'covenant', id: 'siracusa' }, { kind: 'operator', id: '缄默德克萨斯' }], { author: { id: 'u4', nickname: '萨尔贡流沙' }, likes: 18, favorites: 6, favorited: true }),
  tip('t-5', 'pitfall', '矩兽会无视第一个阻挡，单阻挡的先锋挡不住它。', [{ kind: 'enemy', id: 'enemy_2124_dyjsfg' }], { author: { id: 'u5', nickname: '雪境来客' }, likes: 7, outdated: 3, gameVersion: '2.7.91', confirmedAt: ago(300), createdAt: ago(300) }),
  tip('t-6', 'trick', '开局资金不够时先别急着升本，第 3 回合前凑一个对子，利息比升本赚得多。', [], { author: { id: 'u6', nickname: '玩家114514' }, likes: 3, createdAt: ago(2), confirmedAt: ago(2) }),
]

const visible = () => list
const key = (t: TipTarget) => `${t.kind}:${t.id}`

export function demoTips(method: string, p: string, qs: string, body: Record<string, unknown> | undefined): unknown {
  if (method === 'GET' && (p === '/public/tips' || p === '/tips')) {
    const q = new URLSearchParams(qs)
    const target = q.get('target'), kind = q.get('kind'), kw = q.get('q')?.trim() ?? '', limit = Number(q.get('limit') ?? 20)
    let r = visible().filter((t) => (!target || t.targets.some((x) => key(x) === target)) && (!kind || t.kind === kind) && (!kw || (t.text + t.author.nickname + t.targets.map((x) => x.id).join()).includes(kw)))
    if (q.get('favorite')) r = r.filter((t) => t.favorited)
    if (q.get('author')) r = r.filter((t) => t.author.id === q.get('author'))
    r = q.get('sort') === 'new' ? [...r].sort((a, b) => b.createdAt.localeCompare(a.createdAt)) : [...r].sort((a, b) => Number(a.stale) - Number(b.stale) || b.likes - a.likes || b.confirmedAt.localeCompare(a.confirmedAt))
    return { tips: structuredClone(r.slice(0, limit)), cursor: null }
  }
  if (method === 'POST' && p === '/tips') {
    const t = tip(`t-${++seq}`, body!.kind as Tip['kind'], body!.text as string, body!.targets as TipTarget[], { author: ME, mine: true, createdAt: ago(0), confirmedAt: ago(0), updatedAt: ago(0) })
    list.unshift(t)
    return structuredClone(t)
  }
  const m = p.match(/^\/tips\/([^/]+)(\/\w+)?$/)
  const i = list.findIndex((x) => x.id === m?.[1])
  if (i < 0) return undefined
  const t = list[i]
  const sub = m![2]
  const done = (o: Partial<Tip>) => {
    Object.assign(t, o)
    t.stale = t.fixed || t.outdated >= TIP_STALE_AT
    return structuredClone(t)
  }
  if (!sub && method === 'GET') return structuredClone(t)
  if (!sub && method === 'DELETE') return void list.splice(i, 1), null
  if (!sub && method === 'PATCH')
    return done({
      ...(body!.text !== undefined && { kind: body!.kind as Tip['kind'], text: body!.text as string, targets: body!.targets as TipTarget[], updatedAt: ago(0) }),
      ...(!!body!.confirm && { gameVersion: currentGameVersion, confirmedAt: ago(0), outdated: 0, outdatedMine: false }),
      ...(body!.fixed !== undefined && { fixed: body!.fixed as boolean }),
    })
  const on = method === 'POST'
  if (sub === '/like') return (done({ liked: on, likes: t.likes + (on ? 1 : -1) }), { likes: t.likes, liked: t.liked })
  if (sub === '/favorite') return (done({ favorited: on, favorites: t.favorites + (on ? 1 : -1) }), { favorited: t.favorited })
  if (sub === '/outdated') return (done({ outdatedMine: on, outdated: t.outdated + (on ? 1 : -1) }), { outdated: t.outdated, outdatedMine: t.outdatedMine, stale: t.stale })
  return undefined
}
