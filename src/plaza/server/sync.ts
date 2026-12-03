import type { CloudLineup, CloudTip, CloudPrefs, SyncResponse } from '../shared/api'
import { authenticate, type Context } from './auth'
import { body, DAY, fail, iso, json, stmt, string, type Env } from './common'

interface Row { id: string; data: string | null; updated_at: string; deleted: number; changed_at: string }
const cloudRecord = <T extends CloudLineup | CloudTip>(r: Row): T => ({ id: r.id, data: r.data === null ? null : JSON.parse(r.data), updatedAt: r.updated_at, deleted: !!r.deleted }) as T
function timestamp(value: unknown) {
 const text = string(value)
 if (!Number.isFinite(Date.parse(text))) fail(400, 'bad_request', '请求内容不正确。')
 return iso(Date.parse(text))
}
function object(value: unknown): Record<string, unknown> {
 if (!value || typeof value !== 'object' || Array.isArray(value)) fail(400, 'bad_request', '请求内容不正确。')
 return value as Record<string, unknown>
}
function dataJson(value: unknown, kb = 64) {
 const data = JSON.stringify(object(value))
 if (new TextEncoder().encode(data).length > kb * 1024) fail(400, 'too_large', `单条数据最多 ${kb} KB。`)
 return data
}
function prefsData(value: unknown) {
 const input = object(value), data: Record<string, unknown> = {}
 for (const key of ['focusOperators', 'focusCovenants', 'gameTheme', 'shopMarkers', 'operatorDefaults']) {
  if (!(key in input)) continue
  const v = input[key]
  const valid = key === 'focusOperators' || key === 'focusCovenants'
   ? Array.isArray(v) && v.every(item => typeof item === 'string')
   : key === 'gameTheme' ? ['terminal', 'ursus', 'closure'].includes(v as string)
   : key === 'shopMarkers' ? typeof v === 'boolean'
   : v !== null && typeof v === 'object' && !Array.isArray(v)
  if (!valid) fail(400, 'bad_request', '请求内容不正确。')
  data[key] = v
 }
 return data
}
type CloudTable = 'cloud_lineups' | 'cloud_tips'

function parseUploads(input: unknown, kb: number) {
 if (!Array.isArray(input)) fail(400, 'bad_request', '请求内容不正确。')
 const ids = new Set<string>()
 return input.map(value => {
  const item = object(value), id = string(item.id), updatedAt = timestamp(item.updatedAt)
  if (id.length > 64) fail(400, 'too_large', '请求内容过大。')
  if (!/^[A-Za-z0-9_-]+$/.test(id) || ids.has(id) || typeof item.deleted !== 'boolean') fail(400, 'bad_request', '请求内容不正确。')
  ids.add(id)
  const data = item.deleted ? null : dataJson(item.data, kb)
  if (item.deleted ? item.data !== null : object(item.data).id !== id) fail(400, 'bad_request', '请求内容不正确。')
  return { id, data, updatedAt, deleted: item.deleted }
 })
}

const syncTime = '(SELECT at FROM sync_clocks WHERE user_id=?)'
function recordWrites(env: Env, table: CloudTable, uploads: ReturnType<typeof parseUploads>, user: string, since: string | null) {
 // 先处理删除，允许满额时在同一请求内替换记录；批次失败整体回滚。
 uploads.sort((a, b) => Number(b.deleted) - Number(a.deleted))
 return uploads.map(item => stmt(env, `INSERT INTO ${table}(user_id,id,data,updated_at,deleted,changed_at)
  SELECT ?,?,?,?,?,${syncTime} WHERE
  (?=0 OR EXISTS(SELECT 1 FROM ${table} WHERE user_id=? AND id=?))
  AND NOT EXISTS(SELECT 1 FROM ${table} WHERE user_id=? AND id=? AND
   (updated_at>? OR (?=0 AND (? IS NULL OR changed_at>?) AND updated_at<>?)))
  ON CONFLICT(user_id,id) DO UPDATE SET data=excluded.data,updated_at=excluded.updated_at,deleted=excluded.deleted,changed_at=excluded.changed_at
  RETURNING id`, user, item.id, item.data, item.updatedAt, Number(item.deleted), user,
  Number(item.deleted), user, item.id, user, item.id, item.updatedAt, Number(item.deleted), since, since, item.updatedAt))
}

async function changes<T extends CloudLineup | CloudTip>(env: Env, table: CloudTable, user: string, since: string | null,
 uploads: ReturnType<typeof parseUploads>, results: D1Result<{ id: string }>[]) {
 const pushed = new Set(uploads.map(item => item.id))
 const accepted = new Set(results.flatMap(r => r.results.map(item => item.id)))
 const rows = (await stmt(env, `SELECT * FROM ${table} WHERE user_id=?`, user).all<Row>()).results
 return {
  changed: rows.filter(r => !accepted.has(r.id) && (since === null ? !r.deleted : r.changed_at > since)).map(cloudRecord<T>),
  conflicts: rows.filter(r => pushed.has(r.id) && !accepted.has(r.id)).map(cloudRecord<T>),
 }
}

export async function sync(ctx: Context) {
 const u = (await authenticate(ctx))!, { env } = ctx, input = await body(ctx.request, 2 * 1024 * 1024)
 const since = input.since === null ? null : timestamp(input.since)
 if (Array.isArray(input.lineups) && input.lineups.length > 400) fail(400, 'too_large', '请求内容过大。')
 const uploads = parseUploads(input.lineups, 64), tipUploads = parseUploads(input.tips === undefined ? [] : input.tips, 8)
 let prefs: { data: string; updatedAt: string } | undefined
 if (input.prefs !== undefined) {
  const p = object(input.prefs)
  prefs = { data: dataJson(prefsData(p.data)), updatedAt: timestamp(p.updatedAt) }
 }
 const clock = iso()
 await stmt(env, 'DELETE FROM sync_usage WHERE user_id=? AND created_at<=?', u.id, iso(Date.now() - 60000)).run()
 const usage = await stmt(env, `INSERT INTO sync_usage SELECT ?,? WHERE
  (SELECT COUNT(*) FROM sync_usage WHERE user_id=?)<30`, u.id, clock, u.id).run()
 // TODO(design): 新增限制提示先沿用简短中文，待统一文案。
 if (!usage.meta.changes) fail(429, 'rate_limited', '同步太频繁，请稍后再试。')
 const cutoff = iso(Date.now() - 90 * DAY)
 await env.DB.batch(['cloud_lineups', 'cloud_tips'].map(table => stmt(env,
  `DELETE FROM ${table} WHERE user_id=? AND deleted=1 AND changed_at<?`, u.id, cutoff)))
 // 游标与写入在同一事务内分配，晚提交的设备不会被另一台设备的游标跳过。
 const writes = [
  stmt(env, `INSERT INTO sync_clocks(user_id,at) VALUES(?,?) ON CONFLICT(user_id) DO UPDATE SET
   at=MAX(excluded.at,strftime('%Y-%m-%dT%H:%M:%fZ',sync_clocks.at,'+0.001 seconds')) RETURNING at AS id`, u.id, clock),
  ...recordWrites(env, 'cloud_lineups', uploads, u.id, since),
  ...recordWrites(env, 'cloud_tips', tipUploads, u.id, since),
 ]
 if (prefs) writes.push(stmt(env, `INSERT INTO cloud_prefs VALUES(?,?,?,${syncTime})
  ON CONFLICT(user_id) DO UPDATE SET data=excluded.data,updated_at=excluded.updated_at,changed_at=excluded.changed_at
  WHERE excluded.updated_at>=cloud_prefs.updated_at RETURNING user_id AS id`, u.id, prefs.data, prefs.updatedAt, u.id))
 let results: D1Result<{ id: string }>[]
 try { results = await env.DB.batch<{ id: string }>(writes) }
 catch (error) {
  if (String(error).includes('cloud_too_many')) fail(400, 'too_many', '最多保存 300 套云端阵容。')
  if (String(error).includes('cloud_tips_too_many')) fail(400, 'too_many', '最多保存 1000 条云端错题本。')
  throw error
 }
 const now = results.shift()!.results[0].id
 const lineups = await changes<CloudLineup>(env, 'cloud_lineups', u.id, since, uploads, results.slice(0, uploads.length))
 const tips = await changes<CloudTip>(env, 'cloud_tips', u.id, since, tipUploads, results.slice(uploads.length, uploads.length + tipUploads.length))
 const cloudPrefs = await stmt(env, 'SELECT * FROM cloud_prefs WHERE user_id=?', u.id).first<{ data: string; updated_at: string; changed_at: string }>()
 const response: SyncResponse = {
  lineups: lineups.changed, conflicts: lineups.conflicts, tips: tips.changed, tipConflicts: tips.conflicts,
  prefs: cloudPrefs && ((prefs && cloudPrefs.updated_at > prefs.updatedAt) || since === null || cloudPrefs.changed_at > since)
   ? { data: JSON.parse(cloudPrefs.data), updatedAt: cloudPrefs.updated_at } as CloudPrefs : null,
  now,
 }
 return json(response)
}
