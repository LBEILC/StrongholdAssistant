import assert from 'node:assert/strict'
import { availability, rankLineups, starterContext } from '../src/lib/availability.ts'
import { ELITE_COVENANT } from '../src/lib/opconfig.ts'
const covenants = ['a', 'b', 'c', 'd'].map((id, i) => ({ id, kind: i < 2 ? 'core' : 'extra', thresholds: [2, 4] }))
const ops = [
  ['a1', 'a', 'c'],
  ['a2', 'a', 'd'],
  ['a3', 'a', 'd'],
  ['b1', 'b', 'c'],
  ['b2', 'b', 'd'],
  ['retired', 'a', 'c', { obtain: '已出商店卡池' }],
  ['gift', 'a', 'c', { obtain: '赠送' }],
  ['custom', 'a', 'c', { diy: true }],
].map(([name, c, e, flags], i) => ({ name, core: [c], extra: [e], tier: (i % 6) + 1, ...flags }))
const catalog = { operators: ops, covenants }
const match = {
  source: 'recognized',
  recognizedAt: '2026-01-01T00:00:00Z',
  customPicks: null,
  bannedOperators: ['a3'],
  bansScanned: true,
  banGroups: [],
  covenants: covenants.map(({ id }) => ({ id, incomplete: id === 'b' || id === 'd' })),
}
const original = JSON.stringify({ catalog, match })
const planFor = (changes) => availability(catalog, { ...match, ...changes }, ELITE_COVENANT)
const p = planFor({})
const row = (id) => p.bonds.find((b) => b.c.id === id)
assert(p.ready && !p.partial)
assert(row('a').canStart && !row('b').canStart && row('d').canStart)
assert.equal(row('b').ops.length, 2)
assert.deepEqual(
  row('a').ops.map((x) => x.name),
  ['a1', 'a2'],
)
assert(p.rank('a') < p.rank('b'))
assert(!p.available(ops[2]))
assert(!p.available(ops[5]) && !p.available(ops[6]) && !p.available(ops[7]))
assert(!planFor({ customPicks: { 5: [], 6: [] } }).available(ops[7]))
const confirmed = { customPicks: { 5: ['custom'], 6: [] } }
assert(planFor(confirmed).available(ops[7]))
assert(!planFor({ ...confirmed, bannedOperators: ['custom'] }).available(ops[7]))
const short = planFor({ bannedOperators: ['a2', 'a3'] }).bonds.find((b) => b.c.id === 'a')
assert.equal(short.need, 2)
assert.equal(short.ops.length, 1)
assert(!short.canStart)
const clean = { members: [{ name: 'a1' }], goals: [{ id: 'a', level: 1 }] }
assert(!p.assess(clean).conflict)
assert(p.assess({ ...clean, stages: [{ members: [{ name: 'a3', key: true }], goals: [] }] }).conflict)
assert(p.assess({ ...clean, goals: [{ id: 'a', level: 2 }] }).conflict)
assert(p.assess({ ...clean, groups: [{ need: 2, members: [{ name: 'a2' }, { name: 'a3' }] }] }).conflict)
assert(!p.assess({ ...clean, groups: [{ need: 1, members: [{ name: 'a2' }, { name: 'a3' }] }] }).conflict)
assert(p.assess({ ...clean, groups: [{ need: 2, members: [{ name: 'a2' }, { name: 'a2' }] }] }).conflict)
assert(p.assess({ ...clean, stages: [{ members: [], goals: [], groups: [{ need: 1, members: [{ name: 'custom' }, { name: 'gift' }] }] }] }).conflict)
assert(!planFor({ source: 'none' }).ready)
assert(!planFor({ awaitingDetail: true }).ready)
assert(!planFor({ covenants: [] }).ready)
assert(planFor({ banGroups: [{ complete: false, slots: [{ name: null }] }] }).partial)
assert(planFor({ banGroups: [{ complete: true, slots: [{ name: 'a3', inferred: true }] }] }).partial)
assert(planFor({ covenants: match.covenants.slice(1) }).partial)
const duplicate = planFor({ covenants: [...match.covenants, { id: 'a', incomplete: true }] })
assert(duplicate.partial && duplicate.assess(clean).conflict)
const elite = availability(
  { ...catalog, covenants: [...covenants, { id: ELITE_COVENANT, kind: 'extra', thresholds: [2] }] },
  { ...match, covenants: [...match.covenants, { id: ELITE_COVENANT, incomplete: false }] },
  ELITE_COVENANT,
)
assert(!elite.bonds.some((b) => b.c.id === ELITE_COVENANT))
assert(!elite.assess({ ...clean, goals: [{ id: ELITE_COVENANT, level: 1 }] }).conflict)
assert.equal(JSON.stringify({ catalog, match }), original)
const lineups = [
  { ...clean, id: 'bad', members: [{ name: 'a3', key: true }] },
  { ...clean, id: 'one' },
  { ...clean, id: 'two' },
  { ...clean, id: 'avoid' },
]
const saved = JSON.stringify(lineups)
const conditions = (l) => (l.id === 'avoid' ? [{ good: false }] : [])
const ranked = rankLineups(p, lineups, ['bad', 'two'], conditions)
assert.deepEqual(
  ranked.filter((r) => r.fit).map((r) => r.l.id),
  ['two', 'one'],
)
assert.deepEqual(
  rankLineups(p, lineups, [], conditions).map((r) => r.l.id),
  ['one', 'two', 'avoid', 'bad'],
)
assert.equal(JSON.stringify(lineups), saved)
assert.equal(rankLineups(planFor({ source: 'none' }), lineups, [], conditions).length, 0)
assert.deepEqual(rankLineups(p, [], [], conditions), [])
const pins = Object.freeze(['bad', 'two', 'one'])
assert.deepEqual(rankLineups(p, lineups, pins, conditions).map((r) => r.l.id), ['two', 'one', 'avoid', 'bad'])
// 保存前后只要禁用或局面发生变化，即使原有候选都还在，也不能自动换目标。
for (const change of [
  { bannedOperators: ['a3', 'b1'] }, { bannedOperators: [] }, confirmed, { covenants: match.covenants.slice(0, 3) },
  { recognizedAt: '2026-01-02T00:00:00Z' }, { source: 'none' }, { awaitingDetail: true },
  { mode: { id: 'solo' } }, { bossId: 'boss' }, { economy: { round: 2 } },
]) assert.notEqual(starterContext(match), starterContext({ ...match, ...change }))
assert.equal(starterContext({ ...match, economy: { round: 2, funds: 5 } }), starterContext({ ...match, economy: { round: 2, funds: 10 } }))
assert.deepEqual(
  p.sortOps([ops[3], ops[0]], [{ id: 'b', level: 1 }]).map((o) => o.name),
  ['b1', 'a1'],
)
