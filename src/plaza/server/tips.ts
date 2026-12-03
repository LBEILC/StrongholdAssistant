import { TIP_STALE_AT, type AdminTip, type Tip, type TipKind, type TipTarget } from '../shared/api'
import { currentGameVersion } from '../../ui/src/lib/share-version'
import { authenticate, type Context } from './auth'
import { catalog } from './catalog'
import { body, empty, fail, hasBlocked, iso, json, mask, needNickname, stmt, type Env } from './common'
import { pagination } from './pagination'

const targetIds = {
 operator: new Set(catalog.operators.map(x => x.name)), equipment: new Set(catalog.equipment.map(x => x.name)),
 covenant: new Set(catalog.covenants.map(x => x.id)), strategy: new Set(catalog.strategies.map(x => x.id)),
 boss: new Set(catalog.bosses.map(x => x.id)), enemy: new Set(catalog.enemies.map(x => x.id)),
}
function tipKind(kind: unknown): TipKind {
 if (kind !== 'pitfall' && kind !== 'trick') fail(400, 'bad_kind', '类别无效。')
 return kind
}
function tipText(value: unknown) {
 const text = typeof value === 'string' ? value.trim() : ''
 if (!text || [...text].length > 300) fail(400, 'bad_text', '正文限 1 至 300 字。')
 if (hasBlocked(text)) fail(400, 'blocked_words', '正文中含有不允许的词。')
 return text
}
function tipTargets(value: unknown): TipTarget[] {
 if (!Array.isArray(value) || value.length > 3) fail(400, 'bad_target', '最多关联 3 个对象。')
 const seen = new Set<string>()
 return value.map(item => {
  if (typeof item?.kind !== 'string' || !Object.hasOwn(targetIds, item.kind) || !targetIds[item.kind as TipTarget['kind']].has(item.id))
   fail(400, 'bad_target', '关联对象不存在。')
  const key = item.kind + ':' + item.id
  if (seen.has(key)) fail(400, 'bad_target', '关联对象不能重复。')
  seen.add(key)
  return { kind: item.kind, id: item.id }
 })
}

interface TipRow {
 id: string; user_id: string; nickname: string; email: string | null; kind: TipKind; text: string; targets: string
 game_version: string; confirmed_at: string; created_at: string; updated_at: string; fixed: number; status: AdminTip['status']
 likes: number; favorites: number; outdated: number; liked: number; favorited: number; outdated_mine: number
}
const select = `SELECT t.*,u.nickname,u.email,
 EXISTS(SELECT 1 FROM tip_likes WHERE tip_id=t.id AND user_id=?1) AS liked,
 EXISTS(SELECT 1 FROM tip_favorites WHERE tip_id=t.id AND user_id=?1) AS favorited,
 EXISTS(SELECT 1 FROM tip_outdated WHERE tip_id=t.id AND user_id=?1) AS outdated_mine`
const from = ' FROM tips t JOIN users u ON u.id=t.user_id'
export function getTip(env: Env, id: string, viewer: string | null = null) {
 return stmt(env, select + from + ' WHERE t.id=?', viewer, id).first<TipRow>()
}
function tipFields(t: TipRow) {
 return { id: t.id, author: { id: t.user_id, nickname: t.nickname }, kind: t.kind, text: t.text,
  targets: JSON.parse(t.targets) as TipTarget[], gameVersion: t.game_version, confirmedAt: t.confirmed_at,
  createdAt: t.created_at, updatedAt: t.updated_at, likes: t.likes, favorites: t.favorites, outdated: t.outdated,
  fixed: !!t.fixed, stale: !!t.fixed || t.outdated >= TIP_STALE_AT }
}
function toTip(t: TipRow, viewer: string | null): Tip {
 return { ...tipFields(t), liked: !!t.liked, favorited: !!t.favorited, outdatedMine: !!t.outdated_mine, mine: t.user_id === viewer }
}
export function toAdminTip(t: TipRow): AdminTip {
 return { ...tipFields(t), status: t.status, authorEmailMasked: mask(t.email) }
}

export async function listTips(ctx: Context, viewer: string | null, admin = false) {
 const q = new URL(ctx.request.url).searchParams, favorite = !admin && q.get('favorite') === '1'
 if (favorite && !viewer) fail(401, 'unauthorized', '请先登录。')
 const sort = admin || favorite ? 'new' : q.get('sort') ?? 'useful'
 if (sort !== 'useful' && sort !== 'new') fail(400, 'bad_query', '排序参数不正确。')
 const where: string[] = [], args: (string | number)[] = []
 if (admin) {
  const status = q.get('status')
  if (status) {
   if (!['visible', 'hidden', 'deleted'].includes(status)) fail(400, 'bad_query', '状态参数不正确。')
   where.push('t.status=?'); args.push(status)
  }
 } else {
  where.push("t.status='visible'")
  if (favorite) { where.push('f.user_id=?'); args.push(viewer!) }
  if (q.has('author')) { where.push('t.user_id=?'); args.push(q.get('author')!) }
  if (q.has('kind')) { where.push('t.kind=?'); args.push(tipKind(q.get('kind'))) }
  if (q.has('target')) {
   const match = /^([^:]+):(.+)$/.exec(q.get('target')!)
   if (!match || !Object.hasOwn(targetIds, match[1])) fail(400, 'bad_target', '关联对象无效。')
   where.push("EXISTS(SELECT 1 FROM json_each(t.targets) WHERE value->>'kind'=? AND value->>'id'=?)")
   args.push(match[1], match[2])
  }
  const search = [...(q.get('q') ?? '').trim()].slice(0, 40).join('')
  for (const word of search.split(/\s+/).filter(Boolean).slice(0, 3)) {
   where.push("(instr(lower(t.text),?) OR instr(lower(u.nickname),?) OR EXISTS(SELECT 1 FROM json_each(t.targets) WHERE instr(lower(value->>'id'),?)))")
   const lower = word.toLowerCase()
   args.push(lower, lower, lower)
  }
 }
 const useful = sort === 'useful', fresh = `NOT (t.fixed OR t.outdated>=${TIP_STALE_AT})`
 const time = favorite ? 'f.created_at' : useful ? 't.confirmed_at' : 't.created_at'
 const keys = useful ? [fresh, 't.likes', time, 't.id'] : [time, 't.id']
 const page = pagination(q, encodeURIComponent(JSON.stringify(['tips', admin, favorite, sort, where, args])), useful ? 2 : 0)
 if (page.after) {
  where.push(`(${keys.join(',')})<(${keys.map(() => '?').join(',')})`)
  if (useful) args.push(...page.after.rank!)
  args.push(page.after.time, page.after.id)
 }
 const rows = (await stmt(ctx.env, select + `,${time} AS page_time` + from +
  (favorite ? ' JOIN tip_favorites f ON f.tip_id=t.id' : '') + (where.length ? ' WHERE ' + where.join(' AND ') : '') +
  ' ORDER BY ' + keys.map(k => k + ' DESC').join(',') + ' LIMIT ?', viewer, ...args, page.limit + 1)
  .all<TipRow & { page_time: string }>()).results
 const last = rows[page.limit - 1]
 return json({ tips: rows.slice(0, page.limit).map(t => admin ? toAdminTip(t) : toTip(t, viewer)),
  cursor: rows.length > page.limit ? page.cursor(last.page_time, last.id, useful ? [Number(!last.fixed && last.outdated < TIP_STALE_AT), last.likes] : undefined) : null })
}

async function publish(ctx: Context, user: string) {
 const input = await body(ctx.request)
 const kind = tipKind(input.kind), text = tipText(input.text), targets = tipTargets(input.targets)
 const id = crypto.randomUUID(), now = Date.now(), at = iso(now)
 const result = await stmt(ctx.env, `INSERT INTO tips(id,user_id,kind,text,targets,game_version,created_at,confirmed_at,updated_at)
  SELECT ?,?,?,?,?,?,?,?,? WHERE NOT EXISTS(SELECT 1 FROM tip_usage WHERE user_id=? AND
   ((day=date(?,'+8 hours') AND count>=30) OR last_at>?))`, id, user, kind, text, JSON.stringify(targets),
  currentGameVersion, at, at, at, user, at, iso(now - 10000)).run()
 if (!result.meta.changes) fail(429, 'rate_limited', '发布太频繁，请稍后再试。')
 return json(toTip((await getTip(ctx.env, id, user))!, user))
}

async function edit(ctx: Context, t: TipRow) {
 const input = await body(ctx.request), changes: string[] = [], values: (string | number)[] = []
 const changed: string[] = [], compared: string[] = []
 for (const [field, validate] of [['kind', tipKind], ['text', tipText], ['targets', (v: unknown) => JSON.stringify(tipTargets(v))]] as const) {
  if (!(field in input)) continue
  const value = validate(input[field])
  changes.push(field + '=?'); values.push(value)
  changed.push(field + '<>?'); compared.push(value)
 }
 const now = iso()
 if (changed.length) {
  changes.push('updated_at=CASE WHEN ' + changed.join(' OR ') + ' THEN ? ELSE updated_at END')
  values.push(...compared, now)
 }
 if ('fixed' in input) {
  if (typeof input.fixed !== 'boolean') fail(400, 'bad_request', '已修复状态无效。')
  changes.push('fixed=?'); values.push(Number(input.fixed))
 }
 const writes = []
 if ('confirm' in input) {
  if (input.confirm !== true) fail(400, 'bad_request', '版本确认参数无效。')
  changes.push('confirmed_at=?', 'game_version=?'); values.push(now, currentGameVersion)
  writes.push(stmt(ctx.env, 'DELETE FROM tip_outdated WHERE tip_id=?', t.id))
 }
 if (changes.length) {
  writes.push(stmt(ctx.env, "UPDATE tips SET " + changes.join(',') + " WHERE id=? AND status<>'deleted'", ...values, t.id))
  await ctx.env.DB.batch(writes)
 }
 const updated = await getTip(ctx.env, t.id, t.user_id)
 if (!updated || updated.status === 'deleted') fail(404, 'not_found', 'Tip 不存在。')
 return json(toTip(updated, t.user_id))
}

export async function moderateTip(ctx: Context, id: string) {
 const { status } = await body(ctx.request)
 if (status !== 'visible' && status !== 'hidden' && status !== 'deleted') fail(400, 'bad_request', '状态参数不正确。')
 if (!await stmt(ctx.env, 'UPDATE tips SET status=? WHERE id=? RETURNING id', status, id).first()) fail(404, 'not_found', 'Tip 不存在。')
 return empty()
}

export async function tips(ctx: Context, path: string) {
 const { request, env } = ctx, method = request.method, q = new URL(request.url).searchParams
 const publicList = path === '/api/public/tips'
 const u = publicList ? null : await authenticate(ctx, false)
 if (method === 'GET' && (publicList || path === '/api/tips')) {
  if (publicList && (q.has('author') || q.has('favorite'))) fail(400, 'bad_request', '公开列表不支持收藏或作者筛选。')
  const response = await listTips(ctx, u?.id ?? null)
  const hasSession = /(?:^|;\s*)sa_session=/.test(request.headers.get('Cookie') ?? '')
  if (publicList || (!request.headers.has('Authorization') && !hasSession && !q.has('author') && !q.has('favorite')))
   response.headers.set('Cache-Control', 'public, max-age=0, s-maxage=120')
  return response
 }
 if (path === '/api/tips' && method === 'POST') {
  if (!u) fail(401, 'unauthorized', '请先登录。')
  needNickname(u)
  return publish(ctx, u.id)
 }
 const match = /^\/api\/tips\/([^/]+)(?:\/(like|favorite|outdated))?$/.exec(path)
 if (!match) fail(404, 'not_found', '接口不存在。')
 const [, id, action] = match
 const t = await getTip(env, id, u?.id ?? null)
 if (!t || t.status === 'deleted' || (t.status === 'hidden' && (t.user_id !== u?.id || action))) fail(404, 'not_found', 'Tip 不存在。')
 if (!action && method === 'GET') return json({ ...toTip(t, u?.id ?? null), ...(t.status === 'hidden' && { hidden: true }) })
 if (!u) fail(401, 'unauthorized', '请先登录。')
 if (!action && (method === 'DELETE' || method === 'PATCH')) {
  if (u.id !== t.user_id) fail(403, 'forbidden', '只能修改自己的 Tip。')
  if (method === 'PATCH') return edit(ctx, t)
  await stmt(env, "UPDATE tips SET status='deleted' WHERE id=?", id).run()
  return empty()
 }
 if (action && (method === 'POST' || method === 'DELETE')) {
  if (action === 'like') needNickname(u)
  if (action === 'outdated' && u.id === t.user_id) fail(400, 'own_tip', '请用「标为已修复」更新自己的 Tip。')
  const table = action === 'like' ? 'tip_likes' : action === 'favorite' ? 'tip_favorites' : 'tip_outdated'
  if (method === 'POST') {
   const quota = action === 'favorite' ? ' AND (SELECT COUNT(*) FROM tip_favorites WHERE user_id=?2)<500' : ''
   await stmt(env, `INSERT OR IGNORE INTO ${table}(tip_id,user_id,created_at)
    SELECT id,?2,?3 FROM tips WHERE id=?1 AND status='visible'` + quota, id, u.id, iso()).run()
  } else await stmt(env, `DELETE FROM ${table} WHERE tip_id=? AND user_id=?`, id, u.id).run()
  const updated = await getTip(env, id, u.id)
  if (!updated || updated.status !== 'visible') fail(404, 'not_found', 'Tip 不存在。')
  if (action === 'like') return json({ likes: updated.likes, liked: !!updated.liked })
  if (action === 'favorite') {
   if (method === 'POST' && !updated.favorited) fail(429, 'rate_limited', '最多收藏 500 条 Tip。')
   return json({ favorited: !!updated.favorited })
  }
  return json({ outdated: updated.outdated, outdatedMine: !!updated.outdated_mine, stale: tipFields(updated).stale })
 }
 return fail(404, 'not_found', '接口不存在。')
}
