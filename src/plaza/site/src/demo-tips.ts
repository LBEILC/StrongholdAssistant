// 只在本地开发时用：/tips?demo 显示助手那份 Tips 示例数据（src/ui/src/lib/mock/tips.ts），不连线上
import type { TipKind, TipList, TipTarget } from './api'
import { demoTips as raw } from '../../../ui/src/lib/mock/tips'

export function demoTips(q: { target: TipTarget | null; kind: TipKind | null; q: string; sort: 'useful' | 'new'; view: 'all' | 'mine' | 'fav' }) {
  const s = new URLSearchParams({ sort: q.sort })
  if (q.target) s.set('target', `${q.target.kind}:${q.target.id}`)
  if (q.kind) s.set('kind', q.kind)
  if (q.q.trim()) s.set('q', q.q.trim())
  if (q.view === 'fav') s.set('favorite', '1')
  if (q.view === 'mine') s.set('author', 'demo-me')
  return raw('GET', '/tips', s.toString(), undefined) as TipList
}
