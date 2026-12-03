import { fail } from './common'

export function pagination(q: URLSearchParams, key: string, ranks = 0) {
 const limit = Math.min(50, Number(q.get('limit') ?? 20))
 if (!Number.isInteger(limit) || limit < 1) fail(400, 'bad_query', '分页参数不正确。')
 let after: { time: string; id: string; rank?: number[] } | null = null
 if (q.has('cursor')) {
  try {
   const cursor = JSON.parse(atob(q.get('cursor')!))
   if (cursor.key !== key || typeof cursor.time !== 'string' || typeof cursor.id !== 'string') throw new Error()
   if (ranks && (!Array.isArray(cursor.rank) || cursor.rank.length !== ranks || !cursor.rank.every(Number.isInteger))) throw new Error()
   after = cursor
  } catch { fail(400, 'bad_cursor', '分页参数不正确。') }
 }
 return { limit, after, cursor: (time: string, id: string, rank?: number[]) => btoa(JSON.stringify({ key, time, id, rank })) }
}
