import assert from 'node:assert/strict'
import { test } from 'node:test'
import { results, stats, layerTrend, durationText, pct } from '../src/ui/src/lib/historyStats.ts'

const layerable = new Set(['a', 'b'])
const game = (values = {}) => ({ time: new Date().toISOString(), mode: 'MULTI', success: false, covenants: [], operators: [], bosses: [], ...values })

test('同场取最高层，榜单去重，空缺不拉低近十局平均，零层保留', () => {
  const games = [
    ...Array.from({ length: 8 }, () => game({ covenants: [{ id: 'a', layer: 10 }] })),
    game({ success: true, covenants: [{ id: 'a', layer: 11 }, { id: 'a', layer: 12 }, { id: 'b', layer: 19 }] }),
    game({ covenants: [{ id: '无层数', layer: 100 }, { id: 'a', layer: null }] }),
    game({ covenants: [{ id: 'b', layer: 0 }] }),
  ]
  const all = layerTrend(games, layerable)
  assert.deepEqual(all.options, ['a', 'b'])
  assert.deepEqual(all.points.map(p => p.layer), [10, 10, 10, 10, 10, 10, 10, 19, null, 0])
  assert.equal(all.average, 89 / 9)
  assert.deepEqual(layerTrend([game({ covenants: [{ id: 'a', layer: null }] })], layerable).options, ['a'])
  assert.deepEqual(layerTrend(games, layerable, 'a').points.slice(-2).map(p => p.layer), [12, null])
  assert.deepEqual(stats(games, layerable).covenants, [
    { id: 'a', n: 9, wins: 1, bestLayer: 12 }, { id: 'b', n: 1, wins: 1, bestLayer: 19 },
  ])
  assert.deepEqual(layerTrend([games[9]], layerable), {
    options: ['a'], average: null, points: [{ time: games[9].time, result: '中断', layer: null, topId: null }],
  })
})

test('先按模式与时间筛选有结果局，再按结束时间排序', () => {
  const ago = days => new Date(Date.now() - days * 86400_000).toISOString()
  const records = [{ skland: null }, { skland: game({ time: ago(1) }) }, { skland: game({ time: ago(8) }) },
    { skland: game({ mode: 'SINGLE', time: ago(31) }) }]
  assert.deepEqual(results(records, 'all', '7'), [records[1].skland])
  assert.deepEqual(results(records, 'MULTI', '30'), [records[2].skland, records[1].skland])
  assert.deepEqual(results(records, 'SINGLE', 'all'), [records[3].skland])
  assert.deepEqual(layerTrend(results(records, 'SINGLE', '30'), layerable).points, [])
})

test('总场次与完成率共用有结果局，击杀只计明确击败，时长按毫秒累加', () => {
  const time = '2026-12-01T12:00:00Z'
  const records = [
    { skland: null },
    { skland: game({ success: null, bosses: [{ killed: true, hidden: true }] }) },
    { skland: game({ time, success: true, startTime: '2026-12-01T11:38:17Z', bosses: [
      { killed: true, hidden: true }, { killed: false, hidden: true }, { killed: null }, { killed: true, hidden: false },
    ] }) },
    { skland: game({ time, startTime: '2026-12-01T12:01:00Z', bosses: [{ killed: true }] }) },
    { skland: game({ time, startTime: '2026-12-01T11:00:00Z' }) },
  ]
  const s = stats(results(records, 'all', 'all'), layerable)
  assert.equal(s.total, 3)
  assert.equal(pct(s.wins, s.total), '33%')
  assert.equal(s.bossKills, 3)
  assert.equal(s.hiddenKills, 1)
  assert.equal(s.durationMs, 4903000)
  assert.equal(durationText(s.durationMs), '1 时 21 分')
  assert.deepEqual(s.coverage, ['首领记录 2/3 局', '已知结果 4/5 名首领', '已知是否隐秘 2/3 次击杀', '时长 2/3 局'])
})

test('首领与时长缺失、旧记录未知隐秘、明确空列表和零值分别处理', () => {
  const values = games => {
    const s = stats(games, layerable)
    return [s.bossKills, s.hiddenKills, s.durationMs]
  }
  assert.deepEqual(values([]), [null, null, null])
  assert.deepEqual(values([game({ startTime: null })]), [null, null, null])
  assert.deepEqual(values([game({ bosses: [{ hidden: true, killed: null }] })]), [null, null, null])
  assert.deepEqual(values([game({ bosses: [{ killed: true }] })]), [1, null, null])
  assert.deepEqual(values([game({ bosses: [{ killed: false, hidden: true }] })]), [0, 0, null])
  const time = '2026-12-01T12:00:00Z'
  assert.deepEqual(values([game({ time, startTime: time, bossesRecorded: true })]), [0, 0, 0])
  assert.equal(durationText(0), '0 秒')
  assert.equal(durationText(null), '—')
})
