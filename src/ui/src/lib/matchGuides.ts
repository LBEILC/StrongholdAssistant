import type { PostList } from '../../../plaza/shared/api'
import type { Lineup } from './api'
import type { availability } from './availability'

type Order = 'new' | 'hot'
type Read = (order: Order, cursor: string | null) => Promise<PostList>
export type MatchPage = PostList & { order: Order }

// 同一帖可能出现在热门和后续的最新页。保留更新时间较晚的内容，位置沿用首次出现的顺序。
function merge(first: PostList['posts'], second: PostList['posts']) {
  const byId = new Map<string, PostList['posts'][number]>()
  for (const post of [...first, ...second]) {
    const old = byId.get(post.id)
    if (!old || (Date.parse(post.updatedAt) || 0) > (Date.parse(old.updatedAt) || 0)) byId.set(post.id, post)
  }
  return [...byId.values()]
}

// 只在本局首屏补一页热门，翻页沿用最新列表的游标。最新不可用时可沿热门继续翻。
export async function matchPage(read: Read, previous?: MatchPage): Promise<MatchPage> {
  if (previous) {
    if (!previous.cursor) return previous
    const { posts, cursor } = await read(previous.order, previous.cursor)
    return {
      posts: merge(previous.posts, posts),
      cursor: cursor === previous.cursor ? null : cursor,
      order: previous.order,
    }
  }
  const [fresh, hot] = await Promise.allSettled([read('new', null), read('hot', null)])
  if (fresh.status === 'rejected') {
    if (hot.status === 'rejected') throw fresh.reason
    return { ...hot.value, order: 'hot' }
  }
  const posts = hot.status === 'fulfilled' ? merge(fresh.value.posts, hot.value.posts) : fresh.value.posts
  return { posts, cursor: fresh.value.cursor, order: 'new' }
}

type Guide = {
  lineup: Lineup | null
  current: boolean
  updated: string
  page?: number
  unknown?: number
}

// 复用「我的阵容」对禁用、分阶段名单、任选组和盟约门槛的判断。只排展示顺序，不改原帖或导入内容。
export function rankGuides<T>(
  items: T[],
  plan: Pick<ReturnType<typeof availability>, 'ready' | 'assess'>,
  describe: (item: T) => Guide,
) {
  return items
    .map(item => {
      const { lineup, current, updated, page = 0, unknown = 0 } = describe(item)
      const fit = lineup && plan.ready ? plan.assess(lineup) : null
      return {
        item, page, current,
        // 只有标题、干员或装备认不全的攻略不能靠缺失的成员获得更高适配度。
        incomplete: !lineup ? 2 : unknown ? 1 : 0,
        conflict: !!fit?.conflict,
        missing: fit?.missing ?? 0,
        gaps: fit?.gaps ?? 0,
        limited: fit?.limited ?? 0,
        edited: Date.parse(updated) || 0,
      }
    })
    .sort((a, b) => a.page - b.page || a.incomplete - b.incomplete || +a.conflict - +b.conflict
      || +b.current - +a.current || a.missing - b.missing || a.gaps - b.gaps
      || a.limited - b.limited || b.edited - a.edited)
    .map(x => x.item)
}
