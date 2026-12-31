import assert from 'node:assert/strict'
import test from 'node:test'
import { availability } from '../src/lib/availability.ts'
import { matchPage, rankGuides } from '../src/lib/matchGuides.ts'

test('广场合并最新与热门，后续沿最新游标翻页，跨页不重复', async () => {
  const calls = []
  const read = async (order, cursor) => {
    calls.push([order, cursor])
    if (order === 'hot') return { posts: [{ id: 'a', updatedAt: '2026-10-01' }, { id: 'b', updatedAt: '2026-10-01' }], cursor: 'h' }
    if (cursor) return { posts: [{ id: 'b', updatedAt: '2026-11-01' }, { id: 'c' }], cursor: null }
    return { posts: [{ id: 'a', updatedAt: '2026-11-01' }], cursor: 'n' }
  }
  const first = await matchPage(read)
  assert.deepEqual(first.posts, [{ id: 'a', updatedAt: '2026-11-01' }, { id: 'b', updatedAt: '2026-10-01' }])
  const next = await matchPage(read, first)
  assert.deepEqual(next.posts.map(p => p.id), ['a', 'b', 'c'])
  assert.equal(next.posts[1].updatedAt, '2026-11-01')
  assert.equal(first.posts.length, 2)
  assert.equal(await matchPage(read, next), next)
  assert.deepEqual(calls, [['new', null], ['hot', null], ['new', 'n']])
})

test('单个列表失败时使用另一份的游标，重复游标停止，两边失败才报错', async () => {
  for (const good of ['new', 'hot']) {
    const read = async order => {
      if (order !== good) throw Error('offline')
      return { posts: [{ id: 'a' }], cursor: good }
    }
    const first = await matchPage(read)
    assert.equal(first.order, good)
    assert.equal((await matchPage(read, first)).cursor, null)
  }
  await assert.rejects(matchPage(async () => { throw Error('offline') }), /offline/)
})

const catalog = {
  covenants: [{ id: 'a', kind: 'core', thresholds: [2] }],
  operators: ['甲', '乙', '丙'].map(name => ({ name, tier: 1, core: ['a'], extra: [] })),
}
const plan = availability(catalog, {
  source: 'recognized', bannedOperators: ['丙'], bansScanned: true, banGroups: [],
  covenants: [{ id: 'a', incomplete: false }],
}, 'sunt')
const lineup = { members: [{ name: '甲' }], goals: [{ id: 'a', level: 1 }] }
const current = { id: '本版', lineup, current: true, updated: '2026-10-10' }
const order = rows => rankGuides(rows, plan, x => x).map(x => x.id)

test('可用优先，同等条件看版本和更新时间，不改原列表', () => {
  const rows = [
    { ...current, id: '旧版', current: false, updated: '2026-12-01' },
    { ...current, id: '缺关键', lineup: { ...lineup, stages: [{ goals: [], members: [{ name: '丙', key: true }] }] } },
    { ...current, id: '分组不足', lineup: { ...lineup, groups: [{ need: 1, members: [{ name: '丙' }] }] } },
    { ...current, id: '二选一', updated: '2026-11-01', lineup: { ...lineup, groups: [{ need: 1, members: [{ name: '丙' }, { name: '乙' }] }] } },
    current,
  ]
  const copy = structuredClone(rows)
  assert.deepEqual(order(rows), ['二选一', '本版', '旧版', '分组不足', '缺关键'])
  assert.deepEqual(rows, copy)
})

test('森空岛分批排序，缺失或无法识别的攻略排在当页末尾，平局保持原顺序', () => {
  const rows = [
    { ...current, id: '下一页', page: 1, updated: '2026-12-01' },
    { ...current, id: '无正文', lineup: null },
    { ...current, id: '未识别', unknown: 1 },
    current,
    { ...current, id: '同日' },
  ]
  assert.deepEqual(order(rows), ['本版', '同日', '未识别', '无正文', '下一页'])
})
