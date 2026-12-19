import assert from 'node:assert/strict'
import { availability, rankLineups } from '../src/lib/availability.ts'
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
  bannedOperators: ['a3'],
  bansScanned: true,
  banGroups: [],
  covenants: covenants.map(({ id }) => ({ id, incomplete: id === 'b' || id === 'd' })),
}
const original = JSON.stringify({ catalog, match })
const p = availability(catalog, match, new Set())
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
assert(availability(catalog, match, new Set(['custom'])).available(ops[7]))
const clean = { members: [{ name: 'a1' }], goals: [{ id: 'a', level: 1 }] }
assert(!p.assess(clean).conflict)
assert(p.assess({ ...clean, stages: [{ members: [{ name: 'a3', key: true }], goals: [] }] }).conflict)
assert(p.assess({ ...clean, goals: [{ id: 'a', level: 2 }] }).conflict)
assert(p.assess({ ...clean, groups: [{ need: 2, members: [{ name: 'a2' }, { name: 'a3' }] }] }).conflict)
assert(!p.assess({ ...clean, groups: [{ need: 1, members: [{ name: 'a2' }, { name: 'a3' }] }] }).conflict)
assert(!availability(catalog, { ...match, source: 'none' }, new Set()).ready)
assert(!availability(catalog, { ...match, awaitingDetail: true }, new Set()).ready)
assert(availability(catalog, { ...match, banGroups: [{ complete: false, slots: [{ name: null }] }] }, new Set()).partial)
assert(availability(catalog, { ...match, covenants: match.covenants.slice(1) }, new Set()).partial)
assert(availability(catalog, { ...match, covenants: [...match.covenants, { id: 'a', incomplete: true }] }, new Set()).partial)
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
assert.equal(rankLineups(availability(catalog, { ...match, source: 'none' }, new Set()), lineups, [], conditions).length, 0)
assert.deepEqual(
  p.sortOps([ops[3], ops[0]], [{ id: 'b', level: 1 }]).map((o) => o.name),
  ['b1', 'a1'],
)
